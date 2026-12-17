using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace EkosLive.Core;

/// <summary>The capture settings the website last sent, as Ekos keeps them.</summary>
public sealed class CaptureSettings
{
    public double Exposure { get; set; } = 1;
    public int? Gain { get; set; }
    public int? Offset { get; set; }
    public int BinX { get; set; } = 1;
    public int BinY { get; set; } = 1;
    /// <summary>Light, Dark, Flat or Bias.</summary>
    public string FrameType { get; set; } = "Light";
    /// <summary>Filter name, or null to keep the current filter.</summary>
    public string? Filter { get; set; }
    public double? Temperature { get; set; }
}

/// <summary>KStars notification enums (kstars/auxiliary/ksnotification.h).</summary>
public enum Severity { Debug = 0, Info = 1, Warn = 2, Alert = 3 }
public enum Source { General = 0, Indi = 1, Capture = 2, Focus = 3, Align = 4, Mount = 5 }

/// <summary>
/// Answers EkosLive the way KStars/Ekos does, and carries out the commands
/// through NINA's equipment.
/// </summary>
public sealed partial class Bridge : IDisposable
{
    private const int TrainId = 1;
    private const string ProfileName = "NINA";
    // trainModules in StellarMateShared indi/enums.js: Primary .. DarkLibrary.
    private const int TrainModules = 7;

    private static readonly Dictionary<string, string> ImageTypes = new()
    {
        ["Light"] = "SNAPSHOT",
        ["Dark"] = "DARK",
        ["Flat"] = "FLAT",
        ["Bias"] = "BIAS",
    };

    private static readonly string[] TrackModes = { "TRACK_SIDEREAL", "TRACK_LUNAR", "TRACK_SOLAR", "TRACK_KING" };

    private readonly IEkosLiveLink link;
    private readonly INinaEquipment nina;
    private readonly ILog log;
    private readonly TimeSpan refreshPeriod;
    private readonly object sync = new();
    private readonly Channel<(string Type, JsonNode Payload)> commands =
        Channel.CreateUnbounded<(string, JsonNode)>(new UnboundedChannelOptions { SingleReader = true });

    private sealed class Device
    {
        public required DeviceKind Kind { get; init; }
        public required List<JsonObject> Props { get; init; }
        public Dictionary<string, string> Json { get; } = new();
        public JsonObject? Find(string name) => Props.FirstOrDefault(p => (string?)p["name"] == name);
    }

    // Device name -> device, in mount, camera, filter wheel order.
    private List<(string Name, Device Device)> devices = new();
    private string deviceKey = "";
    private readonly Dictionary<string, HashSet<string>> subscriptions = new();
    private string mountStatus = "Idle";
    private int pierSide = -1;
    private volatile string? parking;

    private CancellationTokenSource? captureSource;
    private string captureStatus = "Idle";
    private double exposureRemaining;

    private Timer? timer;
    private Task? commandLoop;
    private CancellationTokenSource? stopSource;

    public Bridge(IEkosLiveLink link, INinaEquipment nina, ILog? log = null, TimeSpan? refreshPeriod = null)
    {
        this.link = link;
        this.nina = nina;
        this.log = log ?? NullLog.Instance;
        this.refreshPeriod = refreshPeriod ?? TimeSpan.FromSeconds(1);
    }

    public CaptureSettings Settings { get; } = new();

    public void Start()
    {
        stopSource = new CancellationTokenSource();
        link.CommandReceived += OnCommand;
        link.ClientStateChanged += OnClientState;
        link.Connected += SendConnection;
        nina.Changed += Refresh;
        nina.ImageReady += OnImage;
        StartExtras();
        commandLoop = Task.Run(() => CommandLoopAsync(stopSource.Token));
        timer = new Timer(_ =>
        {
            if (link.ClientState) Refresh();
        }, null, TimeSpan.Zero, refreshPeriod);
    }

    public void Dispose()
    {
        link.CommandReceived -= OnCommand;
        link.ClientStateChanged -= OnClientState;
        link.Connected -= SendConnection;
        nina.Changed -= Refresh;
        nina.ImageReady -= OnImage;
        StopExtras();
        timer?.Dispose();
        timer = null;
        commands.Writer.TryComplete();
        stopSource?.Cancel();
        captureSource?.Cancel();
    }

