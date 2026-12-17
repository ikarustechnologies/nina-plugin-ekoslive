using System.Text.Json.Nodes;

namespace EkosLive.Core;

// Focus: NINA's autofocus, single frames with an HFR, and moving the
// focuser in and out. Status strings follow KStars (ekos.h).
public sealed partial class Bridge
{
    private double focusExposure = 2;
    private string? focusFilter;
    private int focusTicks = 100;
    private int? focusTarget;
    private CancellationTokenSource? focusSource;

    private void SetFocusState(JsonObject state) => link.SendResponse(Commands.NewFocusState, state);

    private JsonObject FocusSettingsPayload() => new()
    {
        ["focusExposure"] = focusExposure,
        ["focusFilter"] = focusFilter ?? "--",
        ["focusTicks"] = focusTicks,
        ["absTicksSpin"] = focusTarget ?? nina.Focuser?.Position ?? 0,
    };

    private void ApplyFocusSettings(JsonNode payload)
    {
        if (Payload.Number(payload, "focusExposure") is { } exposure && exposure > 0) focusExposure = exposure;
        if (Payload.Text(payload, "focusFilter") is { } filter) focusFilter = filter is "--" or "" ? null : filter;
        if (Payload.Number(payload, "focusTicks") is { } ticks && ticks >= 1) focusTicks = (int)ticks;
        if (Payload.Number(payload, "absTicksSpin") is { } target && target >= 0) focusTarget = (int)target;
    }

    private FocuserSnapshot ConnectedFocuser() =>
        nina.Focuser is { Connected: true } focuser ? focuser : throw new InvalidOperationException("No focuser is connected in NINA");

    /// <summary>Run one focus task at a time; focus_stop cancels it.</summary>
    private void StartFocusTask(string what, Func<CancellationToken, Task> work)
    {
        CancellationTokenSource source;
        lock (sync)
        {
            if (focusSource != null)
            {
                Notify("Focus is already running.", Severity.Warn, Source.Focus);
                return;
            }
            focusSource = source = new CancellationTokenSource();
        }
        Background(what, async () =>
        {
            try
            {
                await work(source.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (sync) focusSource = null;
                if (source.IsCancellationRequested) SetFocusState(new JsonObject { ["status"] = "Aborted" });
                source.Dispose();
            }
        }, Source.Focus);
    }

    private async Task RunAutoFocusAsync(CancellationToken token)
    {
        ConnectedFocuser();
        // NINA raises AutoFocusStarted, which resets the website's graph.
        var best = await nina.AutoFocusAsync(token).ConfigureAwait(false);
        if (token.IsCancellationRequested) return;
        if (best is { } position) SetFocusState(new JsonObject { ["pos"] = position });
    }

    private async Task RunFocusFramesAsync(bool loop, CancellationToken token)
    {
        if (nina.Camera is not { Connected: true }) throw new InvalidOperationException("No camera is connected in NINA");
        int? filterIndex = null;
        if (focusFilter != null && nina.FilterWheel is { Connected: true } wheel)
        {
            var index = wheel.Filters.ToList().IndexOf(focusFilter);
            if (index >= 0) filterIndex = index;
        }
        SetFocusState(new JsonObject { ["status"] = "Framing" });
        do
        {
            var hfr = await nina.FocusFrameAsync(focusExposure, filterIndex, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) break;
            SetFocusState(new JsonObject { ["hfr"] = double.IsFinite(hfr) ? Math.Round(hfr, 3) : -1 });
        } while (loop && !token.IsCancellationRequested);
        if (!token.IsCancellationRequested) SetFocusState(new JsonObject { ["status"] = "Idle" });
    }

    private void StopFocus()
    {
        CancellationTokenSource? source;
        lock (sync) source = focusSource;
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
    }

    private void MoveFocuser(int steps)
    {
        ConnectedFocuser();
        Background(steps < 0 ? "Focus in" : "Focus out", () => nina.MoveFocuserRelativeAsync(steps, CancellationToken.None), Source.Focus);
    }

    private void OnAutoFocusStarted()
    {
        Notify("Autofocus operation started", Severity.Info, Source.Focus);
        SetFocusState(new JsonObject { ["status"] = "In Progress" });
    }

    private void OnAutoFocusPoint(int position, double hfr) =>
        SetFocusState(new JsonObject { ["pos"] = position, ["hfr"] = double.IsFinite(hfr) ? Math.Round(hfr, 3) : -1 });

    private void OnAutoFocusEnded(bool success)
    {
        SetFocusState(new JsonObject { ["status"] = success ? "Complete" : "Failed" });
        if (!success) Notify("Autofocus failed.", Severity.Warn, Source.Focus);
    }

    private bool HandleFocus(string type, JsonNode payload)
    {
        switch (type)
        {
            case Commands.FocusStart:
                StartFocusTask("Autofocus", RunAutoFocusAsync);
                return true;
            case Commands.FocusStop:
                StopFocus();
                return true;
            case Commands.FocusLoop:
                StartFocusTask("Focus loop", t => RunFocusFramesAsync(true, t));
                return true;
            case Commands.FocusCapture:
                StartFocusTask("Focus frame", t => RunFocusFramesAsync(false, t));
                return true;
            case Commands.FocusReset:
                StopFocus();
                SetFocusState(new JsonObject { ["status"] = "Idle" });
                return true;
            case Commands.FocusIn:
                MoveFocuser(-(int)(Payload.Number(payload, "steps") ?? focusTicks));
                return true;
            case Commands.FocusOut:
                MoveFocuser((int)(Payload.Number(payload, "steps") ?? focusTicks));
                return true;
            case Commands.FocusSetAllSettings:
                ApplyFocusSettings(payload);
                return true;
            case Commands.FocusGetAllSettings:
                link.SendResponse(Commands.FocusGetAllSettings, FocusSettingsPayload());
                return true;
            default:
                return false;
        }
    }
}
