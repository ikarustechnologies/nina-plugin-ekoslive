using System.Text.Json.Nodes;

namespace EkosLive.Core;

// Guide: start, stop and clear calibration through NINA's guider (PHD2 or
// another program), with the drift graph and RMS values.
public sealed partial class Bridge
{
    private string guideStatus = "Idle";
    private readonly JsonObject guideSettings = new();

    private void SetGuideStatus(string status)
    {
        guideStatus = status;
        link.SendResponse(Commands.NewGuideState, new JsonObject { ["status"] = status });
    }

    private GuiderSnapshot ConnectedGuider() =>
        nina.Guider is { Connected: true } guider ? guider : throw new InvalidOperationException("No guider is connected in NINA");

    private void OnGuideStep(double raArcsec, double decArcsec)
    {
        var g = nina.Guider;
        link.SendResponse(Commands.NewGuideState, new JsonObject
        {
            ["drift_ra"] = Finite(raArcsec),
            ["drift_de"] = Finite(decArcsec),
            ["rarms"] = Finite(g?.RmsRa ?? 0),
            ["derms"] = Finite(g?.RmsDec ?? 0),
        });
    }

    private void OnGuidingChanged(bool guiding)
    {
        if (guiding) SetGuideStatus("Guiding");
        else if (guideStatus == "Guiding") SetGuideStatus("Idle");
    }

    private bool HandleGuide(string type, JsonNode payload)
    {
        switch (type)
        {
            case Commands.GuideStart:
                ConnectedGuider();
                SetGuideStatus("Calibrating");
                Background("Start guiding", async () =>
                {
                    try
                    {
                        await nina.StartGuidingAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        SetGuideStatus("Calibration Failed");
                        throw;
                    }
                });
                return true;
            case Commands.GuideStop:
                ConnectedGuider();
                SetGuideStatus("Aborted");
                Background("Stop guiding", () => nina.StopGuidingAsync(CancellationToken.None));
                return true;
            case Commands.GuideClear:
                if (!ConnectedGuider().CanClearCalibration) throw new InvalidOperationException("This guider can't clear its calibration");
                Background("Clear calibration", async () =>
                {
                    await nina.ClearCalibrationAsync(CancellationToken.None).ConfigureAwait(false);
                    Notify("Guiding calibration cleared.");
                });
                return true;
            case Commands.GuideSetAllSettings:
                // The guiding program keeps its own settings; remember these so the page shows them back.
                if (payload is JsonObject settings)
                    foreach (var (key, value) in settings) guideSettings[key] = value?.DeepClone();
                return true;
            case Commands.GuideGetAllSettings:
                link.SendResponse(Commands.GuideGetAllSettings, (JsonObject)guideSettings.DeepClone());
                return true;
            default:
                return false;
        }
    }
}