    private void OnClientState(bool watching)
    {
        if (!watching) return;
        SendConnection();
        SendStates();
        SendExtraStates();
        Refresh();
    }

    // ------------------------------------------------------------------
    // Devices as INDI properties
    // ------------------------------------------------------------------

    /// <summary>Read NINA's equipment and push what changed to the website.</summary>
    public void Refresh()
    {
        try
        {
            lock (sync) RefreshLocked();
        }
        catch (Exception ex)
        {
            log.Error($"Refresh failed: {ex}");
        }
    }

    private void RefreshLocked()
    {
        var version = nina.Version;
        var mount = nina.Mount;
        var camera = nina.Camera;
        var wheel = nina.FilterWheel;

        var next = new List<(string, Device)>();
        void Add(string? name, DeviceKind kind, Func<List<JsonObject>> props)
        {
            // Two kinds can't share a name: the website keys devices by name.
            if (string.IsNullOrEmpty(name) || next.Any(d => d.Item1 == name)) return;
            next.Add((name, new Device { Kind = kind, Props = props() }));
        }

        Add(mount?.Name, DeviceKind.Mount, () =>
        {
            var props = IndiProperties.Mount(mount!, version);
            if (mount!.Connected) props.AddRange(MountExtraProperties(mount));
            return props;
        });
        Add(camera?.Name, DeviceKind.Camera, () => IndiProperties.Camera(camera!, Settings, exposureRemaining, version));
        Add(wheel?.Name, DeviceKind.FilterWheel, () => IndiProperties.FilterWheel(wheel!, version));
        var focuser = nina.Focuser;
        Add(focuser?.Name, DeviceKind.Focuser, () => IndiProperties.Focuser(focuser!, version));
        var guider = nina.Guider;
        Add(guider?.Name, DeviceKind.Guider, () => IndiProperties.Guider(guider!, version));
        var rotator = nina.Rotator;
        Add(rotator?.Name, DeviceKind.Rotator, () => IndiProperties.Rotator(rotator!, version));
        var dome = nina.Dome;
        Add(dome?.Name, DeviceKind.Dome, () => IndiProperties.Dome(dome!, version));
        var flat = nina.FlatDevice;
        Add(flat?.Name, DeviceKind.FlatDevice, () => IndiProperties.FlatDevice(flat!, version));
        var weather = nina.Weather;
        Add(weather?.Name, DeviceKind.Weather, () => IndiProperties.Weather(weather!, version));
        var safety = nina.SafetyMonitor;
        Add(safety?.Name, DeviceKind.SafetyMonitor, () => IndiProperties.SafetyMonitor(safety!, version));
        var switches = nina.Switches;
        Add(switches?.Name, DeviceKind.Switch, () => IndiProperties.Switches(switches!, version));

        // Push changed properties the website subscribed to.
        foreach (var (name, device) in next)
        {
            var previous = devices.FirstOrDefault(d => d.Name == name).Device;
            subscriptions.TryGetValue(name, out var subscribed);
            foreach (var prop in device.Props)
            {
                var propName = (string)prop["name"]!;
                var compact = IndiProperties.Compact(prop);
                var json = compact.ToJsonString();
                device.Json[propName] = json;
                if (previous != null && subscribed != null && subscribed.Contains(propName)
                    && (!previous.Json.TryGetValue(propName, out var old) || old != json))
                {
                    link.SendResponse(Commands.DevicePropertyGet, compact);
                }
            }
        }
        devices = next;

        // When devices or their properties come and go, send the device list
        // again: the website then reads every device afresh.
        var key = string.Join("|", next.Select(d => $"{d.Item2.Kind}:{d.Item1}:{string.Join(",", d.Item2.Props.Select(p => (string?)p["name"]))}"));
        if (key != deviceKey)
        {
            deviceKey = key;
            log.Info($"Devices: {(next.Count == 0 ? "none" : string.Join(", ", next.Select(d => $"{d.Item2.Kind} {d.Item1}")))}");
            SendDevicesLocked();
            SendTrainsLocked();
        }

        if (mount != null && !string.IsNullOrEmpty(mount.Name))
        {
            UpdateMountState(mount);
            UpdateMountExtras(mount);
        }
        UpdateExtras();
    }

    private string DeviceName(DeviceKind kind) =>
        devices.FirstOrDefault(d => d.Device.Kind == kind).Name ?? "--";

