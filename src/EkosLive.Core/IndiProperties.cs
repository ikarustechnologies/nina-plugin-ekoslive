using System.Text.Json.Nodes;

namespace EkosLive.Core;

/// <summary>
/// The website builds its mount, camera and filter wheel screens from INDI
/// property JSON, as KStars sends it (kstars/indi/indistd.cpp, *ToJson).
/// These helpers describe NINA's equipment in that form.
/// </summary>
public static class IndiProperties
{
    public static class Perm { public const int RO = 0, WO = 1, RW = 2; }
    public static class State { public const int Idle = 0, Ok = 1, Busy = 2, Alert = 3; }
    public static class Rule { public const int OneOfMany = 0, AtMostOne = 1, NOfMany = 2; }

    /// <summary>INDI driver interface bits (StellarMateShared indi/devices/deviceInterfaceFlags.js).</summary>
    public static class Interface { public const int Telescope = 1 << 0, Ccd = 1 << 1, Filter = 1 << 4; }

    public sealed record Number(string Name, string Label, double Value, double Min = 0, double Max = 0, double Step = 0, string Format = "%g");
    public sealed record Switch(string Name, string Label, bool On);
    public sealed record Text(string Name, string Label, string Value);

    private static JsonObject Base(string device, string name, string label, string group, int perm, int state) => new()
    {
        ["device"] = device,
        ["name"] = name,
        ["label"] = label,
        ["group"] = group,
        ["perm"] = perm,
        ["state"] = state,
    };

    private static double Finite(double value, double fallback = 0) => double.IsFinite(value) ? value : fallback;

    public static JsonObject NumberProp(string device, string name, string label, string group, int perm, IEnumerable<Number> numbers, int state = State.Ok)
    {
        var prop = Base(device, name, label, group, perm, state);
        prop["numbers"] = new JsonArray(numbers.Select(n => (JsonNode)new JsonObject
        {
            ["name"] = n.Name,
            ["label"] = n.Label,
            ["value"] = Finite(n.Value),
            ["min"] = n.Min,
            ["max"] = n.Max,
            ["step"] = n.Step,
            ["format"] = n.Format,
        }).ToArray());
        return prop;
    }

    public static JsonObject SwitchProp(string device, string name, string label, string group, int perm, int rule, IEnumerable<Switch> switches, int state = State.Ok)
    {
        var prop = Base(device, name, label, group, perm, state);
        prop["rule"] = rule;
        prop["switches"] = new JsonArray(switches.Select(s => (JsonNode)new JsonObject
        {
            ["name"] = s.Name,
            ["label"] = s.Label,
            ["state"] = s.On ? 1 : 0,
        }).ToArray());
        return prop;
    }

    public static JsonObject TextProp(string device, string name, string label, string group, int perm, IEnumerable<Text> texts, int state = State.Ok)
    {
        var prop = Base(device, name, label, group, perm, state);
        prop["texts"] = new JsonArray(texts.Select(t => (JsonNode)new JsonObject
        {
            ["name"] = t.Name,
            ["label"] = t.Label,
            ["text"] = t.Value,
        }).ToArray());
        return prop;
    }

    /// <summary>The compact form KStars sends for pushed updates: no labels, limits or groups.</summary>
    public static JsonObject Compact(JsonObject prop)
    {
        var result = new JsonObject
        {
            ["device"] = prop["device"]!.DeepClone(),
            ["name"] = prop["name"]!.DeepClone(),
            ["state"] = prop["state"]!.DeepClone(),
        };
        if (prop["numbers"] is JsonArray numbers)
            result["numbers"] = new JsonArray(numbers.Select(n => (JsonNode)new JsonObject { ["name"] = n!["name"]!.DeepClone(), ["value"] = n["value"]!.DeepClone() }).ToArray());
        if (prop["switches"] is JsonArray switches)
            result["switches"] = new JsonArray(switches.Select(s => (JsonNode)new JsonObject { ["name"] = s!["name"]!.DeepClone(), ["state"] = s["state"]!.DeepClone() }).ToArray());
        if (prop["texts"] is JsonArray texts)
            result["texts"] = new JsonArray(texts.Select(t => (JsonNode)new JsonObject { ["name"] = t!["name"]!.DeepClone(), ["text"] = t["text"]!.DeepClone() }).ToArray());
        return result;
    }

    public static JsonObject Connection(string device, bool connected) =>
        SwitchProp(device, "CONNECTION", "Connection", "Main Control", Perm.RW, Rule.OneOfMany, new[]
        {
            new Switch("CONNECT", "Connect", connected),
            new Switch("DISCONNECT", "Disconnect", !connected),
        });

