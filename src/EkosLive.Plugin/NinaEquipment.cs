using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EkosLive.Core;
using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using NINA.Core.Utility;
using NINA.Equipment.Equipment.MyCamera;
using NINA.Equipment.Equipment.MyFilterWheel;
using NINA.Equipment.Equipment.MyTelescope;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Model;
using NINA.Image.Interfaces;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;

namespace EkosLive.Plugin;

/// <summary>
/// NINA's mount, camera and filter wheel for the bridge, through NINA's own
/// equipment mediators. NINA pushes device state to us as it changes.
/// </summary>
public sealed partial class NinaEquipment : INinaEquipment, ITelescopeConsumer, ICameraConsumer, IFilterWheelConsumer
{
    private const string NoDevice = "No_Device";

    private readonly NinaServices nina;
    private readonly IProfileService profileService;
    private readonly ITelescopeMediator telescope;
    private readonly ICameraMediator camera;
    private readonly IFilterWheelMediator filterWheel;
    private readonly IImagingMediator imaging;
    private readonly ILog log;
    private readonly IProgress<ApplicationStatus> noProgress = new Progress<ApplicationStatus>();

    private TelescopeInfo? telescopeInfo;
    private CameraInfo? cameraInfo;
    private FilterWheelInfo? filterWheelInfo;
    private Task lastForward = Task.CompletedTask;
    private bool disposed;

    public NinaEquipment(NinaServices nina, ILog log)
    {
        this.nina = nina;
        profileService = nina.Profile;
        telescope = nina.Telescope;
        camera = nina.Camera;
        filterWheel = nina.FilterWheel;
        imaging = nina.Imaging;
        this.log = log;

        telescope.RegisterConsumer(this);
        camera.RegisterConsumer(this);
        filterWheel.RegisterConsumer(this);
        imaging.ImagePrepared += OnImagePrepared;
        RegisterExtras();
    }

    /// <summary>Asked before preparing a preview: true while someone watches on EkosLive.</summary>
    public Func<bool> WantImages { get; set; } = () => false;

    public string Version => $"NINA {CoreUtil.Version}";