    /// <summary>The flat device's name for the dustcap or lightbox train slot, if it has that part.</summary>
    private string FlatName(bool cover)
    {
        var flat = nina.FlatDevice;
        var name = DeviceName(DeviceKind.FlatDevice);
        if (flat == null || name == "--") return "--";
        return (cover ? flat.HasCover : flat.HasLight) ? name : "--";
    }

    private Device? FindDevice(string? name) =>
        name == null ? null : devices.FirstOrDefault(d => d.Name == name).Device;

    private void SendDevicesLocked()
    {
        var list = new JsonArray();
        foreach (var (name, device) in devices)
        {
            var connected = (int?)device.Find("CONNECTION")?["switches"]?[0]?["state"] == 1;
            var driverInterface = (string?)device.Find("DRIVER_INFO")?["texts"]?[3]?["text"] ?? "0";
            list.Add(new JsonObject
            {
                ["name"] = name,
                ["connected"] = connected,
                ["version"] = nina.Version,
                ["interface"] = int.Parse(driverInterface, CultureInfo.InvariantCulture),
            });
        }
        link.SendResponse(Commands.GetDevices, list);
    }

    private void SendDevice(string? name, bool compact)
    {
        lock (sync)
        {
            var device = FindDevice(name);
            if (device == null) return;
            var properties = new JsonArray(device.Props.Select(p => (JsonNode)(compact ? IndiProperties.Compact(p) : p.DeepClone())).ToArray());
            link.SendResponse(Commands.DeviceGet, new JsonObject { ["device"] = name, ["properties"] = properties });
        }
    }

    private void SendTrainsLocked()
    {
        var train = new JsonObject
        {
            ["id"] = TrainId,
            ["name"] = ProfileName,
            ["profile"] = 1,
            ["mount"] = DeviceName(DeviceKind.Mount),
            ["camera"] = DeviceName(DeviceKind.Camera),
            ["filterwheel"] = DeviceName(DeviceKind.FilterWheel),
            ["focuser"] = DeviceName(DeviceKind.Focuser),
            ["guider"] = DeviceName(DeviceKind.Guider),
            ["rotator"] = DeviceName(DeviceKind.Rotator),
            ["dustcap"] = FlatName(cover: true),
            ["lightbox"] = FlatName(cover: false),
            ["scope"] = "--",
            ["reducer"] = 1,
            ["mount_type"] = "NOT_FOUND",
        };
        link.SendResponse(Commands.TrainGetAll, new JsonArray(train));

        var profiles = new JsonObject();
        for (var i = 0; i < TrainModules; i++) profiles[i.ToString(CultureInfo.InvariantCulture)] = TrainId;
        link.SendResponse(Commands.TrainGetProfiles, profiles);
    }

    // ------------------------------------------------------------------
    // Mount state
    // ------------------------------------------------------------------

    private string MountStatusText(MountSnapshot m)
    {
        if (parking != null) return parking;
        if (!m.Connected) return "Idle";
        if (MotionStatus() is { } moving) return moving;
        if (m.AtPark) return "Parked";
        if (m.Slewing) return "Slewing";
        if (m.TrackingEnabled) return "Tracking";
        return "Idle";
    }

    private void UpdateMountState(MountSnapshot m)
    {
        var status = MountStatusText(m);
        if (status != mountStatus)
        {
            mountStatus = status;
            link.SendResponse(Commands.NewMountState, new JsonObject { ["status"] = status });
        }
        if (m.PierSide != pierSide)
        {
            pierSide = m.PierSide;
            link.SendResponse(Commands.NewMountState, new JsonObject { ["pierSide"] = pierSide });
        }
        if (!m.Connected) return;

        var ha = double.IsFinite(m.SiderealTime) ? Sexagesimal.Wrap180(m.SiderealTime * 15 - m.RaJNow) : 0;
        link.SendResponse(Commands.NewMountState, new JsonObject
        {
            ["ra"] = m.RaJNow,
            ["de"] = m.DecJNow,
            ["ra0"] = m.RaJ2000,
            ["de0"] = m.DecJ2000,
            ["az"] = m.Azimuth,
            ["at"] = m.Altitude,
            ["ha"] = ha,
        });
    }

    // ------------------------------------------------------------------
    // Messages to EkosLive
    // ------------------------------------------------------------------

