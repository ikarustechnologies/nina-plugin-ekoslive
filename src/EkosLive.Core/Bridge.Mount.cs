using System.Globalization;
using System.Text.Json.Nodes;

namespace EkosLive.Core;

// Mount extras: the direction pad, slew rates, finding home and the
// meridian flip settings.
public sealed partial class Bridge
{
    /// <summary>One sidereal rate in degrees per second.</summary>
    private const double Sidereal = 360.0 / 86164.0905;

    /// <summary>Manual slew rates, as multiples of sidereal; the last one is the mount's fastest.</summary>
    private static readonly (string Label, double Multiple)[] SlewRates =
    {
        ("1x", 1), ("2x", 2), ("8x", 8), ("16x", 16), ("64x", 64), ("128x", 128), ("256x", 256), ("512x", 512), ("Max", double.PositiveInfinity),
    };

    private int slewRate = 4;
    // Directions held down on the pad: N, S, E, W.
    private readonly HashSet<char> moving = new();
    private volatile bool homing;
    private (double Ra, double Dec, bool J2000)? lastTarget;

    private string? MotionStatus()
    {
        lock (moving)
        {
            if (moving.Count == 0) return null;
            var ns = moving.Contains('N') ? "N" : moving.Contains('S') ? "S" : "";
            var we = moving.Contains('W') ? "W" : moving.Contains('E') ? "E" : "";
            return $"Moving {ns}{we}";
        }
    }

    /// <summary>Extra mount properties: slew rate, and home if the mount can find it.</summary>
    internal List<JsonObject> MountExtraProperties(MountSnapshot m)
    {
        var props = new List<JsonObject>
        {
            IndiProperties.SwitchProp(m.Name, "TELESCOPE_SLEW_RATE", "Slew Rate", "Motion Control", IndiProperties.Perm.RW, IndiProperties.Rule.OneOfMany,
                SlewRates.Select((r, i) => new IndiProperties.Switch($"SLEW_{i}", r.Label, i == slewRate))),
            IndiProperties.SwitchProp(m.Name, "TELESCOPE_MOTION_NS", "Motion N/S", "Motion Control", IndiProperties.Perm.RW, IndiProperties.Rule.AtMostOne, new[]
            {
                new IndiProperties.Switch("MOTION_NORTH", "North", IsMoving('N')),
                new IndiProperties.Switch("MOTION_SOUTH", "South", IsMoving('S')),
            }, IsMoving('N') || IsMoving('S') ? IndiProperties.State.Busy : IndiProperties.State.Idle),
            IndiProperties.SwitchProp(m.Name, "TELESCOPE_MOTION_WE", "Motion W/E", "Motion Control", IndiProperties.Perm.RW, IndiProperties.Rule.AtMostOne, new[]
            {
                new IndiProperties.Switch("MOTION_WEST", "West", IsMoving('W')),
                new IndiProperties.Switch("MOTION_EAST", "East", IsMoving('E')),
            }, IsMoving('W') || IsMoving('E') ? IndiProperties.State.Busy : IndiProperties.State.Idle),
        };
        if (m.CanFindHome)
        {
            props.Add(IndiProperties.SwitchProp(m.Name, "TELESCOPE_HOME", "Home", "Main Control", IndiProperties.Perm.RW, IndiProperties.Rule.AtMostOne, new[]
            {
                new IndiProperties.Switch("FIND", "Find", homing),
            }, homing ? IndiProperties.State.Busy : m.AtHome ? IndiProperties.State.Ok : IndiProperties.State.Idle));
        }
        return props;
    }

    private bool IsMoving(char direction)
    {
        lock (moving) return moving.Contains(direction);
    }

    /// <summary>The pad's speed in degrees per second, within what the mount allows.</summary>
    private double PadRate()
    {
        var max = nina.Mount?.MaxAxisRate ?? double.NaN;
        var rate = SlewRates[slewRate].Multiple * Sidereal;
        if (double.IsFinite(max) && max > 0) rate = Math.Min(rate, max);
        else if (!double.IsFinite(rate)) rate = 512 * Sidereal;
        return rate;
    }

