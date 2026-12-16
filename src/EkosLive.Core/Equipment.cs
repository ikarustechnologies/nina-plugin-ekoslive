namespace EkosLive.Core;

public enum DeviceKind
{
    Mount,
    Camera,
    FilterWheel,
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
}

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
}