    private void SendConnection() =>
        // The plugin runs inside NINA, so NINA is always online.
        link.SendResponse(Commands.NewConnectionState, new JsonObject { ["connected"] = true, ["online"] = true });

    private void SendStates()
    {
        link.SendResponse(Commands.NewCaptureState, new JsonObject { ["status"] = captureStatus });
        if (nina.Mount != null)
        {
            link.SendResponse(Commands.NewMountState, new JsonObject
            {
                ["status"] = mountStatus,
                ["target"] = "",
                ["slewRate"] = 0,
                ["pierSide"] = pierSide,
            });
        }
    }

    private void SendProfiles()
    {
        string mount, camera, wheel, guiderName, focuserName, domeName, weatherName;
        lock (sync)
        {
            mount = DeviceName(DeviceKind.Mount);
            camera = DeviceName(DeviceKind.Camera);
            wheel = DeviceName(DeviceKind.FilterWheel);
            guiderName = DeviceName(DeviceKind.Guider);
            focuserName = DeviceName(DeviceKind.Focuser);
            domeName = DeviceName(DeviceKind.Dome);
            weatherName = DeviceName(DeviceKind.Weather);
        }
        var profile = new JsonObject
        {
            ["name"] = ProfileName,
            ["auto_connect"] = true,
            ["port_selector"] = false,
            ["mode"] = "local",
            ["remote_host"] = "",
            ["remote_port"] = 7624,
            ["guiding"] = 0,
            ["remote_guiding_host"] = "",
            ["remote_guiding_port"] = 0,
            ["use_web_manager"] = false,
            ["mount"] = mount,
            ["ccd"] = camera,
            ["guider"] = guiderName,
            ["focuser"] = focuserName,
            ["filter"] = wheel,
            ["ao"] = "--",
            ["dome"] = domeName,
            ["weather"] = weatherName,
            ["aux1"] = "--",
            ["aux2"] = "--",
            ["aux3"] = "--",
            ["aux4"] = "--",
            ["remote"] = "",
            ["driver_source"] = 0,
            ["drivers"] = new JsonObject(),
        };
        link.SendResponse(Commands.GetProfiles, new JsonObject { ["selectedProfile"] = ProfileName, ["profiles"] = new JsonArray(profile) });
    }

    private JsonObject CaptureSettingsPayload()
    {
        var s = Settings;
        var camera = nina.Camera;
        return new JsonObject
        {
            ["captureExposureN"] = s.Exposure,
            ["captureGainN"] = s.Gain ?? camera?.Gain ?? 0,
            ["captureOffsetN"] = s.Offset ?? camera?.Offset ?? 0,
            ["captureBinHN"] = s.BinX,
            ["captureBinVN"] = s.BinY,
            ["captureTypeS"] = s.FrameType,
            ["FilterPosCombo"] = s.Filter ?? "--",
            ["cameraTemperatureN"] = s.Temperature ?? (camera != null && double.IsFinite(camera.TemperatureSetPoint) ? camera.TemperatureSetPoint : 0),
            ["cameraTemperatureS"] = false,
        };
    }

    private void SetCaptureState(JsonObject state)
    {
        if ((string?)state["status"] is { } status) captureStatus = status;
        state["train"] = ProfileName;
        link.SendResponse(Commands.NewCaptureState, state);
    }

    public void Notify(string message, Severity severity = Severity.Info, Source source = Source.General) =>
        link.SendEvent(Commands.NewNotification, new JsonObject
        {
            ["source"] = (int)source,
            ["severity"] = (int)severity,
            ["message"] = message,
            ["uuid"] = PreviewFrame.NewUuid(),
        });

    // ------------------------------------------------------------------
    // Commands from EkosLive, handled in the order they arrive
    // ------------------------------------------------------------------

    private void OnCommand(string type, JsonNode payload) => commands.Writer.TryWrite((type, payload));

    private async Task CommandLoopAsync(CancellationToken token)
    {
        try
        {
            await foreach (var (type, payload) in commands.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await HandleCommandAsync(type, payload).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    log.Error($"{type} failed: {ex.Message}");
                    Notify($"{type}: {ex.Message}", Severity.Warn);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    /// <summary>Run a long task without holding up the next command.</summary>
    private void Background(string what, Func<Task> work, Source source = Source.General) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Aborted on purpose.
            }
            catch (Exception ex)
            {
                log.Error($"{what} failed: {ex.Message}");
                Notify($"{what}: {ex.Message}", Severity.Warn, source);
            }
            finally
            {
                Refresh();
            }
        });

