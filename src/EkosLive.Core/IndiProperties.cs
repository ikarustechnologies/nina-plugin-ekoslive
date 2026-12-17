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
    public static class Interface
    {
        public const int Telescope = 1 << 0, Ccd = 1 << 1, Guider = 1 << 2, Focuser = 1 << 3, Filter = 1 << 4, Dome = 1 << 5,
            Weather = 1 << 7, DustCap = 1 << 9, LightBox = 1 << 10, Rotator = 1 << 12, Aux = 1 << 15;
    }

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

    public sealed record Light(string Name, string Label, int State);

    public static JsonObject LightProp(string device, string name, string label, string group, IEnumerable<Light> lights, int state = State.Ok)
    {
        var prop = Base(device, name, label, group, Perm.RO, state);
        prop.Remove("perm");
        prop["lights"] = new JsonArray(lights.Select(l => (JsonNode)new JsonObject
        {
            ["name"] = l.Name,
            ["label"] = l.Label,
            ["state"] = l.State,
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
        if (prop["lights"] is JsonArray lights)
            result["lights"] = new JsonArray(lights.Select(l => (JsonNode)new JsonObject { ["name"] = l!["name"]!.DeepClone(), ["state"] = l["state"]!.DeepClone() }).ToArray());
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

    private static List<JsonObject> Header(string device, string displayName, bool connected, string version, int driverInterface) => new()
    {
        Connection(device, connected),
        DriverInfo(device, Or(displayName, device), version, driverInterface),
    };

    public static List<JsonObject> Focuser(FocuserSnapshot f, string version)
    {
        var d = f.Name;
        var props = Header(d, f.DisplayName, f.Connected, version, Interface.Focuser);
        if (!f.Connected) return props;
        var moving = f.IsMoving ? State.Busy : State.Ok;
        props.Add(NumberProp(d, "ABS_FOCUS_POSITION", "Absolute Position", "Main Control", Perm.RW, new[]
        {
            new Number("FOCUS_ABSOLUTE_POSITION", "Steps", f.Position, 0, 1000000, 10, "%.f"),
        }, moving));
        props.Add(NumberProp(d, "REL_FOCUS_POSITION", "Relative Position", "Main Control", Perm.RW, new[]
        {
            new Number("FOCUS_RELATIVE_POSITION", "Steps", 0, 0, 100000, 10, "%.f"),
        }, moving));
        props.Add(SwitchProp(d, "FOCUS_MOTION", "Direction", "Main Control", Perm.RW, Rule.OneOfMany, new[]
        {
            new Switch("FOCUS_INWARD", "Focus In", true),
            new Switch("FOCUS_OUTWARD", "Focus Out", false),
        }));
        if (double.IsFinite(f.Temperature))
        {
            props.Add(NumberProp(d, "FOCUS_TEMPERATURE", "Temperature", "Main Control", Perm.RO, new[]
            {
                new Number("TEMPERATURE", "Celsius", f.Temperature, -50, 70, 0, "%6.2f"),
            }));
        }
        return props;
    }

    /// <summary>The guider shows in the device list and the guide train; guiding runs through the Guide page.</summary>
    public static List<JsonObject> Guider(GuiderSnapshot g, string version) =>
        Header(g.Name, g.DisplayName, g.Connected, version, Interface.Guider);

    public static List<JsonObject> Rotator(RotatorSnapshot r, string version)
    {
        var d = r.Name;
        var props = Header(d, r.DisplayName, r.Connected, version, Interface.Rotator);
        if (!r.Connected) return props;
        props.Add(NumberProp(d, "ABS_ROTATOR_ANGLE", "Goto", "Main Control", Perm.RW, new[]
        {
            new Number("ANGLE", "Angle", r.Angle, 0, 360, 1, "%.2f"),
        }, r.IsMoving ? State.Busy : State.Ok));
        if (r.CanReverse)
        {
            props.Add(SwitchProp(d, "ROTATOR_REVERSE", "Reverse", "Main Control", Perm.RO, Rule.OneOfMany, new[]
            {
                new Switch("INDI_ENABLED", "Enabled", r.Reverse),
                new Switch("INDI_DISABLED", "Disabled", !r.Reverse),
            }));
        }
        return props;
    }

    public static List<JsonObject> Dome(DomeSnapshot m, string version)
    {
        var d = m.Name;
        var props = Header(d, m.DisplayName, m.Connected, version, Interface.Dome);
        if (!m.Connected) return props;
        props.Add(SwitchProp(d, "DOME_PARK", "Parking", "Main Control", Perm.RW, Rule.OneOfMany, new[]
        {
            new Switch("PARK", "Park(ed)", m.AtPark),
            new Switch("UNPARK", "UnPark(ed)", !m.AtPark),
        }));
        if (m.CanSetShutter)
        {
            var moving = m.Shutter is "Opening" or "Closing";
            props.Add(SwitchProp(d, "DOME_SHUTTER", "Shutter", "Main Control", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("SHUTTER_OPEN", "Open", m.Shutter is "Open" or "Opening"),
                new Switch("SHUTTER_CLOSE", "Close", m.Shutter is "Closed" or "Closing"),
            }, moving ? State.Busy : m.Shutter == "Error" ? State.Alert : State.Ok));
        }
        props.Add(NumberProp(d, "ABS_DOME_POSITION", "Absolute Position", "Main Control", m.CanSetAzimuth ? Perm.RW : Perm.RO, new[]
        {
            new Number("DOME_ABSOLUTE_POSITION", "Degrees", m.Azimuth, 0, 360, 1, "%6.2f"),
        }, m.Slewing ? State.Busy : State.Ok));
        props.Add(SwitchProp(d, "DOME_ABORT_MOTION", "Abort Motion", "Main Control", Perm.RW, Rule.AtMostOne, new[]
        {
            new Switch("ABORT", "Abort", false),
        }, State.Idle));
        props.Add(SwitchProp(d, "DOME_AUTOSYNC", "Slaving", "Slaving", Perm.RW, Rule.OneOfMany, new[]
        {
            new Switch("DOME_AUTOSYNC_ENABLE", "Enable", m.Following),
            new Switch("DOME_AUTOSYNC_DISABLE", "Disable", !m.Following),
        }));
        return props;
    }

    /// <summary>One NINA flat device can be a dust cover, a light, or both.</summary>
    public static List<JsonObject> FlatDevice(FlatDeviceSnapshot f, string version)
    {
        var d = f.Name;
        var bits = (f.HasCover ? Interface.DustCap : 0) | (f.HasLight ? Interface.LightBox : 0);
        // A device with no interface bits is hidden by the website.
        var props = Header(d, f.DisplayName, f.Connected, version, bits == 0 ? Interface.DustCap | Interface.LightBox : bits);
        if (!f.Connected) return props;
        if (f.HasCover)
        {
            var parked = f.Cover == "Closed";
            props.Add(SwitchProp(d, "CAP_PARK", "Dust Cover", "Main Control", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("PARK", "Park", parked),
                new Switch("UNPARK", "Unpark", !parked),
            }, f.Cover == "NeitherOpenNorClosed" ? State.Busy : f.Cover == "Error" ? State.Alert : State.Ok));
        }
        if (f.HasLight)
        {
            props.Add(SwitchProp(d, "FLAT_LIGHT_CONTROL", "Flat Light", "Main Control", Perm.RW, Rule.OneOfMany, new[]
            {
                new Switch("FLAT_LIGHT_ON", "On", f.LightOn),
                new Switch("FLAT_LIGHT_OFF", "Off", !f.LightOn),
            }));
            props.Add(NumberProp(d, "FLAT_LIGHT_INTENSITY", "Brightness", "Main Control", Perm.RW, new[]
            {
                new Number("FLAT_LIGHT_INTENSITY_VALUE", "Value", f.Brightness, f.MinBrightness, f.MaxBrightness, 1, "%.f"),
            }));
        }
        return props;
    }

    public static List<JsonObject> Weather(WeatherSnapshot w, string version)
    {
        var props = Header(w.Name, w.DisplayName, w.Connected, version, Interface.Weather);
        if (!w.Connected) return props;
        props.Add(NumberProp(w.Name, "WEATHER_PARAMETERS", "Parameters", "Parameters", Perm.RO,
            w.Readings.Where(r => double.IsFinite(r.Value)).Select(r => new Number(r.Name, r.Label, r.Value, -1000, 100000, 0, "%.2f"))));
        return props;
    }

    /// <summary>The website has no safety monitor type: it shows as a weather device with a status light.</summary>
    public static List<JsonObject> SafetyMonitor(SafetySnapshot s, string version)
    {
        var props = Header(s.Name, s.DisplayName, s.Connected, version, Interface.Weather);
        if (!s.Connected) return props;
        var state = s.IsSafe ? State.Ok : State.Alert;
        props.Add(LightProp(s.Name, "WEATHER_STATUS", "Status", "Main Control", new[]
        {
            new Light("SAFETY", s.IsSafe ? "Safe" : "Unsafe", state),
        }, state));
        return props;
    }

    /// <summary>Switches: on/off switches as INDI switches, the rest as numbers.</summary>
    public static List<JsonObject> Switches(SwitchSnapshot s, string version)
    {
        var d = s.Name;
        var props = Header(d, s.DisplayName, s.Connected, version, Interface.Aux);
        if (!s.Connected) return props;
        foreach (var item in s.Switches)
        {
            var name = $"SWITCH_{item.Id}";
            var perm = item.Writable ? Perm.RW : Perm.RO;
            if (item.Writable && item.Min == 0 && item.Max == 1 && item.Step == 1)
            {
                props.Add(SwitchProp(d, name, item.Name, "Switches", perm, Rule.OneOfMany, new[]
                {
                    new Switch("ON", "On", item.Value >= 1),
                    new Switch("OFF", "Off", item.Value < 1),
                }));
            }
            else
            {
                props.Add(NumberProp(d, name, item.Name, "Switches", perm, new[]
                {
                    new Number("VALUE", "Value", item.Value, item.Min, item.Max, item.Step, "%.2f"),
                }));
            }
        }
        return props;
    }
}