    /// <summary>Start or stop moving in one direction, like holding a pad button.</summary>
    private async Task SetMotionAsync(char direction, bool start)
    {
        var primary = direction is 'E' or 'W';
        var opposite = direction switch { 'N' => 'S', 'S' => 'N', 'E' => 'W', _ => 'E' };
        lock (moving)
        {
            if (start)
            {
                moving.Remove(opposite);
                moving.Add(direction);
            }
            else
            {
                moving.Remove(direction);
            }
        }
        // As in NINA's own pad: east and north are positive.
        var rate = start ? PadRate() * (direction is 'E' or 'N' ? 1 : -1) : 0;
        try
        {
            await nina.MoveAxisAsync(primary, rate).ConfigureAwait(false);
        }
        catch
        {
            lock (moving) moving.Remove(direction);
            throw;
        }
        finally
        {
            Refresh();
        }
    }

    private void SetSlewRate(int index)
    {
        if (index < 0 || index >= SlewRates.Length) return;
        slewRate = index;
        Refresh();
    }

    private void FindHome()
    {
        homing = true;
        Refresh();
        Background("Find home", async () =>
        {
            try
            {
                await nina.FindHomeAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                homing = false;
            }
        }, Source.Mount);
    }

    private JsonObject MountSettingsPayload() => new()
    {
        // NINA flips during sequences, at its "minutes after meridian" setting.
        ["executeMeridianFlip"] = true,
        // One degree of hour angle is four minutes.
        ["meridianFlipOffsetDegrees"] = Math.Round(nina.MeridianFlipMinutesAfter / 4, 2),
    };

    private void ApplyMountSettings(JsonNode payload)
    {
        if (Payload.Number(payload, "meridianFlipOffsetDegrees") is { } degrees && degrees >= 0)
            nina.MeridianFlipMinutesAfter = degrees * 4;
        link.SendResponse(Commands.MountGetAllSettings, MountSettingsPayload());
    }

    /// <summary>"Meridian flip in 1h 20m", shown on the mount page.</summary>
    private static string MeridianFlipText(MountSnapshot m)
    {
        if (!m.Connected || !double.IsFinite(m.TimeToMeridianFlip)) return "";
        if (m.TimeToMeridianFlip <= 0) return "Meridian flip due";
        var span = TimeSpan.FromHours(m.TimeToMeridianFlip);
        return string.Create(CultureInfo.InvariantCulture, $"Meridian flip in {(int)span.TotalHours}h {span.Minutes:00}m");
    }

    private string meridianFlipText = "";

    private void UpdateMountExtras(MountSnapshot m)
    {
        var text = MeridianFlipText(m);
        if (text == meridianFlipText) return;
        meridianFlipText = text;
        link.SendResponse(Commands.NewMountState, new JsonObject { ["meridianFlipText"] = text });
    }

    private async Task<bool> HandleMountAsync(string type, JsonNode payload)
    {
        switch (type)
        {
            case Commands.MountSetMotion:
            {
                var direction = Payload.Text(payload, "direction");
                if (direction is not ("N" or "S" or "E" or "W")) return true;
                await SetMotionAsync(direction[0], Payload.Bool(payload, "action") == true).ConfigureAwait(false);
                return true;
            }
            case Commands.MountSetSlewRate:
                if (Payload.Number(payload, "rate") is { } rate) SetSlewRate((int)rate);
                return true;
            case Commands.MountGetAllSettings:
                link.SendResponse(Commands.MountGetAllSettings, MountSettingsPayload());
                return true;
            case Commands.MountSetAllSettings:
                ApplyMountSettings(payload);
                return true;
            default:
                return false;
        }
    }

    private async Task<bool> SetMountPropertyAsync(string property, Func<string, bool> on)
    {
        switch (property)
        {
            case "TELESCOPE_SLEW_RATE":
            {
                var index = Enumerable.Range(0, SlewRates.Length).FirstOrDefault(i => on($"SLEW_{i}"), -1);
                SetSlewRate(index);
                return true;
            }
            case "TELESCOPE_MOTION_NS":
                await SetMotionAsync('N', on("MOTION_NORTH")).ConfigureAwait(false);
                if (!on("MOTION_NORTH")) await SetMotionAsync('S', on("MOTION_SOUTH")).ConfigureAwait(false);
                return true;
            case "TELESCOPE_MOTION_WE":
                await SetMotionAsync('W', on("MOTION_WEST")).ConfigureAwait(false);
                if (!on("MOTION_WEST")) await SetMotionAsync('E', on("MOTION_EAST")).ConfigureAwait(false);
                return true;
            case "TELESCOPE_HOME":
                if (on("FIND") || on("GO")) FindHome();
                return true;
            default:
                return false;
        }
    }
}