    /// <summary>Handle one command. Public for tests.</summary>
    public async Task HandleCommandAsync(string type, JsonNode payload)
    {
        switch (type)
        {
            // Bootstrap queries the server and website send.
            case Commands.GetConnection:
                SendConnection();
                return;
            case Commands.GetProfiles:
                SendProfiles();
                return;
            case Commands.GetDrivers:
            case Commands.GetScopes:
                link.SendResponse(type, new JsonArray());
                return;
            case Commands.GetStates:
                SendStates();
                return;
            case Commands.GetDevices:
                lock (sync) SendDevicesLocked();
                return;
            case Commands.TrainGetAll:
            case Commands.TrainGetProfiles:
                lock (sync) SendTrainsLocked();
                return;

            // INDI-style device access.
            case Commands.DeviceGet:
                SendDevice(Payload.Text(payload, "device"), Payload.Bool(payload, "compact") == true);
                return;
            case Commands.DevicePropertyGet:
                lock (sync)
                {
                    var prop = FindDevice(Payload.Text(payload, "device"))?.Find(Payload.Text(payload, "property") ?? "");
                    if (prop != null)
                        link.SendResponse(Commands.DevicePropertyGet, Payload.Bool(payload, "compact") == false ? prop.DeepClone() : IndiProperties.Compact(prop));
                }
                return;
            case Commands.DevicePropertySubscribe:
                Subscribe(payload, true);
                return;
            case Commands.DevicePropertyUnsubscribe:
                Subscribe(payload, false);
                return;
            case Commands.DevicePropertySet:
                await SetPropertyAsync(payload).ConfigureAwait(false);
                Refresh();
                return;

            // Mount.
            case Commands.MountGotoRaDe:
            {
                var (ra, dec, j2000) = ReadCoordinates(payload);
                log.Info($"Slewing to RA {ra:F4} Dec {dec:F4} ({(j2000 ? "J2000" : "JNow")}, degrees)");
                lastTarget = (ra, dec, j2000);
                Background("Slew", () => nina.SlewAsync(ra, dec, j2000, CancellationToken.None), Source.Mount);
                return;
            }
            case Commands.MountSyncRaDe:
            {
                var (ra, dec, j2000) = ReadCoordinates(payload);
                await nina.SyncAsync(ra, dec, j2000).ConfigureAwait(false);
                Refresh();
                return;
            }
            case Commands.MountPark:
                Park(true);
                return;
            case Commands.MountUnpark:
                Park(false);
                return;
            case Commands.MountAbort:
                await nina.StopSlewAsync().ConfigureAwait(false);
                Refresh();
                return;
            case Commands.MountSetTracking:
                await nina.SetTrackingAsync(Payload.Bool(payload, "enabled") == true ? "Sidereal" : "Stopped").ConfigureAwait(false);
                Refresh();
                return;
            case Commands.MountGotoTarget:
            case Commands.MountSyncTarget:
                Notify("Goto by object name is not available with NINA yet. Use RA and Dec.", Severity.Warn, Source.Mount);
                return;

            // Capture.
            case Commands.CaptureSetAllSettings:
                ApplyCaptureSettings(payload);
                return;
            case Commands.CaptureGetAllSettings:
                link.SendResponse(Commands.CaptureGetAllSettings, CaptureSettingsPayload());
                return;
            case Commands.CapturePreview:
                StartCapture(false);
                return;
            case Commands.CaptureLoop:
                StartCapture(true);
                return;
            default:
                if (await HandleExtraAsync(type, payload).ConfigureAwait(false)) return;
                log.Debug($"Ignoring {type}");
                return;
        }
    }

    private void Subscribe(JsonNode payload, bool enable)
    {
        lock (sync)
        {
            var name = Payload.Text(payload, "device");
            if (name == null)
            {
                if (!enable) subscriptions.Clear();
                return;
            }
            var device = FindDevice(name);
            if (!subscriptions.TryGetValue(name, out var set)) subscriptions[name] = set = new HashSet<string>();

            IEnumerable<string> names;
            var properties = Payload.TextList(payload, "properties");
            var groups = Payload.TextList(payload, "groups");
            if (properties.Count > 0) names = properties;
            else if (device != null && groups.Count > 0)
                names = device.Props.Where(p => groups.Contains((string?)p["group"] ?? "")).Select(p => (string)p["name"]!);
            else names = device?.Props.Select(p => (string)p["name"]!) ?? Enumerable.Empty<string>();

            foreach (var n in names)
            {
                if (enable) set.Add(n);
                else set.Remove(n);
            }
        }
    }

