namespace EkosLive.Core;

public enum DeviceKind
{
    Mount,
    Camera,
    FilterWheel,
    Focuser,
    Guider,
    Rotator,
    Dome,
    FlatDevice,
    Weather,
    SafetyMonitor,
    Switch,
}

/// <summary>NINA's mount, as the bridge needs it. Angles in degrees.</summary>
public sealed class MountSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public double RaJNow { get; init; }
    public double DecJNow { get; init; }
    public double RaJ2000 { get; init; }
    public double DecJ2000 { get; init; }
    public double Azimuth { get; init; }
    public double Altitude { get; init; }
    /// <summary>Local sidereal time in hours, or NaN.</summary>
    public double SiderealTime { get; init; } = double.NaN;
    public bool Slewing { get; init; }
    public bool TrackingEnabled { get; init; }
    /// <summary>NINA's tracking mode name: Sidereal, Lunar, Solar, King, Custom or Stopped.</summary>
    public string TrackingMode { get; init; } = "";
    public bool AtPark { get; init; }
    /// <summary>Pier side as KStars sends it: -1 unknown, 0 west, 1 east.</summary>
    public int PierSide { get; init; } = -1;
    public double SiteLatitude { get; init; }
    public double SiteLongitude { get; init; }
    public double SiteElevation { get; init; }
    public bool CanFindHome { get; init; }
    public bool AtHome { get; init; }
    /// <summary>Fastest manual axis rate in degrees per second, or NaN if unknown.</summary>
    public double MaxAxisRate { get; init; } = double.NaN;
    /// <summary>Hours until NINA's meridian flip is due, or NaN.</summary>
    public double TimeToMeridianFlip { get; init; } = double.NaN;
}

/// <summary>NINA's focuser.</summary>
public sealed class FocuserSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public int Position { get; init; }
    public bool IsMoving { get; init; }
    public double Temperature { get; init; } = double.NaN;
}

/// <summary>NINA's guider (PHD2 or another guiding program).</summary>
public sealed class GuiderSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public bool CanClearCalibration { get; init; }
    /// <summary>RMS error in arcseconds.</summary>
    public double RmsRa { get; init; }
    public double RmsDec { get; init; }
}

public sealed class RotatorSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    /// <summary>Mechanical angle in degrees.</summary>
    public double Angle { get; init; }
    public bool IsMoving { get; init; }
    public bool CanReverse { get; init; }
    public bool Reverse { get; init; }
}

public sealed class DomeSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public double Azimuth { get; init; }
    public bool Slewing { get; init; }
    public bool AtPark { get; init; }
    public bool CanPark { get; init; }
    public bool CanSetShutter { get; init; }
    public bool CanSetAzimuth { get; init; }
    /// <summary>Open, Closed, Opening, Closing, Error or None.</summary>
    public string Shutter { get; init; } = "None";
    public bool Following { get; init; }
}

/// <summary>A flat panel, a dust cover, or both in one device.</summary>
public sealed class FlatDeviceSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public bool HasCover { get; init; }
    /// <summary>Open, Closed, NeitherOpenNorClosed, Unknown, Error or NotPresent.</summary>
    public string Cover { get; init; } = "Unknown";
    public bool HasLight { get; init; }
    public bool LightOn { get; init; }
    public int Brightness { get; init; }
    public int MinBrightness { get; init; }
    public int MaxBrightness { get; init; } = 100;
}

/// <summary>Weather readings. NaN where the station has no sensor.</summary>
public sealed class WeatherSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public IReadOnlyList<(string Name, string Label, double Value)> Readings { get; init; } = Array.Empty<(string, string, double)>();
}

public sealed class SafetySnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public bool IsSafe { get; init; }
}

public sealed record SwitchItem(short Id, string Name, double Value, bool Writable, double Min, double Max, double Step);

public sealed class SwitchSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public IReadOnlyList<SwitchItem> Switches { get; init; } = Array.Empty<SwitchItem>();
}

/// <summary>A stacked image from NINA's Livestack plugin.</summary>
public sealed class StackImage
{
    public required PreviewImage Preview { get; init; }
    public int Frames { get; init; }
    public string Target { get; init; } = "";
    public string Filter { get; init; } = "";
}

/// <summary>Plate solving defaults from NINA's profile.</summary>
public sealed record AlignDefaults(double Exposure, int Binning, int? Gain, double ThresholdArcsec);

/// <summary>Solve only, solve and sync, or solve, sync and slew until centered on the target.</summary>
public enum AlignAction { Solve, Sync, Center }

public sealed record AlignRequest(
    AlignAction Action,
    double Exposure,
    int Binning,
    int? Gain,
    int? FilterIndex,
    double ThresholdArcsec,
    /// <summary>Center on this target in degrees; null means the mount's current position.</summary>
    double? TargetRa,
    double? TargetDec,
    bool TargetJ2000);

/// <summary>One plate solve result. Angles in degrees, offsets in arcseconds.</summary>
public sealed record AlignSolution(
    double RaJ2000,
    double DecJ2000,
    double PixelScale,
    double PositionAngle,
    string FieldOfView,
    double OffsetRa,
    double OffsetDec,
    double TargetDistance);

