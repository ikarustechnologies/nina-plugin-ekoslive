using System.Text.Json.Nodes;

namespace EkosLive.Core;

// Everything beyond the mount, camera and filter wheel basics: the other
// device kinds, equipment setup, and routing to the module files.
public sealed partial class Bridge
{
    private void StartExtras()
    {
        nina.AutoFocusStarted += OnAutoFocusStarted;
        nina.AutoFocusPoint += OnAutoFocusPoint;
        nina.AutoFocusEnded += OnAutoFocusEnded;
        nina.GuideStep += OnGuideStep;
        nina.GuidingChanged += OnGuidingChanged;
        nina.ImageSaved += OnImageSaved;
        nina.LiveStackChanged += OnLiveStackChanged;
        nina.LiveStackUpdated += OnLiveStackUpdated;
    }

    private void StopExtras()
    {
        nina.AutoFocusStarted -= OnAutoFocusStarted;
        nina.AutoFocusPoint -= OnAutoFocusPoint;
        nina.AutoFocusEnded -= OnAutoFocusEnded;
        nina.GuideStep -= OnGuideStep;
        nina.GuidingChanged -= OnGuidingChanged;
        nina.ImageSaved -= OnImageSaved;
        nina.LiveStackChanged -= OnLiveStackChanged;
        nina.LiveStackUpdated -= OnLiveStackUpdated;
        focusSource?.Cancel();
        alignSource?.Cancel();
    }

    /// <summary>Called on every refresh, under the lock.</summary>
    private void UpdateExtras()
    {
        if (!link.ClientState) return;
        UpdateSequence();
        UpdateLog();
    }

    /// <summary>Module states for a browser that just started watching.</summary>
    private void SendExtraStates()
    {
        link.SendResponse(Commands.NewAlignState, new JsonObject { ["status"] = alignStatus });
        link.SendResponse(Commands.NewGuideState, new JsonObject { ["status"] = guideStatus });
        link.SendResponse(Commands.NewMountState, new JsonObject { ["target"] = sequenceTarget, ["meridianFlipText"] = meridianFlipText });
        UpdateLog(force: true);
    }

    private async Task<bool> HandleExtraAsync(string type, JsonNode payload)
    {
        if (await HandleMountAsync(type, payload).ConfigureAwait(false)) return true;
        if (HandleAlign(type, payload) || HandleFocus(type, payload) || HandleGuide(type, payload)
            || HandleSequence(type, payload) || HandleLiveStack(type, payload))
            return true;

        switch (type)
        {
            case Commands.ProfileStart:
                Background("Connect all", async () =>
                {
                    await nina.ConnectAllAsync(CancellationToken.None).ConfigureAwait(false);
                    SendConnection();
                    SendProfiles();
                });
                return true;
            case Commands.ProfileStop:
                Background("Disconnect all", () => nina.DisconnectAllAsync());
                return true;
            case Commands.OptionSet:
                SetOptions(payload);
                return true;
            case Commands.OptionGet:
                GetOptions(payload);
                return true;
            default:
                return false;
        }
    }

    private async Task<bool> SetExtraPropertyAsync(DeviceKind kind, string property, JsonNode payload, Func<string, bool> on, Func<string, double> value)
    {
        var none = CancellationToken.None;
        switch (kind, property)
        {
            case (DeviceKind.Mount, _):
                return await SetMountPropertyAsync(property, on).ConfigureAwait(false);

            case (DeviceKind.Focuser, "ABS_FOCUS_POSITION"):
            {
                var target = value("FOCUS_ABSOLUTE_POSITION");
                if (!double.IsFinite(target)) return true;
                Background("Move focuser", () => nina.MoveFocuserAsync((int)Math.Round(target), none), Source.Focus);
                return true;
            }
            case (DeviceKind.Focuser, "REL_FOCUS_POSITION"):
            {
                var steps = value("FOCUS_RELATIVE_POSITION");
                if (!double.IsFinite(steps)) return true;
                MoveFocuser(focusOutward ? (int)steps : -(int)steps);
                return true;
            }
            case (DeviceKind.Focuser, "FOCUS_MOTION"):
                focusOutward = on("FOCUS_OUTWARD");
                return true;

            case (DeviceKind.Rotator, "ABS_ROTATOR_ANGLE"):
            {
                var angle = value("ANGLE");
                if (!double.IsFinite(angle)) return true;
                Background("Rotate", () => nina.MoveRotatorAsync(angle, none));
                return true;
            }

            case (DeviceKind.Dome, "DOME_PARK"):
                if (on("PARK")) Background("Park dome", () => nina.ParkDomeAsync(none));
                else Notify("NINA can't unpark a dome: open the shutter or slew it instead.", Severity.Warn, Source.Indi);
                return true;
            case (DeviceKind.Dome, "DOME_SHUTTER"):
            {
                var open = on("SHUTTER_OPEN");
                Background(open ? "Open shutter" : "Close shutter", () => nina.SetDomeShutterAsync(open, none));
                return true;
            }
            case (DeviceKind.Dome, "ABS_DOME_POSITION"):
            {
                var azimuth = value("DOME_ABSOLUTE_POSITION");
                if (!double.IsFinite(azimuth)) return true;
                Background("Slew dome", () => nina.SlewDomeAsync(azimuth, none));
                return true;
            }
            case (DeviceKind.Dome, "DOME_ABORT_MOTION"):
                await nina.StopDomeAsync().ConfigureAwait(false);
                return true;
            case (DeviceKind.Dome, "DOME_AUTOSYNC"):
            {
                var follow = on("DOME_AUTOSYNC_ENABLE");
                Background(follow ? "Follow mount" : "Stop following", () => nina.SetDomeFollowingAsync(follow, none));
                return true;
            }

            case (DeviceKind.FlatDevice, "CAP_PARK"):
            {
                var close = on("PARK");
                Background(close ? "Close cover" : "Open cover", () => nina.SetCoverAsync(!close, none));
                return true;
            }
            case (DeviceKind.FlatDevice, "FLAT_LIGHT_CONTROL"):
            {
                var light = on("FLAT_LIGHT_ON");
                Background(light ? "Light on" : "Light off", () => nina.SetFlatLightAsync(light, none));
                return true;
            }
            case (DeviceKind.FlatDevice, "FLAT_LIGHT_INTENSITY"):
            {
                var brightness = value("FLAT_LIGHT_INTENSITY_VALUE");
                if (!double.IsFinite(brightness)) return true;
                Background("Brightness", () => nina.SetFlatBrightnessAsync((int)Math.Round(brightness), none));
                return true;
            }

            case (DeviceKind.Switch, _) when property.StartsWith("SWITCH_", StringComparison.Ordinal)
                                             && short.TryParse(property.AsSpan(7), out var id):
            {
                var number = value("VALUE");
                var target = double.IsFinite(number) ? number : on("ON") ? 1 : 0;
                Background("Switch", () => nina.SetSwitchAsync(id, target, none));
                return true;
            }

            default:
                return false;
        }
    }

    private bool focusOutward;
}