    // ------------------------------------------------------------------
    // Mount commands
    // ------------------------------------------------------------------

    /// <summary>RA text in hours and Dec text in degrees, to degrees.</summary>
    private static (double Ra, double Dec, bool J2000) ReadCoordinates(JsonNode payload)
    {
        var raText = Payload.Text(payload, "ra");
        var decText = Payload.Text(payload, "de");
        var ra = Sexagesimal.Parse(raText);
        var dec = Sexagesimal.Parse(decText);
        if (!double.IsFinite(ra) || !double.IsFinite(dec))
            throw new InvalidOperationException($"Can't read the coordinates RA \"{raText}\" Dec \"{decText}\"");
        return (ra * 15, dec, Payload.Bool(payload, "isJ2000") == true);
    }

    private void Park(bool park)
    {
        parking = park ? "Parking" : null;
        Refresh();
        Background(park ? "Park" : "Unpark", async () =>
        {
            try
            {
                await (park ? nina.ParkAsync(CancellationToken.None) : nina.UnparkAsync(CancellationToken.None)).ConfigureAwait(false);
            }
            finally
            {
                parking = null;
            }
        }, Source.Mount);
    }

    // ------------------------------------------------------------------
    // Property changes
    // ------------------------------------------------------------------

    private async Task SetPropertyAsync(JsonNode payload)
    {
        var name = Payload.Text(payload, "device");
        var property = Payload.Text(payload, "property") ?? "";
        DeviceKind kind;
        lock (sync)
        {
            var device = FindDevice(name) ?? throw new InvalidOperationException($"Unknown device {name}");
            kind = device.Kind;
        }

        var elements = payload["elements"] as JsonArray ?? new JsonArray();
        JsonNode? Element(string n) => elements.FirstOrDefault(e => Payload.Text(e, "name") == n);
        bool On(string n)
        {
            var state = Element(n)?["state"];
            return state is JsonValue v && ((v.TryGetValue(out int i) && i == 1) || (v.TryGetValue(out bool b) && b));
        }
        double Value(string n) => Payload.Number(Element(n), "value") ?? double.NaN;

        if (property == "CONNECTION")
        {
            var connect = On("CONNECT");
            Background(connect ? "Connect" : "Disconnect", () => connect ? nina.ConnectAsync(kind) : nina.DisconnectAsync(kind));
            return;
        }

        switch (kind, property)
        {
            case (DeviceKind.Mount, "TELESCOPE_PARK"):
                Park(On("PARK"));
                return;
            case (DeviceKind.Mount, "TELESCOPE_TRACK_STATE"):
                await nina.SetTrackingAsync(On("TRACK_ON") ? "Sidereal" : "Stopped").ConfigureAwait(false);
                return;
            case (DeviceKind.Mount, "TELESCOPE_TRACK_MODE"):
            {
                var mode = TrackModes.FirstOrDefault(On);
                if (mode != null)
                    await nina.SetTrackingAsync(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(mode[6..].ToLowerInvariant())).ConfigureAwait(false);
                return;
            }
            case (DeviceKind.Mount, "TELESCOPE_ABORT_MOTION"):
                await nina.StopSlewAsync().ConfigureAwait(false);
                return;
            case (DeviceKind.Mount, "EQUATORIAL_EOD_COORD"):
            {
                var ra = Value("RA") * 15;
                var dec = Value("DEC");
                if (!double.IsFinite(ra) || !double.IsFinite(dec)) return;
                lastTarget = (ra, dec, false);
                Background("Slew", () => nina.SlewAsync(ra, dec, false, CancellationToken.None), Source.Mount);
                return;
            }

            case (DeviceKind.Camera, "CCD_TEMPERATURE"):
            {
                var temperature = Value("CCD_TEMPERATURE_VALUE");
                if (!double.IsFinite(temperature)) return;
                Settings.Temperature = temperature;
                await nina.CoolAsync(temperature).ConfigureAwait(false);
                return;
            }
            case (DeviceKind.Camera, "CCD_COOLER"):
            {
                if (!On("COOLER_ON"))
                {
                    await nina.WarmAsync().ConfigureAwait(false);
                    return;
                }
                var setPoint = Settings.Temperature ?? nina.Camera?.TemperatureSetPoint ?? 0;
                await nina.CoolAsync(double.IsFinite(setPoint) ? setPoint : 0).ConfigureAwait(false);
                return;
            }
            case (DeviceKind.Camera, "CCD_GAIN"):
                if (double.IsFinite(Value("GAIN"))) Settings.Gain = (int)Math.Round(Value("GAIN"));
                return;
            case (DeviceKind.Camera, "CCD_OFFSET"):
                if (double.IsFinite(Value("OFFSET"))) Settings.Offset = (int)Math.Round(Value("OFFSET"));
                return;
            case (DeviceKind.Camera, "CCD_BINNING"):
            {
                if (Value("HOR_BIN") >= 1) Settings.BinX = (int)Value("HOR_BIN");
                if (Value("VER_BIN") >= 1) Settings.BinY = (int)Value("VER_BIN");
                await nina.SetBinningAsync(Settings.BinX, Settings.BinY).ConfigureAwait(false);
                return;
            }
            case (DeviceKind.Camera, "CCD_FRAME_TYPE"):
            {
                var type = new[] { "Light", "Bias", "Dark", "Flat" }.FirstOrDefault(t => On($"FRAME_{t.ToUpperInvariant()}"));
                if (type != null) Settings.FrameType = type;
                return;
            }
            case (DeviceKind.Camera, "CCD_ABORT_EXPOSURE"):
                AbortCapture();
                return;
            case (DeviceKind.Camera, "CCD_EXPOSURE"):
            {
                var exposure = Value("CCD_EXPOSURE_VALUE");
                if (double.IsFinite(exposure)) Settings.Exposure = exposure;
                StartCapture(false);
                return;
            }

            case (DeviceKind.FilterWheel, "FILTER_SLOT"):
            {
                // INDI slots start at 1.
                var slot = (int)Value("FILTER_SLOT_VALUE");
                var count = nina.FilterWheel?.Filters.Count ?? 0;
                if (slot < 1 || slot > count) throw new InvalidOperationException($"There is no filter in slot {slot}");
                Background("Change filter", () => nina.ChangeFilterAsync(slot - 1, CancellationToken.None));
                return;
            }
        }

        if (await SetExtraPropertyAsync(kind, property, payload, On, Value).ConfigureAwait(false)) return;

        log.Debug($"Ignoring {property} on {name}");
        Notify($"{property} can't be changed through NINA yet.", Severity.Warn, Source.Indi);
    }