/// <summary>Where NINA's advanced sequence is.</summary>
public sealed class SequenceSnapshot
{
    public bool Running { get; init; }
    public string Target { get; init; } = "";
    /// <summary>Frames done and planned in the current exposure item.</summary>
    public int Completed { get; init; }
    public int Total { get; init; }
    public double ExposureTime { get; init; }
    /// <summary>Seconds left of the current exposure, or 0.</summary>
    public double ExposureRemaining { get; init; }
    /// <summary>0..100 across the whole sequence, or -1 if unknown.</summary>
    public int OverallPercent { get; init; } = -1;
    public string Filter { get; init; } = "";
    public string ImageType { get; init; } = "";
    /// <summary>The exposure items of the loaded sequence, in order.</summary>
    public IReadOnlyList<SequenceJob> Jobs { get; init; } = Array.Empty<SequenceJob>();
}

/// <summary>One exposure item of NINA's sequence: Idle, In Progress, Complete or Aborted.</summary>
public sealed record SequenceJob(string Status, int Completed, int Total, string Filter, string Type, int BinX, int BinY, double Exposure, int Offset);

/// <summary>An image NINA saved to disk, for EkosLive cloud storage.</summary>
public sealed class SavedImage
{
    public required string Path { get; init; }
    /// <summary>The stretched preview, sent on /media/ekos with the same uuid first.</summary>
    public required PreviewImage Preview { get; init; }
    /// <summary>FITS-style header values: date-obs, object, frame, filter, exptime and so on.</summary>
    public Dictionary<string, string> Header { get; init; } = new();
}

/// <summary>What kind of image a preview is: the website shows each in its own page.</summary>
public enum ImageKind { Preview, Align, Focus, LiveStack }

/// <summary>NINA's camera, as the bridge needs it.</summary>
public sealed class CameraSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public bool IsExposing { get; init; }
    public int BinX { get; init; } = 1;
    public int BinY { get; init; } = 1;
    public int MaxBin { get; init; } = 1;
    public int XSize { get; init; }
    public int YSize { get; init; }
    public double PixelSize { get; init; }
    public int BitDepth { get; init; } = 16;
    public double ExposureMin { get; init; }
    public double ExposureMax { get; init; } = 3600;
    public bool IsColor { get; init; }
    public bool CanSetTemperature { get; init; }
    public double Temperature { get; init; } = double.NaN;
    public double TemperatureSetPoint { get; init; } = double.NaN;
    public bool CoolerOn { get; init; }
    public double CoolerPower { get; init; } = double.NaN;
    public bool AtTargetTemp { get; init; }
    public bool CanGetGain { get; init; }
    public bool CanSetGain { get; init; }
    public int Gain { get; init; }
    public int GainMin { get; init; }
    public int GainMax { get; init; }
    public bool CanSetOffset { get; init; }
    public int Offset { get; init; }
    public int OffsetMin { get; init; }
    public int OffsetMax { get; init; }
}

/// <summary>NINA's filter wheel, as the bridge needs it.</summary>
public sealed class FilterWheelSnapshot
{
    public required string Name { get; init; }
    public string DisplayName { get; init; } = "";
    public bool Connected { get; init; }
    public bool IsMoving { get; init; }
    public IReadOnlyList<string> Filters { get; init; } = Array.Empty<string>();
    /// <summary>Index into <see cref="Filters"/>, or -1.</summary>
    public int SelectedIndex { get; init; } = -1;
}

/// <summary>One exposure the website asked for.</summary>
public sealed record CaptureRequest(
    double Exposure,
    int? Gain,
    int? Offset,
    int BinX,
    int BinY,
    string ImageType,
    int? FilterIndex);

/// <summary>A stretched preview of an image NINA has, ready to send.</summary>
public sealed class PreviewImage
{
    public required byte[] Jpeg { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Channels { get; init; } = 1;
    public double Mean { get; init; }
    public double Median { get; init; }
    public double StdDev { get; init; }
    public double Min { get; init; }
    public double Max { get; init; }
    public double Exposure { get; init; }
    public int BinX { get; init; } = 1;
    public int BinY { get; init; } = 1;
    public int Gain { get; init; }
    public double PixelSize { get; init; }
    public int BitDepth { get; init; } = 16;
    public ImageKind Kind { get; init; } = ImageKind.Preview;
    /// <summary>Half flux radius of the stars, or NaN.</summary>
    public double Hfr { get; init; } = double.NaN;
}

/// <summary>
/// What the bridge needs from NINA. The plugin implements it with NINA's
/// equipment mediators; the tests implement it with a fake.
/// </summary>
public interface INinaEquipment
{
    /// <summary>For example "NINA 3.2.0.9001".</summary>
    string Version { get; }

    /// <summary>Null when NINA has no device of that kind to show.</summary>
    MountSnapshot? Mount { get; }
    CameraSnapshot? Camera { get; }
    FilterWheelSnapshot? FilterWheel { get; }

    /// <summary>Raised when any device's state changes.</summary>
    event Action? Changed;