    public event Action? Changed;
    public event Action<PreviewImage>? ImageReady;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        imaging.ImagePrepared -= OnImagePrepared;
        telescope.RemoveConsumer(this);
        camera.RemoveConsumer(this);
        filterWheel.RemoveConsumer(this);
        RemoveExtras();
    }

    // ------------------------------------------------------------------
    // State from NINA
    // ------------------------------------------------------------------

    public void UpdateDeviceInfo(TelescopeInfo deviceInfo)
    {
        telescopeInfo = deviceInfo;
        Changed?.Invoke();
    }

    public void UpdateDeviceInfo(CameraInfo deviceInfo)
    {
        cameraInfo = deviceInfo;
        Changed?.Invoke();
    }

    public void UpdateDeviceInfo(FilterWheelInfo deviceInfo)
    {
        filterWheelInfo = deviceInfo;
        Changed?.Invoke();
    }

    /// <summary>
    /// The device's name. A device chosen in NINA but not connected gets a
    /// stand-in name, so the website can still connect it.
    /// </summary>
    private static string? NameOf(NINA.Equipment.Equipment.DeviceInfo? info, string? chosenId, string standIn)
    {
        if (info is { Connected: true } && !string.IsNullOrEmpty(info.Name)) return info.Name;
        return string.IsNullOrEmpty(chosenId) || chosenId == NoDevice ? null : standIn;
    }

    public MountSnapshot? Mount
    {
        get
        {
            var info = telescopeInfo;
            var name = NameOf(info, profileService.ActiveProfile?.TelescopeSettings?.Id, "NINA Mount");
            if (name == null) return null;
            if (info is not { Connected: true }) return new MountSnapshot { Name = name };

            double raJNow = 0, decJNow = 0, raJ2000 = 0, decJ2000 = 0;
            if (info.Coordinates != null)
            {
                var jnow = info.Coordinates.Transform(Epoch.JNOW);
                var j2000 = info.Coordinates.Transform(Epoch.J2000);
                (raJNow, decJNow, raJ2000, decJ2000) = (jnow.RADegrees, jnow.Dec, j2000.RADegrees, j2000.Dec);
            }

            return new MountSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                RaJNow = raJNow,
                DecJNow = decJNow,
                RaJ2000 = raJ2000,
                DecJ2000 = decJ2000,
                Azimuth = info.Azimuth,
                Altitude = info.Altitude,
                SiderealTime = info.SiderealTime,
                Slewing = info.Slewing,
                TrackingEnabled = info.TrackingEnabled,
                TrackingMode = info.TrackingRate.TrackingMode.ToString(),
                AtPark = info.AtPark,
                // KStars: 0 west, 1 east. NINA: pierEast 0, pierWest 1.
                PierSide = info.SideOfPier switch { PierSide.pierWest => 0, PierSide.pierEast => 1, _ => -1 },
                SiteLatitude = info.SiteLatitude,
                SiteLongitude = info.SiteLongitude,
                SiteElevation = info.SiteElevation,
                CanFindHome = info.CanFindHome,
                AtHome = info.AtHome,
                MaxAxisRate = info.PrimaryAxisRates?.Count > 0 ? info.PrimaryAxisRates.Max(r => r.Item2) : double.NaN,
                TimeToMeridianFlip = info.TimeToMeridianFlip,
            };
        }
    }

    public CameraSnapshot? Camera
    {
        get
        {
            var info = cameraInfo;
            var name = NameOf(info, profileService.ActiveProfile?.CameraSettings?.Id, "NINA Camera");
            if (name == null) return null;
            if (info is not { Connected: true }) return new CameraSnapshot { Name = name };

            var maxBin = info.BinningModes?.Count > 0 ? info.BinningModes.Max(m => (int)m.X) : 1;
            return new CameraSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                IsExposing = info.IsExposing,
                BinX = info.BinX,
                BinY = info.BinY,
                MaxBin = maxBin,
                XSize = info.XSize,
                YSize = info.YSize,
                PixelSize = info.PixelSize,
                BitDepth = info.BitDepth,
                ExposureMin = info.ExposureMin,
                ExposureMax = info.ExposureMax,
                IsColor = info.SensorType != SensorType.Monochrome,
                CanSetTemperature = info.CanSetTemperature,
                Temperature = info.Temperature,
                TemperatureSetPoint = info.TemperatureSetPoint,
                CoolerOn = info.CoolerOn,
                CoolerPower = info.CoolerPower,
                AtTargetTemp = camera.AtTargetTemp,
                CanGetGain = info.CanGetGain,
                CanSetGain = info.CanSetGain,
                Gain = info.Gain,
                GainMin = info.GainMin,
                GainMax = info.GainMax,
                CanSetOffset = info.CanSetOffset,
                Offset = info.Offset,
                OffsetMin = info.OffsetMin,
                OffsetMax = info.OffsetMax,
            };
        }
    }

    private List<FilterInfo> Filters() =>
        profileService.ActiveProfile?.FilterWheelSettings?.FilterWheelFilters?.ToList() ?? new List<FilterInfo>();

    public FilterWheelSnapshot? FilterWheel
    {
        get
        {
            var info = filterWheelInfo;
            var name = NameOf(info, profileService.ActiveProfile?.FilterWheelSettings?.Id, "NINA Filter Wheel");
            if (name == null) return null;
            if (info is not { Connected: true }) return new FilterWheelSnapshot { Name = name };

            var filters = Filters();
            var selected = info.SelectedFilter;
            return new FilterWheelSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                IsMoving = info.IsMoving,
                Filters = filters.Select(f => f.Name).ToList(),
                SelectedIndex = selected == null ? -1 : filters.FindIndex(f => f.Position == selected.Position),
            };
        }
    }

    // ------------------------------------------------------------------
    // Commands
    // ------------------------------------------------------------------


    private static Coordinates Coordinates(double ra, double dec, bool j2000) =>
        new(Angle.ByDegree(ra), Angle.ByDegree(dec), j2000 ? Epoch.J2000 : Epoch.JNOW);

    public async Task SlewAsync(double raDegrees, double decDegrees, bool j2000, CancellationToken token)
    {
        if (!await telescope.SlewToCoordinatesAsync(Coordinates(raDegrees, decDegrees, j2000), token))
            throw new InvalidOperationException("NINA could not slew the mount");
    }

    public async Task SyncAsync(double raDegrees, double decDegrees, bool j2000)
    {
        if (!await telescope.Sync(Coordinates(raDegrees, decDegrees, j2000)))
            throw new InvalidOperationException("NINA could not sync the mount");
    }

    public Task StopSlewAsync()
    {
        telescope.StopSlew();
        return Task.CompletedTask;
    }

    public async Task ParkAsync(CancellationToken token)
    {
        if (!await telescope.ParkTelescope(noProgress, token))
            throw new InvalidOperationException("NINA could not park the mount");
    }

    public async Task UnparkAsync(CancellationToken token)
    {
        if (!await telescope.UnparkTelescope(noProgress, token))
            throw new InvalidOperationException("NINA could not unpark the mount");
    }

    /// <summary>
    /// NINA reads the mode back right after setting it, and some drivers (the Alpaca
    /// simulator) still report the old one then. So a "no" is checked against NINA's
    /// next mount updates before it counts as a failure.
    /// </summary>
    public async Task SetTrackingAsync(string mode)
    {
        var trackingMode = Enum.Parse<TrackingMode>(mode);
        if (telescope.SetTrackingMode(trackingMode)) return;

        var tracking = trackingMode != TrackingMode.Stopped;
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(500).ConfigureAwait(false);
            if (telescope.GetInfo().TrackingEnabled == tracking) return;
        }
        throw new InvalidOperationException($"NINA could not set tracking to {mode}");
    }

    /// <summary>Starts cooling and returns at once: reaching the target can take many minutes.</summary>
    public Task CoolAsync(double temperature)
    {
        Run($"Cooling to {temperature} C", () => camera.CoolCamera(temperature, TimeSpan.Zero, noProgress, CancellationToken.None));
        return Task.CompletedTask;
    }

    public Task WarmAsync()
    {
        Run("Warming", () => camera.WarmCamera(TimeSpan.Zero, noProgress, CancellationToken.None));
        return Task.CompletedTask;
    }

    private void Run(string what, Func<Task<bool>> work) => _ = Task.Run(async () =>
    {
        try
        {
            if (!await work()) log.Warn($"{what} did not finish");
        }
        catch (Exception ex)
        {
            log.Error($"{what} failed: {ex.Message}");
        }
    });

    public Task SetBinningAsync(int x, int y)
    {
        camera.SetBinning((short)x, (short)y);
        return Task.CompletedTask;
    }

    public async Task ChangeFilterAsync(int index, CancellationToken token)
    {
        var filters = Filters();
        if (index < 0 || index >= filters.Count) throw new InvalidOperationException($"There is no filter {index + 1}");
        await filterWheel.ChangeFilter(filters[index], token, noProgress);
    }

    public async Task CaptureAsync(CaptureRequest request, CancellationToken token)
    {
        var filters = Filters();
        var filter = request.FilterIndex is { } i && i >= 0 && i < filters.Count ? filters[i] : null;
        var sequence = new CaptureSequence(request.Exposure, request.ImageType, filter, new BinningMode((short)request.BinX, (short)request.BinY), 1)
        {
            Gain = request.Gain ?? -1,
            Offset = request.Offset ?? -1,
        };

        var data = await imaging.CaptureImage(sequence, token, noProgress);
        if (data == null) throw new InvalidOperationException("NINA did not return an image");
        // Shows the image in NINA and raises ImagePrepared, which sends it on.
        await imaging.PrepareImage(data, new PrepareImageParameters(autoStretch: true, detectStars: false), token);
        await lastForward;
    }

    public void AbortExposure() => camera.AbortExposure();

    // ------------------------------------------------------------------
    // Previews
    // ------------------------------------------------------------------

    private void OnImagePrepared(object? sender, ImagePreparedEventArgs e)
    {
        if (!WantImages() || e.RenderedImage == null) return;
        var rendered = e.RenderedImage;
        var kind = imageKind;
        lastForward = Task.Run(async () =>
        {
            try
            {
                var preview = await MakePreviewAsync(rendered, kind);
                ImageReady?.Invoke(preview);
            }
            catch (Exception ex)
            {
                log.Warn($"Could not make a preview: {ex.Message}");
            }
        });
    }

    /// <summary>Stretch like NINA's own view, shrink to at most 1920 pixels wide and encode as JPEG.</summary>
    private async Task<PreviewImage> MakePreviewAsync(IRenderedImage rendered, ImageKind kind = ImageKind.Preview)
    {
        var settings = profileService.ActiveProfile.ImageSettings;
        var stretched = await rendered.Stretch(settings.AutoStretchFactor, settings.BlackClipping, settings.UnlinkedStretch);
        var statistics = await rendered.RawImageData.Statistics.Task;
        var meta = rendered.RawImageData.MetaData;

        var bitmap = stretched.Image;
        var (jpeg, width, height, color) = bitmap.IsFrozen || bitmap.CheckAccess()
            ? Encode(bitmap)
            : bitmap.Dispatcher.Invoke(() => Encode(bitmap));

        return new PreviewImage
        {
            Jpeg = jpeg,
            Width = width,
            Height = height,
            Channels = color ? 3 : 1,
            Mean = statistics.Mean,
            Median = statistics.Median,
            StdDev = statistics.StDev,
            Min = statistics.Min,
            Max = statistics.Max,
            BitDepth = statistics.BitDepth,
            Exposure = meta.Image.ExposureTime,
            BinX = Math.Max(1, meta.Camera.BinX),
            BinY = Math.Max(1, meta.Camera.BinY),
            Gain = Math.Max(0, meta.Camera.Gain),
            PixelSize = meta.Camera.PixelSize,
            Kind = kind,
            Hfr = rendered.RawImageData.StarDetectionAnalysis?.HFR is { } hfr && hfr > 0 ? hfr : double.NaN,
        };
    }

    private static (byte[] Jpeg, int Width, int Height, bool Color) EncodeOnItsThread(BitmapSource bitmap) =>
        bitmap.IsFrozen || bitmap.CheckAccess() ? Encode(bitmap) : bitmap.Dispatcher.Invoke(() => Encode(bitmap));

    private static (byte[] Jpeg, int Width, int Height, bool Color) Encode(BitmapSource source)
    {
        var color = source.Format != PixelFormats.Gray8 && source.Format != PixelFormats.Gray16 && source.Format != PixelFormats.Gray32Float;
        BitmapSource image = new FormatConvertedBitmap(source, color ? PixelFormats.Bgr24 : PixelFormats.Gray8, null, 0);
        if (image.PixelWidth > PreviewFrame.MaxWidth)
        {
            var scale = (double)PreviewFrame.MaxWidth / image.PixelWidth;
            image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        }

        var encoder = new JpegBitmapEncoder { QualityLevel = PreviewFrame.JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return (stream.ToArray(), image.PixelWidth, image.PixelHeight, color);
    }
}