    // ------------------------------------------------------------------
    // Capture
    // ------------------------------------------------------------------

    private void ApplyCaptureSettings(JsonNode payload)
    {
        var s = Settings;
        if (Payload.Number(payload, "captureExposureN") is { } exposure && exposure > 0) s.Exposure = exposure;
        if (Payload.Number(payload, "captureGainN") is { } gain) s.Gain = (int)Math.Round(gain);
        if (Payload.Number(payload, "captureOffsetN") is { } offset) s.Offset = (int)Math.Round(offset);
        if (Payload.Number(payload, "captureBinHN") is { } binX && binX >= 1) s.BinX = (int)binX;
        if (Payload.Number(payload, "captureBinVN") is { } binY && binY >= 1) s.BinY = (int)binY;
        if (Payload.Text(payload, "captureTypeS") is { } type && ImageTypes.ContainsKey(type)) s.FrameType = type;
        if (payload["FilterPosCombo"] != null)
        {
            var filter = Payload.Text(payload, "FilterPosCombo");
            s.Filter = filter is null or "--" ? null : filter;
        }

        if (Payload.Bool(payload, "cameraTemperatureS") == true && Payload.Number(payload, "cameraTemperatureN") is { } temperature)
        {
            s.Temperature = temperature;
            Background("Cooling", () => nina.CoolAsync(temperature), Source.Capture);
        }
    }

    private int? FilterIndex()
    {
        if (Settings.Filter == null) return null;
        var wheel = nina.FilterWheel;
        if (wheel == null || !wheel.Connected) return null;
        var index = wheel.Filters.ToList().IndexOf(Settings.Filter);
        if (index < 0) throw new InvalidOperationException($"Filter {Settings.Filter} is not in the filter wheel");
        return index;
    }

