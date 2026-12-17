using System.Globalization;
using System.Text.Json.Nodes;

namespace EkosLive.Core;

// NINA's advanced sequence: start, stop and progress on the Capture page,
// plus NINA's log in the capture log box.
public sealed partial class Bridge
{
    private bool sequenceRunning;
    private string sequenceKey = "";
    private string sequenceTarget = "";
    private string logTop = "";
    // The newest line when the log was cleared: lines up to it stay hidden.
    private string? logCut;
    private DateTime nextLogCheck;
    private const int LogLines = 100;

    private static string Clock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return "--:--:--";
        var span = TimeSpan.FromSeconds(Math.Round(seconds));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}");
    }

    private static JsonArray SequenceRows(SequenceSnapshot s) =>
        new(s.Jobs.Select(j => (JsonNode)new JsonObject
        {
            ["Status"] = j.Status,
            ["Count"] = $"{j.Completed}/{j.Total}",
            ["Filter"] = j.Filter is "" ? "--" : j.Filter,
            ["Type"] = j.Type,
            ["Bin"] = $"{j.BinX}x{j.BinY}",
            ["Exp"] = j.Exposure,
            ["Offset"] = j.Offset,
        }).ToArray());

    private void SendSequences() => link.SendResponse(Commands.CaptureGetSequences, SequenceRows(nina.Sequence));

    private void StartSequence()
    {
        if (nina.Sequence.Running)
        {
            Notify("NINA's sequence is already running.", Severity.Warn, Source.Capture);
            return;
        }
        if (nina.Sequence.Jobs.Count == 0)
            throw new InvalidOperationException("Load a sequence in NINA's Advanced Sequencer first");
        Background("Sequence", () => nina.StartSequenceAsync(), Source.Capture);
    }

    private void StopCapture()
    {
        // capture_stop stops whichever is running: NINA's sequence or the bridge's own exposures.
        if (nina.Sequence.Running) nina.StopSequence();
        AbortCapture();
    }

    /// <summary>Push sequence progress while it runs, and once more when it ends.</summary>
    private void UpdateSequence()
    {
        var s = nina.Sequence;
        var key = string.Join("|", s.Jobs.Select(j => $"{j.Status}{j.Completed}/{j.Total}"));
        if (key != sequenceKey)
        {
            sequenceKey = key;
            link.SendResponse(Commands.CaptureGetSequences, SequenceRows(s));
        }

        if (s.Target != sequenceTarget)
        {
            sequenceTarget = s.Target;
            link.SendResponse(Commands.NewMountState, new JsonObject { ["target"] = s.Target });
        }

        if (!s.Running)
        {
            if (sequenceRunning)
            {
                sequenceRunning = false;
                SetCaptureState(new JsonObject { ["status"] = "Idle", ["ovp"] = 100 });
            }
            return;
        }
        sequenceRunning = true;

        var framesLeft = Math.Max(0, s.Total - s.Completed);
        var state = new JsonObject
        {
            ["status"] = s.ExposureRemaining > 0 ? "Capturing" : "In Progress",
            ["seqv"] = s.Completed,
            ["seqr"] = s.Total,
            ["seql"] = Clock(framesLeft * s.ExposureTime),
            ["expv"] = Math.Round(s.ExposureRemaining, 1),
            ["expr"] = s.ExposureTime,
            ["ovp"] = s.OverallPercent < 0 ? 0 : s.OverallPercent,
            ["ovt"] = "--:--:--",
        };
        SetCaptureState(state);
    }

    /// <summary>KStars sends its capture log newest first, as one text: so does the bridge, with NINA's log.</summary>
    private void UpdateLog(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && now < nextLogCheck) return;
        nextLogCheck = now.AddSeconds(2);
        IEnumerable<string> recent = nina.RecentLog(LogLines);
        if (logCut != null) recent = recent.TakeWhile(l => l != logCut);
        var lines = recent.ToList();
        var top = lines.Count > 0 ? lines[0] : "";
        if (!force && top == logTop) return;
        logTop = top;
        SetCaptureState(new JsonObject { ["log"] = string.Join("\n", lines) });
    }

    private bool HandleSequence(string type, JsonNode payload)
    {
        switch (type)
        {
            case Commands.CaptureStart:
                StartSequence();
                return true;
            case Commands.CaptureStop:
                StopCapture();
                return true;
            case Commands.CaptureGetSequences:
                SendSequences();
                return true;
            case Commands.InvokeMethod when Payload.Text(payload, "name") == "clearLog":
                var newest = nina.RecentLog(1);
                logCut = newest.Count > 0 ? newest[0] : null;
                logTop = "";
                SetCaptureState(new JsonObject { ["log"] = "" });
                return true;
            default:
                return false;
        }
    }
}