    public static JsonObject DriverInfo(string device, string driverName, string version, int driverInterface) =>
        TextProp(device, "DRIVER_INFO", "Driver Info", "General Info", Perm.RO, new[]
        {
            new Text("DRIVER_NAME", "Name", driverName),
            new Text("DRIVER_EXEC", "Exec", "nina"),
            new Text("DRIVER_VERSION", "Version", version),
            // The website reads the interface bits from this fourth text.
            new Text("DRIVER_INTERFACE", "Interface", driverInterface.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        });

    public static List<JsonObject> Mount(MountSnapshot m, string version)
    {
        var d = m.Name;
        return new List<JsonObject>
        {
            Connection(d, m.Connected),
            DriverInfo(d, Or(m.DisplayName, d), version, Interface.Telescope),
            NumberProp(d, "EQUATORIAL_EOD_COORD", "Eq. Coordinates", "Main Control", Perm.RW, new[]
            {
                new Number("RA", "RA (hh:mm:ss)", m.RaJNow / 15, 0, 24, 0, "%010.6m"),
                new Number("DEC", "DEC (dd:mm:ss)", m.DecJNow, -90, 90, 0, "%010.6m"),
            }, m.Slewing ? State.Busy : State.Ok),
            NumberProp(d, "HORIZONTAL_COORD", "Horizontal Coord", "Main Control", Perm.RO, new[]
            {
                new Number("AZ", "AZ D:M:S", m.Azimuth, 0, 360, 0, "%010.6m"),
                new Number("ALT", "ALT D:M:S", m.Altitude, -90, 90, 0, "%010.6m"),
            }),
            SwitchProp(d, "TELESCOPE_ABORT_MOTION", "Abort Motion", "Main Control", Perm.RW, Rule.AtMostOne, new[]
            {
                new Switch("ABORT", "Abort", false),
            }, State.Idle),
            SwitchProp(d, "TELESCOPE_PARK", "Parking", "Main Control", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("PARK", "Park(ed)", m.AtPark),
                new Switch("UNPARK", "UnPark(ed)", !m.AtPark),
            }),
            SwitchProp(d, "TELESCOPE_TRACK_STATE", "Tracking", "Main Control", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("TRACK_ON", "On", m.TrackingEnabled),
                new Switch("TRACK_OFF", "Off", !m.TrackingEnabled),
            }, m.TrackingEnabled ? State.Busy : State.Idle),
            SwitchProp(d, "TELESCOPE_TRACK_MODE", "Track Mode", "Main Control", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("TRACK_SIDEREAL", "Sidereal", m.TrackingMode == "Sidereal"),
                new Switch("TRACK_SOLAR", "Solar", m.TrackingMode == "Solar"),
                new Switch("TRACK_LUNAR", "Lunar", m.TrackingMode == "Lunar"),
                new Switch("TRACK_KING", "King", m.TrackingMode == "King"),
            }),
            SwitchProp(d, "TELESCOPE_PIER_SIDE", "Pier Side", "Main Control", Perm.RO, Rule.AtMostOne, new[]
            {
                new Switch("PIER_WEST", "West (pointing east)", m.PierSide == 0),
                new Switch("PIER_EAST", "East (pointing west)", m.PierSide == 1),
            }),
            NumberProp(d, "GEOGRAPHIC_COORD", "Location", "Site Management", Perm.RW, new[]
            {
                new Number("LAT", "Lat (dd:mm:ss)", m.SiteLatitude, -90, 90, 0, "%010.6m"),
                new Number("LONG", "Lon (dd:mm:ss)", m.SiteLongitude, -180, 360, 0, "%010.6m"),
                new Number("ELEV", "Elevation (m)", m.SiteElevation, -200, 10000, 0, "%g"),
            }),
            NumberProp(d, "TIME_LST", "Local Sidereal Time", "Site Management", Perm.RO, new[]
            {
                new Number("LST", "LST (hh:mm:ss)", m.SiderealTime, 0, 24, 0, "%010.6m"),
            }),
        };
    }

    /// <summary>Camera properties. Gain, offset and frame type come from the bridge's capture settings.</summary>
    public static List<JsonObject> Camera(CameraSnapshot c, CaptureSettings settings, double exposureRemaining, string version)
    {
        var d = c.Name;
        var props = new List<JsonObject>
        {
            Connection(d, c.Connected),
            DriverInfo(d, Or(c.DisplayName, d), version, Interface.Ccd),
            NumberProp(d, "CCD_EXPOSURE", "Expose", "Main Control", Perm.RW, new[]
            {
                new Number("CCD_EXPOSURE_VALUE", "Duration (s)", exposureRemaining, Finite(c.ExposureMin), Finite(c.ExposureMax, 3600), 1, "%5.2f"),
            }, c.IsExposing ? State.Busy : State.Idle),
            SwitchProp(d, "CCD_ABORT_EXPOSURE", "Abort", "Main Control", Perm.RW, Rule.AtMostOne, new[]
            {
                new Switch("ABORT", "Abort", false),
            }, State.Idle),
            NumberProp(d, "CCD_BINNING", "Binning", "Image Settings", Perm.RW, new[]
            {
                new Number("HOR_BIN", "X", Math.Max(1, c.BinX), 1, Math.Max(1, c.MaxBin), 1, "%2.0f"),
                new Number("VER_BIN", "Y", Math.Max(1, c.BinY), 1, Math.Max(1, c.MaxBin), 1, "%2.0f"),
            }),
            NumberProp(d, "CCD_INFO", "CCD Information", "Image Info", Perm.RO, new[]
            {
                new Number("CCD_MAX_X", "Max. Width", c.XSize, Format: "%4.0f"),
                new Number("CCD_MAX_Y", "Max. Height", c.YSize, Format: "%4.0f"),
                new Number("CCD_PIXEL_SIZE", "Pixel size (um)", c.PixelSize, Format: "%5.2f"),
                new Number("CCD_PIXEL_SIZE_X", "Pixel size X", c.PixelSize, Format: "%5.2f"),
                new Number("CCD_PIXEL_SIZE_Y", "Pixel size Y", c.PixelSize, Format: "%5.2f"),
                new Number("CCD_BITSPERPIXEL", "Bits per pixel", c.BitDepth > 0 ? c.BitDepth : 16, Format: "%3.0f"),
            }),
            NumberProp(d, "CCD_FRAME", "Frame", "Image Settings", Perm.RW, new[]
            {
                new Number("X", "Left", 0, 0, c.XSize, 0, "%4.0f"),
                new Number("Y", "Top", 0, 0, c.YSize, 0, "%4.0f"),
                new Number("WIDTH", "Width", c.XSize, 1, c.XSize, 0, "%4.0f"),
                new Number("HEIGHT", "Height", c.YSize, 1, c.YSize, 0, "%4.0f"),
            }),
            SwitchProp(d, "CCD_FRAME_TYPE", "Frame Type", "Image Settings", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("FRAME_LIGHT", "Light", settings.FrameType == "Light"),
                new Switch("FRAME_BIAS", "Bias", settings.FrameType == "Bias"),
                new Switch("FRAME_DARK", "Dark", settings.FrameType == "Dark"),
                new Switch("FRAME_FLAT", "Flat", settings.FrameType == "Flat"),
            }),
            SwitchProp(d, "UPLOAD_MODE", "Upload", "Options", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("UPLOAD_CLIENT", "Client", true),
                new Switch("UPLOAD_LOCAL", "Local", false),
                new Switch("UPLOAD_BOTH", "Both", false),
            }),
            SwitchProp(d, "CCD_CAPTURE_FORMAT", "Format", "Image Settings", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("INDI_MONO", c.IsColor ? "Raw" : "Mono", true),
            }),
        };

        if (c.CanSetTemperature || double.IsFinite(c.Temperature))
        {
            props.Add(NumberProp(d, "CCD_TEMPERATURE", "Temperature", "Main Control", c.CanSetTemperature ? Perm.RW : Perm.RO, new[]
            {
                new Number("CCD_TEMPERATURE_VALUE", "Temperature (C)", c.Temperature, -50, 50, 0.5, "%5.2f"),
            }, c.CoolerOn && !c.AtTargetTemp ? State.Busy : State.Ok));
        }
        if (c.CanSetTemperature)
        {
            props.Add(SwitchProp(d, "CCD_COOLER", "Cooler", "Main Control", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("COOLER_ON", "On", c.CoolerOn),
                new Switch("COOLER_OFF", "Off", !c.CoolerOn),
            }));
            props.Add(NumberProp(d, "CCD_COOLER_POWER", "Cooling Power", "Main Control", Perm.RO, new[]
            {
                new Number("CCD_COOLER_VALUE", "Cooling Power (%)", c.CoolerPower, 0, 100, 0, "%.1f"),
            }));
        }
        if (c.CanSetGain || c.CanGetGain)
        {
            props.Add(NumberProp(d, "CCD_GAIN", "Gain", "Main Control", c.CanSetGain ? Perm.RW : Perm.RO, new[]
            {
                new Number("GAIN", "value", settings.Gain ?? c.Gain, c.GainMin, c.GainMax > 0 ? c.GainMax : 1000, 1, "%.f"),
            }));
        }
        if (c.CanSetOffset)
        {
            props.Add(NumberProp(d, "CCD_OFFSET", "Offset", "Main Control", Perm.RW, new[]
            {
                new Number("OFFSET", "value", settings.Offset ?? c.Offset, c.OffsetMin, c.OffsetMax > 0 ? c.OffsetMax : 1000, 1, "%.f"),
            }));
        }
        return props;
    }

    /// <summary>Filter wheel properties. INDI slots start at 1.</summary>
    public static List<JsonObject> FilterWheel(FilterWheelSnapshot f, string version)
    {
        var d = f.Name;
        return new List<JsonObject>
        {
            Connection(d, f.Connected),
            DriverInfo(d, Or(f.DisplayName, d), version, Interface.Filter),
            NumberProp(d, "FILTER_SLOT", "Filter Slot", "Filter Wheel", Perm.RW, new[]
            {
                new Number("FILTER_SLOT_VALUE", "Filter", f.SelectedIndex + 1, 1, Math.Max(1, f.Filters.Count), 1, "%3.0f"),
            }, f.IsMoving ? State.Busy : State.Ok),
            TextProp(d, "FILTER_NAME", "Filter", "Filter Wheel", Perm.RW,
                f.Filters.Select((name, i) => new Text($"FILTER_SLOT_NAME_{i + 1}", $"Filter#{i + 1}", name))),
        };
    }

    private static string Or(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;
}
