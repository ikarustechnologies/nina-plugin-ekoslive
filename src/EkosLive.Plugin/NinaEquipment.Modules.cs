using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using EkosLive.Core;
using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Interfaces;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Model;
using NINA.PlateSolving;
using NINA.Plugin.Interfaces;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.SequenceItem.FilterWheel;
using NINA.Sequencer.SequenceItem.Imaging;
using NINA.WPF.Base.Interfaces.Mediator;
using OxyPlot;

namespace EkosLive.Plugin;

// Align, focus, guide, NINA's sequence, cloud storage, logs and live
// stacking, each through the NINA service that does it in NINA itself.
public sealed partial class NinaEquipment : ISubscriber
{
    /// <summary>What the next prepared image is for: set while align or focus run.</summary>
    private volatile ImageKind imageKind = ImageKind.Preview;

    /// <summary>Asked before preparing a saved frame for the cloud.</summary>
    public Func<bool> WantSavedImages { get; set; } = () => false;

    /// <summary>Reports progress right away, on the reporting thread.</summary>
    private sealed class Reporter<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }

    // ------------------------------------------------------------------
    // Align
    // ------------------------------------------------------------------

    public AlignDefaults GetAlignDefaults()
    {
        var s = profileService.ActiveProfile.PlateSolveSettings;
        // NINA's threshold is in arcminutes; the website's is in arcseconds.
        return new AlignDefaults(s.ExposureTime, Math.Max((short)1, s.Binning), s.Gain >= 0 ? s.Gain : null, s.Threshold * 60);
    }

    public async Task<bool> AlignAsync(AlignRequest request, Action<AlignSolution> report, CancellationToken token)
    {
        var profile = profileService.ActiveProfile;
        var settings = profile.PlateSolveSettings;
        var plateSolver = nina.PlateSolverFactory.GetPlateSolver(settings);
        var blindSolver = nina.PlateSolverFactory.GetBlindSolver(settings);

        var filters = Filters();
        var filter = request.FilterIndex is { } i && i >= 0 && i < filters.Count ? filters[i] : settings.Filter;
        var sequence = new CaptureSequence(request.Exposure, CaptureSequence.ImageTypes.SNAPSHOT, filter,
            new BinningMode((short)request.Binning, (short)request.Binning), 1)
        {
            Gain = request.Gain ?? -1,
        };
        Coordinates? target = request.TargetRa is { } ra && request.TargetDec is { } dec ? Coordinates(ra, dec, request.TargetJ2000) : null;

        void Fill(CaptureSolverParameter p)
        {
            p.Attempts = settings.NumberOfAttempts;
            p.Binning = request.Binning;
            p.Coordinates = target ?? telescope.GetCurrentPosition();
            p.DownSampleFactor = settings.DownSampleFactor;
            p.FocalLength = profile.TelescopeSettings.FocalLength;
            p.MaxObjects = settings.MaxObjects;
            p.PixelSize = profile.CameraSettings.PixelSize;
            p.ReattemptDelay = TimeSpan.FromMinutes(settings.ReattemptDelay);
            p.Regions = settings.Regions;
            p.SearchRadius = settings.SearchRadius;
            p.BlindFailoverEnabled = settings.BlindFailoverEnabled;
        }

        // Each solve of a centering run is a point on the website's accuracy graph.
        var progress = new Reporter<PlateSolveProgress>(p =>
        {
            if (p.PlateSolveResult is { Success: true } r) report(Solution(r, target));
        });

        imageKind = ImageKind.Align;
        try
        {
            PlateSolveResult result;
            if (request.Action == AlignAction.Center && target != null)
            {
                var solver = nina.PlateSolverFactory.GetCenteringSolver(plateSolver, blindSolver, imaging, telescope, filterWheel, nina.Dome, nina.DomeFollower);
                var parameter = new CenterSolveParameter { Threshold = request.ThresholdArcsec / 60, NoSync = profile.TelescopeSettings.NoSync };
                Fill(parameter);
                result = await solver.Center(sequence, parameter, progress, noProgress, token);
            }
            else
            {
                var solver = nina.PlateSolverFactory.GetCaptureSolver(plateSolver, blindSolver, imaging, filterWheel);
                var parameter = new CaptureSolverParameter();
                Fill(parameter);
                result = await solver.Solve(sequence, parameter, progress, noProgress, token);
                if (result.Success && request.Action != AlignAction.Solve)
                    Check(await telescope.Sync(result.Coordinates), "sync the mount");
            }
            if (result?.Success != true) return false;
            report(Solution(result, target));
            return true;
        }
        finally
        {
            imageKind = ImageKind.Preview;
        }
    }

    private AlignSolution Solution(PlateSolveResult result, Coordinates? target)
    {
        var solved = result.Coordinates.Transform(Epoch.J2000);
        var info = cameraInfo;
        var fov = "";
        if (info is { Connected: true } && result.Pixscale > 0)
        {
            var w = info.XSize * result.Pixscale / 60 / Math.Max(1, (int)info.BinX);
            var h = info.YSize * result.Pixscale / 60 / Math.Max(1, (int)info.BinY);
            fov = FormattableString.Invariant($"{w:0.0}' x {h:0.0}'");
        }
        double dRa = 0, dDec = 0, distance = 0;
        if (target != null)
        {
            var separation = target.Transform(Epoch.J2000) - solved;
            (dRa, dDec, distance) = (separation.RA.ArcSeconds, separation.Dec.ArcSeconds, separation.Distance.ArcSeconds);
        }
        return new AlignSolution(solved.RADegrees, solved.Dec, result.Pixscale, result.PositionAngle, fov, dRa, dDec, distance);
    }

    // ------------------------------------------------------------------
    // Focus
    // ------------------------------------------------------------------

    public event Action? AutoFocusStarted;
    public event Action<int, double>? AutoFocusPoint;
    public event Action<bool>? AutoFocusEnded;

    public void AutoFocusRunStarting() => AutoFocusStarted?.Invoke();
    public void NewAutoFocusPoint(DataPoint dataPoint) => AutoFocusPoint?.Invoke((int)Math.Round(dataPoint.X), dataPoint.Y);
    public void UpdateEndAutoFocusRun(AutoFocusInfo info) => AutoFocusEnded?.Invoke(true);

    public async Task MoveFocuserAsync(int position, CancellationToken token) => await nina.Focuser.MoveFocuser(position, token);

    public async Task MoveFocuserRelativeAsync(int steps, CancellationToken token) => await nina.Focuser.MoveFocuserRelative(steps, token);

    public async Task<int?> AutoFocusAsync(CancellationToken token)
    {
        imageKind = ImageKind.Focus;
        try
        {
            var autoFocus = nina.AutoFocusFactory.Create();
            var report = await autoFocus.StartAutoFocus(filterWheelInfo?.SelectedFilter, token, noProgress);
            if (report == null)
            {
                AutoFocusEnded?.Invoke(false);
                return null;
            }
            return (int)Math.Round(report.CalculatedFocusPoint.Position);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            AutoFocusEnded?.Invoke(false);
            throw;
        }
        finally
        {
            imageKind = ImageKind.Preview;
        }
    }

    public async Task<double> FocusFrameAsync(double exposure, int? filterIndex, CancellationToken token)
    {
        var filters = Filters();
        var filter = filterIndex is { } i && i >= 0 && i < filters.Count ? filters[i] : null;
        var bin = (short)Math.Max(1, (int)(cameraInfo?.BinX ?? 1));
        var sequence = new CaptureSequence(exposure, CaptureSequence.ImageTypes.SNAPSHOT, filter, new BinningMode(bin, bin), 1);
        imageKind = ImageKind.Focus;
        try
        {
            var data = await imaging.CaptureImage(sequence, token, noProgress);
            if (data == null) throw new InvalidOperationException("NINA did not return an image");
            var rendered = await imaging.PrepareImage(data, new PrepareImageParameters(autoStretch: true, detectStars: true), token);
            await lastForward;
            var hfr = rendered?.RawImageData?.StarDetectionAnalysis?.HFR ?? double.NaN;
            return hfr > 0 ? hfr : double.NaN;
        }
        finally
        {
            imageKind = ImageKind.Preview;
        }
    }

    // ------------------------------------------------------------------
    // Guide
    // ------------------------------------------------------------------

    public event Action<double, double>? GuideStep;
    public event Action<bool>? GuidingChanged;

    public async Task StartGuidingAsync(CancellationToken token) => Check(await nina.Guider.StartGuiding(false, noProgress, token), "start guiding");
    public async Task StopGuidingAsync(CancellationToken token) => Check(await nina.Guider.StopGuiding(token), "stop guiding");
    public async Task ClearCalibrationAsync(CancellationToken token) => Check(await nina.Guider.ClearCalibration(token), "clear the calibration");

    private void OnGuideEvent(object? sender, IGuideStep step)
    {
        // The guider reports pixels; the website draws arcseconds.
        var scale = guiderInfo?.PixelScale is > 0 and var s ? s : 1;
        GuideStep?.Invoke(step.RADistanceRaw * scale, step.DECDistanceRaw * scale);
    }

    private Task OnGuidingStarted(object sender, EventArgs e)
    {
        GuidingChanged?.Invoke(true);
        return Task.CompletedTask;
    }

    private Task OnGuidingStopped(object sender, EventArgs e)
    {
        GuidingChanged?.Invoke(false);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------
    // NINA's advanced sequence
    // ------------------------------------------------------------------

    private static T OnUiThread<T>(Func<T> work) =>
        Application.Current?.Dispatcher is { } d && !d.CheckAccess() ? d.Invoke(work) : work();

    public SequenceSnapshot Sequence
    {
        get
        {
            try
            {
                return ReadSequence();
            }
            catch (Exception ex)
            {
                log.Debug($"Reading the sequence failed: {ex.Message}");
                return new SequenceSnapshot();
            }
        }
    }

    private SequenceSnapshot ReadSequence()
    {
        var sequencer = nina.Sequence;
        if (!sequencer.Initialized) return new SequenceSnapshot();

        var jobs = new List<SequenceJob>();
        SequenceJob? current = null;
        var target = "";

        void Walk(ISequenceContainer container, string name, string filter)
        {
            foreach (var item in container.Items.ToList())
            {
                switch (item)
                {
                    case SwitchFilter switchFilter:
                        filter = switchFilter.Filter?.Name ?? filter;
                        break;
                    case TakeExposure exposure:
                    {
                        var loop = (container as IConditionable)?.Conditions.OfType<LoopCondition>().FirstOrDefault();
                        var total = loop?.Iterations ?? 1;
                        var done = loop?.CompletedIterations ?? (exposure.Status == SequenceEntityStatus.FINISHED ? 1 : 0);
                        var status = exposure.Status == SequenceEntityStatus.RUNNING ? "In Progress"
                            : done >= total && total > 0 ? "Complete"
                            : exposure.Status == SequenceEntityStatus.FAILED ? "Aborted"
                            : "Idle";
                        var type = exposure.ImageType ?? "LIGHT";
                        var job = new SequenceJob(status, done, total, filter, type.Length > 1 ? type[..1] + type[1..].ToLowerInvariant() : type,
                            exposure.Binning?.X ?? 1, exposure.Binning?.Y ?? 1, exposure.ExposureTime, Math.Max(0, exposure.Offset));
                        jobs.Add(job);
                        if (status == "In Progress")
                        {
                            current = job;
                            target = name;
                        }
                        break;
                    }
                    case ISequenceContainer child:
                        Walk(child, name, filter);
                        break;
                }
            }
        }

        foreach (var dso in sequencer.GetAllTargetsInAdvancedSequence())
            Walk(dso, dso.Target?.TargetName ?? "", "");

        var running = sequencer.IsAdvancedSequenceRunning();
        var remaining = 0.0;
        if (running && cameraInfo is { IsExposing: true } info)
            remaining = Math.Max(0, (info.ExposureEndTime - DateTime.Now).TotalSeconds);
        var all = jobs.Sum(j => j.Total);
        return new SequenceSnapshot
        {
            Running = running,
            Target = target,
            Completed = current?.Completed ?? 0,
            Total = current?.Total ?? 0,
            ExposureTime = current?.Exposure ?? 0,
            ExposureRemaining = remaining,
            OverallPercent = all > 0 ? (int)Math.Round(100.0 * jobs.Sum(j => Math.Min(j.Completed, j.Total)) / all) : -1,
            Filter = current?.Filter ?? "",
            ImageType = current?.Type ?? "",
            Jobs = jobs,
        };
    }

    public Task StartSequenceAsync()
    {
        var sequencer = nina.Sequence;
        if (!sequencer.Initialized) throw new InvalidOperationException("NINA's sequencer is not ready yet");
        // Runs the whole sequence: don't wait for it.
        var run = OnUiThread(() => sequencer.StartAdvancedSequence(true));
        _ = run.ContinueWith(t => log.Warn($"The sequence failed: {t.Exception?.GetBaseException().Message}"), TaskContinuationOptions.OnlyOnFaulted);
        return Task.CompletedTask;
    }

    public void StopSequence() => OnUiThread(() =>
    {
        nina.Sequence.CancelAdvancedSequence();
        return true;
    });

    // ------------------------------------------------------------------
    // Cloud storage
    // ------------------------------------------------------------------

    public event Action<SavedImage>? ImageSaved;

    private void OnImageSaved(object? sender, ImageSavedEventArgs e)
    {
        try
        {
            if (ImageSaved == null || !WantSavedImages() || e.PathToImage == null || e.Image == null) return;
            var meta = e.MetaData;
            if (meta?.Image?.ImageType == CaptureSequence.ImageTypes.SNAPSHOT) return;

            var (jpeg, width, height, color) = EncodeOnItsThread(e.Image);
            var stats = e.Statistics;
            var preview = new PreviewImage
            {
                Jpeg = jpeg,
                Width = width,
                Height = height,
                Channels = color ? 3 : 1,
                Mean = stats?.Mean ?? 0,
                Median = stats?.Median ?? 0,
                StdDev = stats?.StDev ?? 0,
                Min = stats?.Min ?? 0,
                Max = stats?.Max ?? 0,
                BitDepth = stats?.BitDepth ?? 16,
                Exposure = e.Duration,
                BinX = Math.Max(1, meta?.Camera?.BinX ?? 1),
                BinY = Math.Max(1, meta?.Camera?.BinY ?? 1),
                Gain = Math.Max(0, meta?.Camera?.Gain ?? 0),
                PixelSize = meta?.Camera?.PixelSize ?? 0,
            };

            static string Number(double value) => double.IsFinite(value) ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
            var type = meta?.Image?.ImageType ?? "LIGHT";
            var header = new Dictionary<string, string>
            {
                ["date-obs"] = (meta?.Image?.ExposureStart ?? DateTime.UtcNow).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture),
                ["object"] = meta?.Target?.Name ?? "",
                ["frame"] = type.Length > 1 ? type[..1] + type[1..].ToLowerInvariant() : type,
                ["filter"] = e.Filter ?? "",
                ["exptime"] = Number(e.Duration),
                ["xbinning"] = Number(preview.BinX),
                ["ybinning"] = Number(preview.BinY),
                ["ccd-temp"] = Number(meta?.Camera?.Temperature ?? double.NaN),
                ["gain"] = Number(preview.Gain),
                ["instrume"] = meta?.Camera?.Name ?? "",
                ["telescop"] = meta?.Telescope?.Name ?? "",
            };
            foreach (var key in header.Where(h => h.Value == "").Select(h => h.Key).ToList()) header.Remove(key);

            ImageSaved?.Invoke(new SavedImage { Path = e.PathToImage.LocalPath, Preview = preview, Header = header });
        }
        catch (Exception ex)
        {
            log.Warn($"Could not prepare the saved frame for the cloud: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------
    // Logs
    // ------------------------------------------------------------------

    private string? logFile;
    private long logLength = -1;
    private List<string> logLines = new();

    /// <summary>The tail of NINA's current log file, newest line first, as "time level message".</summary>
    public IReadOnlyList<string> RecentLog(int lines)
    {
        try
        {
            var folder = Path.Combine(CoreUtil.APPLICATIONTEMPPATH, "Logs");
            var file = new DirectoryInfo(folder).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (file == null) return Array.Empty<string>();
            if (file.FullName == logFile && file.Length == logLength) return logLines.Take(lines).ToList();

            const int tail = 64 * 1024;
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(Math.Max(0, stream.Length - tail), SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            var all = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
            if (stream.Length > tail && all.Count > 0) all.RemoveAt(0); // Cut mid-line.

            logLines = all.Select(Tidy).Reverse().Take(200).ToList();
            logFile = file.FullName;
            logLength = file.Length;
            return logLines.Take(lines).ToList();
        }
        catch (Exception ex)
        {
            log.Debug($"Reading NINA's log failed: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    /// <summary>NINA writes "date|LEVEL|file|member|line|message".</summary>
    private static string Tidy(string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 6) return line;
        var time = parts[0].Length >= 19 ? parts[0].Substring(11, 8) : parts[0];
        return $"{time} {parts[1]} {string.Join("|", parts.Skip(5)).Trim()}";
    }

    // ------------------------------------------------------------------
    // Live stacking through NINA's Livestack plugin
    // ------------------------------------------------------------------

    private const string LiveStackStart = "Livestack_LivestackDockable_StartLiveStack";
    private const string LiveStackStop = "Livestack_LivestackDockable_StopLiveStack";
    private const string LiveStackStatus = "Livestack_LivestackDockable_StatusBroadcast";
    private const string LiveStackUpdate = "Livestack_LivestackDockable_StackUpdateBroadcast";
    private static readonly Guid PluginId = Guid.Parse("e41ee3a9-7f89-4316-97ea-b1e334d4b891");

    public event Action<bool>? LiveStackChanged;
    public event Action<StackImage>? LiveStackUpdated;

    public bool LiveStackAvailable =>
        AppDomain.CurrentDomain.GetAssemblies().Any(a => string.Equals(a.GetName().Name, "nina.plugin.livestack", StringComparison.OrdinalIgnoreCase));

    private void RegisterLiveStack()
    {
        nina.MessageBroker.Subscribe(LiveStackStatus, this);
        nina.MessageBroker.Subscribe(LiveStackUpdate, this);
    }

    private void RemoveLiveStack()
    {
        nina.MessageBroker.Unsubscribe(LiveStackStatus, this);
        nina.MessageBroker.Unsubscribe(LiveStackUpdate, this);
    }

    private sealed class BrokerMessage(string topic) : IMessage
    {
        public Guid SenderId => PluginId;
        public string Sender => "EkosLive";
        public DateTimeOffset SentAt { get; } = DateTimeOffset.UtcNow;
        public Guid MessageId { get; } = Guid.NewGuid();
        public DateTimeOffset? Expiration => null;
        public Guid? CorrelationId => null;
        public int Version => 1;
        public IDictionary<string, object> CustomHeaders { get; } = new Dictionary<string, object>();
        public string Topic => topic;
        public object Content => "";
    }

    public void StartLiveStack() => _ = nina.MessageBroker.Publish(new BrokerMessage(LiveStackStart));

    public void StopLiveStack() => _ = nina.MessageBroker.Publish(new BrokerMessage(LiveStackStop));

    public Task OnMessageReceived(IMessage message)
    {
        try
        {
            if (message.Topic == LiveStackStatus)
            {
                LiveStackChanged?.Invoke(string.Equals(message.Content?.ToString(), "Running", StringComparison.OrdinalIgnoreCase));
            }
            else if (message.Topic == LiveStackUpdate && message.Content is { } content && LiveStackUpdated != null)
            {
                // The content type lives in the Livestack plugin: read it by name.
                object? Get(string name) => content.GetType().GetProperty(name)?.GetValue(content);
                if (Get("Image") is not BitmapSource image) return Task.CompletedTask;
                var frames = Get("IsMonochrome") is true
                    ? (int?)Get("StackCount") ?? 0
                    : new[] { (int?)Get("RedStackCount"), (int?)Get("GreenStackCount"), (int?)Get("BlueStackCount") }.Max(c => c ?? 0);
                var (jpeg, width, height, color) = EncodeOnItsThread(image);
                LiveStackUpdated?.Invoke(new StackImage
                {
                    Preview = new PreviewImage { Jpeg = jpeg, Width = width, Height = height, Channels = color ? 3 : 1, Kind = ImageKind.LiveStack },
                    Frames = frames,
                    Target = Get("Target") as string ?? "",
                    Filter = Get("Filter") as string ?? "",
                });
            }
        }
        catch (Exception ex)
        {
            log.Warn($"Could not read the Livestack update: {ex.Message}");
        }
        return Task.CompletedTask;
    }
}
