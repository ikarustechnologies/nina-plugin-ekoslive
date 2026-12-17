using System.Globalization;
using System.Text.Json.Nodes;

namespace EkosLive.Core;

// Align: plate solve, sync, or center on the last goto target, through
// NINA's plate solver. Status strings and solution fields follow KStars
// (ekos.h and align_solver.cpp).
public sealed partial class Bridge
{
    private AlignAction alignAction = AlignAction.Center;
    private double? alignExposure;
    private int? alignBinning;
    private int? alignGain;
    private string? alignFilter;
    private double? alignThreshold;
    private CancellationTokenSource? alignSource;
    private string alignStatus = "Idle";

    private void SetAlignStatus(string status)
    {
        alignStatus = status;
        link.SendResponse(Commands.NewAlignState, new JsonObject { ["status"] = status });
    }

    private JsonObject AlignSettingsPayload()
    {
        var d = nina.GetAlignDefaults();
        return new JsonObject
        {
            ["syncR"] = alignAction == AlignAction.Sync,
            ["slewR"] = alignAction == AlignAction.Center,
            ["nothingR"] = alignAction == AlignAction.Solve,
            ["alignExposure"] = alignExposure ?? d.Exposure,
            ["alignBinning"] = alignBinning ?? d.Binning,
            ["alignGain"] = alignGain ?? d.Gain ?? 0,
            ["alignFilter"] = alignFilter ?? "--",
            ["alignAccuracyThreshold"] = alignThreshold ?? d.ThresholdArcsec,
        };
    }

    private void ApplyAlignSettings(JsonNode payload)
    {
        // The website sends an empty map on load: keep the defaults.
        if (Payload.Bool(payload, "syncR") == true) alignAction = AlignAction.Sync;
        if (Payload.Bool(payload, "slewR") == true) alignAction = AlignAction.Center;
        if (Payload.Bool(payload, "nothingR") == true) alignAction = AlignAction.Solve;
        if (Payload.Number(payload, "alignExposure") is { } exposure && exposure > 0) alignExposure = exposure;
        if (Payload.Number(payload, "alignBinning") is { } binning && binning >= 1) alignBinning = (int)binning;
        if (Payload.Number(payload, "alignGain") is { } gain) alignGain = (int)Math.Round(gain);
        if (Payload.Text(payload, "alignFilter") is { } filter) alignFilter = filter == "--" ? null : filter;
        if (Payload.Number(payload, "alignAccuracyThreshold") is { } threshold && threshold > 0) alignThreshold = threshold;
        link.SendResponse(Commands.AlignGetAllSettings, AlignSettingsPayload());
    }

    private void StartAlign()
    {
        CancellationTokenSource source;
        lock (sync)
        {
            if (alignSource != null)
            {
                Notify("Align is already running.", Severity.Warn);
                return;
            }
            alignSource = source = new CancellationTokenSource();
        }

        var d = nina.GetAlignDefaults();
        int? filterIndex = null;
        if (alignFilter != null && nina.FilterWheel is { Connected: true } wheel)
        {
            var index = wheel.Filters.ToList().IndexOf(alignFilter);
            if (index >= 0) filterIndex = index;
        }
        var target = lastTarget;
        var request = new AlignRequest(
            alignAction,
            alignExposure ?? d.Exposure,
            alignBinning ?? d.Binning,
            alignGain ?? d.Gain,
            filterIndex,
            alignThreshold ?? d.ThresholdArcsec,
            target?.Ra,
            target?.Dec,
            target?.J2000 ?? true);

        Background("Align", () => RunAlignAsync(request, source));
    }

    private async Task RunAlignAsync(AlignRequest request, CancellationTokenSource source)
    {
        var success = false;
        try
        {
            SetAlignStatus("In Progress");
            success = await nina.AlignAsync(request, SendSolution, source.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (sync) alignSource = null;
            SetAlignStatus(source.IsCancellationRequested ? "Aborted" : success ? "Complete" : "Failed");
            if (!success && !source.IsCancellationRequested)
                Notify("Plate solving failed.", Severity.Warn);
            source.Dispose();
        }
    }

    private void SendSolution(AlignSolution s)
    {
        var raHours = s.RaJ2000 / 15;
        // The website calls toFixed on these numbers: never send null.
        link.SendResponse(Commands.NewAlignState, new JsonObject
        {
            ["solution"] = new JsonObject
            {
                ["camera"] = nina.Camera?.Name ?? "",
                ["ra"] = FormatSexagesimal(raHours, hours: true),
                ["ra.Hours"] = Finite(raHours),
                ["de"] = FormatSexagesimal(s.DecJ2000, hours: false),
                ["de.Degrees"] = Finite(s.DecJ2000),
                ["dRA"] = Finite(s.OffsetRa),
                ["dDE"] = Finite(s.OffsetDec),
                ["dAZ"] = 0,
                ["dAL"] = 0,
                ["targetDiff"] = Finite(s.TargetDistance),
                ["pix"] = Finite(s.PixelScale),
                ["PA"] = Finite(s.PositionAngle),
                ["fov"] = s.FieldOfView,
            },
        });
        // The accuracy graph adds a point only while "In Progress".
        if (s.TargetDistance > 0) SetAlignStatus("In Progress");
    }

    private static double Finite(double value) => double.IsFinite(value) ? Math.Round(value, 4) : 0;

    /// <summary>"05:35:17" for hours, "-05:23:28" for degrees.</summary>
    internal static string FormatSexagesimal(double value, bool hours)
    {
        if (!double.IsFinite(value)) return "";
        var sign = value < 0 ? "-" : hours ? "" : "+";
        var total = Math.Round(Math.Abs(value) * 3600);
        var a = (int)(total / 3600);
        var b = (int)(total % 3600 / 60);
        var c = (int)(total % 60);
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{a:00}:{b:00}:{c:00}");
    }

    private void StopAlign()
    {
        CancellationTokenSource? source;
        lock (sync) source = alignSource;
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
    }

    private bool HandleAlign(string type, JsonNode payload)
    {
        switch (type)
        {
            case Commands.AlignSolve:
                StartAlign();
                return true;
            case Commands.AlignStop:
                StopAlign();
                return true;
            case Commands.AlignSetAllSettings:
                ApplyAlignSettings(payload);
                return true;
            case Commands.AlignGetAllSettings:
                link.SendResponse(Commands.AlignGetAllSettings, AlignSettingsPayload());
                return true;
            default:
                return false;
        }
    }
}
