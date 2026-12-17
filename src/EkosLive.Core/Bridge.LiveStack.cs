using System.Text.Json.Nodes;

namespace EkosLive.Core;

// Live stacking through NINA's Livestack plugin. The website speaks KStars'
// native stacker protocol (livestacker_*); NINA's plugin is started and
// stopped through NINA's message broker and its stacked images come back
// the same way. NINA stacks the frames it saves, in its own folders.
public sealed partial class Bridge
{
    private readonly JsonObject liveStackSettings = new();
    private int liveStackFrame;

    private void SetLiveStackState(JsonObject state) => link.SendResponse(Commands.NewLivestackerState, state);

    private bool RequireLiveStack()
    {
        if (nina.LiveStackAvailable) return true;
        const string message = "Install NINA's Livestack plugin to stack live through EkosLive.";
        SetLiveStackState(new JsonObject { ["state"] = "error", ["message"] = message });
        Notify(message, Severity.Warn, Source.Capture);
        return false;
    }

    private void OnLiveStackChanged(bool running)
    {
        if (running) liveStackFrame = 0;
        SetLiveStackState(new JsonObject { ["state"] = running ? "started" : "stopped" });
    }

    private void OnLiveStackUpdated(StackImage stack)
    {
        liveStackFrame++;
        SetLiveStackState(new JsonObject
        {
            ["state"] = "stacking",
            ["frames_stacked"] = stack.Frames,
            ["total_frames"] = stack.Frames,
            ["mean_snr"] = 0,
            ["min_snr"] = 0,
            ["max_snr"] = 0,
        });
        try
        {
            var metadata = PreviewFrame.Metadata(stack.Preview, "+LS");
            metadata["frame"] = liveStackFrame;
            // The server keeps the last stacks for the gallery, so send them with no browser watching too.
            link.SendImage(PreviewFrame.Build(metadata, stack.Preview.Jpeg), always: true);
        }
        catch (Exception ex)
        {
            log.Warn($"Could not send the stacked image: {ex.Message}");
        }
    }

    private bool HandleLiveStack(string type, JsonNode payload)
    {
        switch (type)
        {
            case Commands.LivestackerInitialize:
                RequireLiveStack();
                return true;
            case Commands.LivestackerStart:
                if (RequireLiveStack()) nina.StartLiveStack();
                return true;
            case Commands.LivestackerStop:
                if (nina.LiveStackAvailable) nina.StopLiveStack();
                return true;
            case Commands.LivestackerClose:
                if (nina.LiveStackAvailable) nina.StopLiveStack();
                SetLiveStackState(new JsonObject { ["state"] = "closed" });
                return true;
            case Commands.LivestackerSetAllSettings:
                // NINA's Livestack plugin has its own settings; keep these so the page shows them back.
                if (payload is JsonObject settings)
                    foreach (var (key, value) in settings) liveStackSettings[key] = value?.DeepClone();
                return true;
            case Commands.LivestackerGetAllSettings:
                link.SendResponse(Commands.LivestackerGetAllSettings, (JsonObject)liveStackSettings.DeepClone());
                return true;
            case Commands.FileDirectoryOperation:
                // NINA's Livestack plugin picks its own folders.
                return true;
            default:
                return false;
        }
    }
}