    /// <summary>Raised for every image NINA shows, the bridge's own previews included.</summary>
    event Action<PreviewImage>? ImageReady;

    Task ConnectAsync(DeviceKind kind);
    Task DisconnectAsync(DeviceKind kind);

    Task SlewAsync(double raDegrees, double decDegrees, bool j2000, CancellationToken token);
    Task SyncAsync(double raDegrees, double decDegrees, bool j2000);
    Task StopSlewAsync();
    Task ParkAsync(CancellationToken token);
    Task UnparkAsync(CancellationToken token);
    /// <summary>Sidereal, Lunar, Solar, King or Stopped.</summary>
    Task SetTrackingAsync(string mode);

    Task CoolAsync(double temperature);
    Task WarmAsync();
    Task SetBinningAsync(int x, int y);
    Task ChangeFilterAsync(int index, CancellationToken token);

    /// <summary>Takes one exposure and returns once NINA has shown it and <see cref="ImageReady"/> ran.</summary>
    Task CaptureAsync(CaptureRequest request, CancellationToken token);
    void AbortExposure();

    // Mount extras.
    /// <summary>Move an axis by hand: primary is RA, secondary is Dec. Zero stops it.</summary>
    Task MoveAxisAsync(bool primary, double degreesPerSecond);
    Task FindHomeAsync(CancellationToken token);
    /// <summary>NINA's meridian flip setting: minutes after the meridian.</summary>
    double MeridianFlipMinutesAfter { get; set; }

    // Align.
    AlignDefaults GetAlignDefaults();
    /// <summary>Capture and plate solve. Reports each solution; returns false if solving failed.</summary>
    Task<bool> AlignAsync(AlignRequest request, Action<AlignSolution> report, CancellationToken token);

    // Focus.
    FocuserSnapshot? Focuser { get; }
    Task MoveFocuserAsync(int position, CancellationToken token);
    Task MoveFocuserRelativeAsync(int steps, CancellationToken token);
    /// <summary>Runs NINA's autofocus. Returns the best position, or null if it failed.</summary>
    Task<int?> AutoFocusAsync(CancellationToken token);
    /// <summary>One exposure with star detection. Returns the HFR, or NaN.</summary>
    Task<double> FocusFrameAsync(double exposure, int? filterIndex, CancellationToken token);
    /// <summary>Raised when any autofocus run starts, the bridge's own included.</summary>
    event Action? AutoFocusStarted;
    /// <summary>A measured point of an autofocus run: position and HFR.</summary>
    event Action<int, double>? AutoFocusPoint;
    /// <summary>Raised when an autofocus run ends: true if it succeeded.</summary>
    event Action<bool>? AutoFocusEnded;

    // Guide.
    GuiderSnapshot? Guider { get; }
    Task StartGuidingAsync(CancellationToken token);
    Task StopGuidingAsync(CancellationToken token);
    Task ClearCalibrationAsync(CancellationToken token);
    /// <summary>One guide step: RA and Dec drift in arcseconds.</summary>
    event Action<double, double>? GuideStep;
    /// <summary>Raised when guiding starts (true) or stops (false).</summary>
    event Action<bool>? GuidingChanged;

    // NINA's advanced sequence.
    SequenceSnapshot Sequence { get; }
    Task StartSequenceAsync();
    void StopSequence();

    // Cloud storage.
    /// <summary>Raised for every light, dark, flat or bias frame NINA saves.</summary>
    event Action<SavedImage>? ImageSaved;

    /// <summary>The newest lines of NINA's log, newest first.</summary>
    IReadOnlyList<string> RecentLog(int lines);

    // More devices.
    RotatorSnapshot? Rotator { get; }
    DomeSnapshot? Dome { get; }
    FlatDeviceSnapshot? FlatDevice { get; }
    WeatherSnapshot? Weather { get; }
    SafetySnapshot? SafetyMonitor { get; }
    SwitchSnapshot? Switches { get; }

    Task MoveRotatorAsync(double angle, CancellationToken token);
    Task ParkDomeAsync(CancellationToken token);
    Task SetDomeShutterAsync(bool open, CancellationToken token);
    Task SlewDomeAsync(double azimuth, CancellationToken token);
    Task StopDomeAsync();
    Task SetDomeFollowingAsync(bool follow, CancellationToken token);
    Task SetCoverAsync(bool open, CancellationToken token);
    Task SetFlatLightAsync(bool on, CancellationToken token);
    Task SetFlatBrightnessAsync(int brightness, CancellationToken token);
    Task SetSwitchAsync(short id, double value, CancellationToken token);

    /// <summary>Connect every device chosen in NINA's profile, like NINA's "Connect all".</summary>
    Task ConnectAllAsync(CancellationToken token);
    Task DisconnectAllAsync();

    // Live stacking through NINA's Livestack plugin.
    bool LiveStackAvailable { get; }
    void StartLiveStack();
    void StopLiveStack();
    /// <summary>Raised when live stacking starts (true) or stops (false).</summary>
    event Action<bool>? LiveStackChanged;
    event Action<StackImage>? LiveStackUpdated;
}
