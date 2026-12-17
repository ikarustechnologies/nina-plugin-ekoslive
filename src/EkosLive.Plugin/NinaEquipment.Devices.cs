using EkosLive.Core;
using NINA.Core.Model;
using NINA.Equipment.Equipment.MyDome;
using NINA.Equipment.Equipment.MyFlatDevice;
using NINA.Equipment.Equipment.MyFocuser;
using NINA.Equipment.Equipment.MyGuider;
using NINA.Equipment.Equipment.MyRotator;
using NINA.Equipment.Equipment.MySafetyMonitor;
using NINA.Equipment.Equipment.MySwitch;
using NINA.Equipment.Equipment.MyWeatherData;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.Mediator;

namespace EkosLive.Plugin;

// The other devices of NINA's equipment tab: focuser, guider, rotator,
// dome, flat panel, weather, safety monitor and switches.
public sealed partial class NinaEquipment : IFocuserConsumer, IGuiderConsumer, IRotatorConsumer, IDomeConsumer,
    IFlatDeviceConsumer, IWeatherDataConsumer, ISafetyMonitorConsumer, ISwitchConsumer
{
    private const string NoGuider = "No_Guider";

    private FocuserInfo? focuserInfo;
    private GuiderInfo? guiderInfo;
    private RotatorInfo? rotatorInfo;
    private DomeInfo? domeInfo;
    private FlatDeviceInfo? flatInfo;
    private WeatherDataInfo? weatherInfo;
    private SafetyMonitorInfo? safetyInfo;
    private SwitchInfo? switchInfo;

    private void RegisterExtras()
    {
        nina.Focuser.RegisterConsumer(this);
        nina.Guider.RegisterConsumer(this);
        nina.Rotator.RegisterConsumer(this);
        nina.Dome.RegisterConsumer(this);
        nina.FlatDevice.RegisterConsumer(this);
        nina.Weather.RegisterConsumer(this);
        nina.SafetyMonitor.RegisterConsumer(this);
        nina.Switch.RegisterConsumer(this);
        nina.Guider.GuideEvent += OnGuideEvent;
        nina.Guider.GuidingStarted += OnGuidingStarted;
        nina.Guider.GuidingStopped += OnGuidingStopped;
        nina.ImageSave.ImageSaved += OnImageSaved;
        RegisterLiveStack();
    }

    private void RemoveExtras()
    {
        nina.Focuser.RemoveConsumer(this);
        nina.Guider.RemoveConsumer(this);
        nina.Rotator.RemoveConsumer(this);
        nina.Dome.RemoveConsumer(this);
        nina.FlatDevice.RemoveConsumer(this);
        nina.Weather.RemoveConsumer(this);
        nina.SafetyMonitor.RemoveConsumer(this);
        nina.Switch.RemoveConsumer(this);
        nina.Guider.GuideEvent -= OnGuideEvent;
        nina.Guider.GuidingStarted -= OnGuidingStarted;
        nina.Guider.GuidingStopped -= OnGuidingStopped;
        nina.ImageSave.ImageSaved -= OnImageSaved;
        RemoveLiveStack();
    }

    private void Update<T>(ref T? field, T info)
    {
        field = info;
        Changed?.Invoke();
    }

    public void UpdateDeviceInfo(FocuserInfo deviceInfo) => Update(ref focuserInfo, deviceInfo);
    public void UpdateDeviceInfo(GuiderInfo deviceInfo) => Update(ref guiderInfo, deviceInfo);
    public void UpdateDeviceInfo(RotatorInfo deviceInfo) => Update(ref rotatorInfo, deviceInfo);
    public void UpdateDeviceInfo(DomeInfo deviceInfo) => Update(ref domeInfo, deviceInfo);
    public void UpdateDeviceInfo(FlatDeviceInfo deviceInfo) => Update(ref flatInfo, deviceInfo);
    public void UpdateDeviceInfo(WeatherDataInfo deviceInfo) => Update(ref weatherInfo, deviceInfo);
    public void UpdateDeviceInfo(SafetyMonitorInfo deviceInfo) => Update(ref safetyInfo, deviceInfo);
    public void UpdateDeviceInfo(SwitchInfo deviceInfo) => Update(ref switchInfo, deviceInfo);
    public void UpdateUserFocused(FocuserInfo info) => Update(ref focuserInfo, info);

    private static string? Chosen(string? id, string standIn) =>
        string.IsNullOrEmpty(id) || id == NoDevice || id == NoGuider ? null : standIn;

    private string? Named(NINA.Equipment.Equipment.DeviceInfo? info, string? chosenId, string standIn) =>
        info is { Connected: true } && !string.IsNullOrEmpty(info.Name) ? info.Name : Chosen(chosenId, standIn);

    public FocuserSnapshot? Focuser
    {
        get
        {
            var info = focuserInfo;
            var name = Named(info, profileService.ActiveProfile?.FocuserSettings?.Id, "NINA Focuser");
            if (name == null) return null;
            if (info is not { Connected: true }) return new FocuserSnapshot { Name = name };
            return new FocuserSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                Position = info.Position,
                IsMoving = info.IsMoving,
                Temperature = info.Temperature,
            };
        }
    }

    public GuiderSnapshot? Guider
    {
        get
        {
            var info = guiderInfo;
            var name = Named(info, profileService.ActiveProfile?.GuiderSettings?.GuiderName, "NINA Guider");
            if (name == null) return null;
            if (info is not { Connected: true }) return new GuiderSnapshot { Name = name };
            return new GuiderSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                CanClearCalibration = info.CanClearCalibration,
                RmsRa = info.RMSError?.RA?.Arcseconds ?? 0,
                RmsDec = info.RMSError?.Dec?.Arcseconds ?? 0,
            };
        }
    }

    public RotatorSnapshot? Rotator
    {
        get
        {
            var info = rotatorInfo;
            var name = Named(info, profileService.ActiveProfile?.RotatorSettings?.Id, "NINA Rotator");
            if (name == null) return null;
            if (info is not { Connected: true }) return new RotatorSnapshot { Name = name };
            return new RotatorSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                Angle = info.MechanicalPosition,
                IsMoving = info.IsMoving,
                CanReverse = info.CanReverse,
                Reverse = info.Reverse,
            };
        }
    }

    public DomeSnapshot? Dome
    {
        get
        {
            var info = domeInfo;
            var name = Named(info, profileService.ActiveProfile?.DomeSettings?.Id, "NINA Dome");
            if (name == null) return null;
            if (info is not { Connected: true }) return new DomeSnapshot { Name = name };
            return new DomeSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                Azimuth = double.IsFinite(info.Azimuth) ? info.Azimuth : 0,
                Slewing = info.Slewing,
                AtPark = info.AtPark,
                CanPark = info.CanPark,
                CanSetShutter = info.CanSetShutter,
                CanSetAzimuth = info.CanSetAzimuth,
                Shutter = info.ShutterStatus switch
                {
                    ShutterState.ShutterOpen => "Open",
                    ShutterState.ShutterClosed => "Closed",
                    ShutterState.ShutterOpening => "Opening",
                    ShutterState.ShutterClosing => "Closing",
                    ShutterState.ShutterError => "Error",
                    _ => "None",
                },
                Following = info.ApplicationFollowing || info.DriverFollowing,
            };
        }
    }

    public FlatDeviceSnapshot? FlatDevice
    {
        get
        {
            var info = flatInfo;
            var name = Named(info, profileService.ActiveProfile?.FlatDeviceSettings?.Id, "NINA Flat Panel");
            if (name == null) return null;
            if (info is not { Connected: true }) return new FlatDeviceSnapshot { Name = name };
            return new FlatDeviceSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                HasCover = info.SupportsOpenClose,
                Cover = info.CoverState.ToString(),
                HasLight = info.SupportsOnOff,
                LightOn = info.LightOn,
                Brightness = info.Brightness,
                MinBrightness = info.MinBrightness,
                MaxBrightness = info.MaxBrightness,
            };
        }
    }

    public WeatherSnapshot? Weather
    {
        get
        {
            var info = weatherInfo;
            var name = Named(info, profileService.ActiveProfile?.WeatherDataSettings?.Id, "NINA Weather");
            if (name == null) return null;
            if (info is not { Connected: true }) return new WeatherSnapshot { Name = name };
            return new WeatherSnapshot
            {
                Name = name,
                DisplayName = info.DisplayName ?? "",
                Connected = true,
                // INDI weather names where they exist, so the website labels them.
                Readings = new (string, string, double)[]
                {
                    ("WEATHER_TEMPERATURE", "Temperature (C)", info.Temperature),
                    ("WEATHER_HUMIDITY", "Humidity %", info.Humidity),
                    ("WEATHER_DEWPOINT", "Dew Point (C)", info.DewPoint),
                    ("WEATHER_PRESSURE", "Pressure (hPa)", info.Pressure),
                    ("WEATHER_CLOUD_COVER", "Cloud Cover %", info.CloudCover),
                    ("WEATHER_RAIN_RATE", "Rain (mm/h)", info.RainRate),
                    ("WEATHER_SKY_BRIGHTNESS", "Sky Brightness (lux)", info.SkyBrightness),
                    ("WEATHER_SKY_QUALITY", "Sky Quality (mag/arcsec^2)", info.SkyQuality),
                    ("WEATHER_SKY_TEMPERATURE", "Sky Temperature (C)", info.SkyTemperature),
                    ("WEATHER_STAR_FWHM", "Star FWHM (arcsec)", info.StarFWHM),
                    ("WEATHER_WIND_DIRECTION", "Wind Direction", info.WindDirection),
                    ("WEATHER_WIND_GUST", "Wind Gust (m/s)", info.WindGust),
                    ("WEATHER_WIND_SPEED", "Wind Speed (m/s)", info.WindSpeed),
                },
            };
        }
    }

    public SafetySnapshot? SafetyMonitor
    {
        get
        {
            var info = safetyInfo;
            var name = Named(info, profileService.ActiveProfile?.SafetyMonitorSettings?.Id, "NINA Safety Monitor");
            if (name == null) return null;
            if (info is not { Connected: true }) return new SafetySnapshot { Name = name };
            return new SafetySnapshot { Name = name, DisplayName = info.DisplayName ?? "", Connected = true, IsSafe = info.IsSafe };
        }
    }

    public SwitchSnapshot? Switches
    {
        get
        {
            var info = switchInfo;
            var name = Named(info, profileService.ActiveProfile?.SwitchSettings?.Id, "NINA Switch");
            if (name == null) return null;
            if (info is not { Connected: true }) return new SwitchSnapshot { Name = name };
            var items = new List<SwitchItem>();
            foreach (var s in info.WritableSwitches ?? Enumerable.Empty<IWritableSwitch>())
                items.Add(new SwitchItem(s.Id, s.Name, s.Value, true, s.Minimum, s.Maximum, s.StepSize));
            foreach (var s in info.ReadonlySwitches ?? Enumerable.Empty<ISwitch>())
                items.Add(new SwitchItem(s.Id, s.Name, s.Value, false, double.MinValue, double.MaxValue, 0));
            return new SwitchSnapshot { Name = name, DisplayName = info.DisplayName ?? "", Connected = true, Switches = items };
        }
    }

    // ------------------------------------------------------------------
    // Connecting
    // ------------------------------------------------------------------

    private (Func<Task<bool>> Connect, Func<Task> Disconnect, Func<Task> Rescan, Func<bool> Connected, Func<string?> Chosen) Device(DeviceKind kind)
    {
        var p = profileService.ActiveProfile;
        return kind switch
        {
            DeviceKind.Mount => (telescope.Connect, telescope.Disconnect, telescope.Rescan, () => telescopeInfo?.Connected == true, () => p?.TelescopeSettings?.Id),
            DeviceKind.Camera => (camera.Connect, camera.Disconnect, camera.Rescan, () => cameraInfo?.Connected == true, () => p?.CameraSettings?.Id),
            DeviceKind.FilterWheel => (filterWheel.Connect, filterWheel.Disconnect, filterWheel.Rescan, () => filterWheelInfo?.Connected == true, () => p?.FilterWheelSettings?.Id),
            DeviceKind.Focuser => (nina.Focuser.Connect, nina.Focuser.Disconnect, nina.Focuser.Rescan, () => focuserInfo?.Connected == true, () => p?.FocuserSettings?.Id),
            DeviceKind.Guider => (nina.Guider.Connect, nina.Guider.Disconnect, nina.Guider.Rescan, () => guiderInfo?.Connected == true, () => p?.GuiderSettings?.GuiderName),
            DeviceKind.Rotator => (nina.Rotator.Connect, nina.Rotator.Disconnect, nina.Rotator.Rescan, () => rotatorInfo?.Connected == true, () => p?.RotatorSettings?.Id),
            DeviceKind.Dome => (nina.Dome.Connect, nina.Dome.Disconnect, nina.Dome.Rescan, () => domeInfo?.Connected == true, () => p?.DomeSettings?.Id),
            DeviceKind.FlatDevice => (nina.FlatDevice.Connect, nina.FlatDevice.Disconnect, nina.FlatDevice.Rescan, () => flatInfo?.Connected == true, () => p?.FlatDeviceSettings?.Id),
            DeviceKind.Weather => (nina.Weather.Connect, nina.Weather.Disconnect, nina.Weather.Rescan, () => weatherInfo?.Connected == true, () => p?.WeatherDataSettings?.Id),
            DeviceKind.SafetyMonitor => (nina.SafetyMonitor.Connect, nina.SafetyMonitor.Disconnect, nina.SafetyMonitor.Rescan, () => safetyInfo?.Connected == true, () => p?.SafetyMonitorSettings?.Id),
            _ => (nina.Switch.Connect, nina.Switch.Disconnect, nina.Switch.Rescan, () => switchInfo?.Connected == true, () => p?.SwitchSettings?.Id),
        };
    }

    public async Task ConnectAsync(DeviceKind kind)
    {
        if (!await Device(kind).Connect()) throw new InvalidOperationException($"NINA could not connect the {kind}");
    }

    public Task DisconnectAsync(DeviceKind kind) => Device(kind).Disconnect();

    /// <summary>Like NINA's "Connect all": every device chosen in the profile, one after another.</summary>
    public async Task ConnectAllAsync(CancellationToken token)
    {
        var failed = new List<string>();
        foreach (var kind in Enum.GetValues<DeviceKind>())
        {
            token.ThrowIfCancellationRequested();
            var device = Device(kind);
            if (device.Connected() || Chosen(device.Chosen(), "") == null) continue;
            try
            {
                await device.Rescan();
                if (!await device.Connect()) failed.Add(kind.ToString());
            }
            catch (Exception ex)
            {
                log.Warn($"Connecting the {kind} failed: {ex.Message}");
                failed.Add(kind.ToString());
            }
        }
        if (failed.Count > 0) throw new InvalidOperationException($"NINA could not connect: {string.Join(", ", failed)}");
    }

    public async Task DisconnectAllAsync()
    {
        foreach (var kind in Enum.GetValues<DeviceKind>())
        {
            var device = Device(kind);
            if (device.Connected()) await device.Disconnect();
        }
    }

    // ------------------------------------------------------------------
    // Device commands
    // ------------------------------------------------------------------

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException($"NINA could not {what}");
    }

    public async Task MoveRotatorAsync(double angle, CancellationToken token) =>
        await nina.Rotator.MoveMechanical((float)angle, token);

    public async Task ParkDomeAsync(CancellationToken token) => Check(await nina.Dome.Park(token), "park the dome");

    public async Task SetDomeShutterAsync(bool open, CancellationToken token) =>
        Check(open ? await nina.Dome.OpenShutter(token) : await nina.Dome.CloseShutter(token), open ? "open the shutter" : "close the shutter");

    public async Task SlewDomeAsync(double azimuth, CancellationToken token) =>
        Check(await nina.Dome.SlewToAzimuth(azimuth, token), "slew the dome");

    public Task StopDomeAsync()
    {
        // NINA has no plain dome abort for plugins: stop following, which ends the dome's own slews.
        return nina.Dome.DisableFollowing(CancellationToken.None);
    }

    public async Task SetDomeFollowingAsync(bool follow, CancellationToken token) =>
        Check(follow ? await nina.Dome.EnableFollowing(token) : await nina.Dome.DisableFollowing(token), follow ? "make the dome follow" : "stop the dome following");

    public Task SetCoverAsync(bool open, CancellationToken token) =>
        open ? nina.FlatDevice.OpenCover(noProgress, token) : nina.FlatDevice.CloseCover(noProgress, token);

    public Task SetFlatLightAsync(bool on, CancellationToken token) => nina.FlatDevice.ToggleLight(on, noProgress, token);

    public Task SetFlatBrightnessAsync(int brightness, CancellationToken token) => nina.FlatDevice.SetBrightness(brightness, noProgress, token);

    public Task SetSwitchAsync(short id, double value, CancellationToken token) => nina.Switch.SetSwitchValue(id, value, noProgress, token);

    // ------------------------------------------------------------------
    // Mount extras
    // ------------------------------------------------------------------

    public Task MoveAxisAsync(bool primary, double degreesPerSecond)
    {
        telescope.MoveAxis(primary ? NINA.Core.Enum.TelescopeAxes.Primary : NINA.Core.Enum.TelescopeAxes.Secondary, degreesPerSecond);
        return Task.CompletedTask;
    }

    public async Task FindHomeAsync(CancellationToken token) => Check(await telescope.FindHome(noProgress, token), "find home");

    public double MeridianFlipMinutesAfter
    {
        get => profileService.ActiveProfile?.MeridianFlipSettings?.MinutesAfterMeridian ?? 0;
        set
        {
            if (profileService.ActiveProfile?.MeridianFlipSettings is { } settings) settings.MinutesAfterMeridian = value;
        }
    }
}