    private void StartCapture(bool loop)
    {
        CancellationTokenSource source;
        lock (sync)
        {
            if (captureSource != null)
            {
                Notify("The camera is already capturing.", Severity.Warn, Source.Capture);
                return;
            }
            var camera = nina.Camera;
            if (camera == null || !camera.Connected) throw new InvalidOperationException("No camera is connected in NINA");
            captureSource = source = new CancellationTokenSource();
        }
        Background("Capture", () => RunCaptureAsync(loop, source), Source.Capture);
    }

    private async Task RunCaptureAsync(bool loop, CancellationTokenSource source)
    {
        var token = source.Token;
        try
        {
            do
            {
                var s = Settings;
                var request = new CaptureRequest(s.Exposure, s.Gain, s.Offset, s.BinX, s.BinY, ImageTypes[s.FrameType], FilterIndex());
                await ExposeOnceAsync(request, token).ConfigureAwait(false);
                SetCaptureState(new JsonObject { ["status"] = "Image Received" });
            } while (loop && !token.IsCancellationRequested);
        }
        finally
        {
            exposureRemaining = 0;
            lock (sync) captureSource = null;
            SetCaptureState(new JsonObject { ["status"] = token.IsCancellationRequested ? "Aborted" : "Idle" });
            source.Dispose();
        }
    }

    private async Task ExposeOnceAsync(CaptureRequest request, CancellationToken token)
    {
        var started = DateTime.UtcNow;
        exposureRemaining = request.Exposure;
        SetCaptureState(new JsonObject { ["status"] = "Capturing", ["expr"] = request.Exposure, ["expv"] = request.Exposure });

        using var progress = new Timer(_ =>
        {
            var remaining = Math.Max(0, request.Exposure - (DateTime.UtcNow - started).TotalSeconds);
            exposureRemaining = remaining;
            SetCaptureState(new JsonObject { ["expv"] = Math.Round(remaining, 1), ["expr"] = request.Exposure });
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        await nina.CaptureAsync(request, token).ConfigureAwait(false);
    }

    private void AbortCapture()
    {
        CancellationTokenSource? source;
        lock (sync) source = captureSource;
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
        try
        {
            nina.AbortExposure();
        }
        catch (Exception ex)
        {
            log.Debug($"Abort: {ex.Message}");
        }
    }

    private void OnImage(PreviewImage image)
    {
        try
        {
            // Align and focus frames go to their own pages, as KStars marks them.
            var uuid = image.Kind switch
            {
                ImageKind.Align => "+A",
                ImageKind.Focus => "+F",
                _ => PreviewFrame.NewUuid(),
            };
            var metadata = PreviewFrame.Metadata(image, uuid);
            if (double.IsFinite(image.Hfr)) metadata["hfr"] = Math.Round(image.Hfr, 2);
            var sent = link.SendImage(PreviewFrame.Build(metadata, image.Jpeg));
            log.Info($"Preview {metadata["resolution"]}, {metadata["size"]}{(sent ? "" : " (not sent: no browser watching)")}");
        }
        catch (Exception ex)
        {
            log.Warn($"Could not send the preview: {ex.Message}");
        }
    }
}

/// <summary>Reading values from website payloads, which send numbers both as numbers and as text.</summary>
internal static class Payload
{
    public static string? Text(JsonNode? node, string key) => node?[key] switch
    {
        null => null,
        JsonValue v when v.TryGetValue(out string? s) => s,
        JsonValue v => v.ToJsonString(),
        _ => null,
    };

    public static double? Number(JsonNode? node, string key)
    {
        if (node?[key] is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return double.IsFinite(d) ? d : null;
        if (v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    public static bool? Bool(JsonNode? node, string key)
    {
        if (node?[key] is not JsonValue v) return null;
        if (v.TryGetValue(out bool b)) return b;
        if (v.TryGetValue(out double d)) return d != 0;
        return null;
    }

    public static List<string> TextList(JsonNode? node, string key) =>
        node?[key] is JsonArray array
            ? array.Select(e => e is JsonValue v && v.TryGetValue(out string? s) ? s : null).Where(s => s != null).Select(s => s!).ToList()
            : new List<string>();
}
