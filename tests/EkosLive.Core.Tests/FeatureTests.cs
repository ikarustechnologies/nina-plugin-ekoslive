using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using EkosLive.Core;
using NUnit.Framework;

namespace EkosLive.Core.Tests;

/// <summary>The modules beyond preview capture: one test or two per feature in the plan.</summary>
[TestFixture]
public class FeatureTests
{
    private FakeLink link = null!;
    private FakeNina nina = null!;
    private Bridge bridge = null!;

    [SetUp]
    public void SetUp()
    {
        link = new FakeLink();
        nina = new FakeNina { Focuser = FakeNina.SimFocuser, Guider = FakeNina.SimGuider };
        bridge = new Bridge(link, nina, refreshPeriod: TimeSpan.FromMilliseconds(30));
        bridge.Start();
        link.Attach();
    }

    [TearDown]
    public void TearDown() => bridge.Dispose();

    private static JsonObject Header(byte[] frame, int size) =>
        JsonNode.Parse(Encoding.UTF8.GetString(frame, 0, size).TrimEnd('\0'))!.AsObject();

    private void Set(string device, string property, string elements) =>
        link.Command(Commands.DevicePropertySet, $"{{\"device\":\"{device}\",\"property\":\"{property}\",\"elements\":{elements}}}");

    // Equipment setup -------------------------------------------------------

    [Test]
    public async Task ListsEveryNinaDeviceAndNamesThemInTheTrain()
    {
        nina.Rotator = new RotatorSnapshot { Name = "Rotator Simulator", Connected = true, Angle = 90 };
        nina.Dome = new DomeSnapshot { Name = "Dome Simulator", Connected = true, CanSetShutter = true, Shutter = "Closed" };
        nina.FlatDevice = new FlatDeviceSnapshot { Name = "Flat Panel", Connected = true, HasCover = true, HasLight = true };
        nina.Weather = new WeatherSnapshot { Name = "Weather Station", Connected = true, Readings = new[] { ("WEATHER_TEMPERATURE", "Temperature", 10.0) } };
        nina.SafetyMonitor = new SafetySnapshot { Name = "Safety Monitor", Connected = true, IsSafe = true };
        nina.Switches = new SwitchSnapshot { Name = "Power Box", Connected = true, Switches = new[] { new SwitchItem(0, "Dew heater", 1, true, 0, 1, 1) } };

        link.Command(Commands.GetDevices);
        var devices = await link.WaitFor(Commands.GetDevices, p => p!.AsArray().Count == 11);
        Assert.That(devices!.AsArray().Select(d => (string?)d!["name"]),
            Does.Contain("Focuser Simulator").And.Contain("PHD2").And.Contain("Dome Simulator").And.Contain("Power Box"));

        link.Command(Commands.TrainGetAll);
        // The first refresh already sent a train, before these devices were added.
        var trains = await link.WaitFor(Commands.TrainGetAll, p => (string?)p![0]!["rotator"] != "--");
        var train = trains!.AsArray()[0]!;
        Assert.That((string?)train["focuser"], Is.EqualTo("Focuser Simulator"));
        Assert.That((string?)train["guider"], Is.EqualTo("PHD2"));
        Assert.That((string?)train["rotator"], Is.EqualTo("Rotator Simulator"));
        Assert.That((string?)train["dustcap"], Is.EqualTo("Flat Panel"));
        Assert.That((string?)train["lightbox"], Is.EqualTo("Flat Panel"));
    }

    [Test]
    public async Task ProfileStartConnectsEverything()
    {
        link.Command(Commands.ProfileStart, "{\"name\":\"NINA\"}");
        await nina.WaitForCall("connect all");
        link.Command(Commands.ProfileStop);
        await nina.WaitForCall("disconnect all");
    }

    [Test]
    public async Task ControlsDomeCoverRotatorAndSwitches()
    {
        nina.Rotator = new RotatorSnapshot { Name = "Rotator Simulator", Connected = true };
        nina.Dome = new DomeSnapshot { Name = "Dome Simulator", Connected = true, CanSetShutter = true, CanSetAzimuth = true };
        nina.FlatDevice = new FlatDeviceSnapshot { Name = "Flat Panel", Connected = true, HasCover = true, HasLight = true };
        nina.Switches = new SwitchSnapshot { Name = "Power Box", Connected = true, Switches = new[] { new SwitchItem(3, "Dew heater", 0, true, 0, 1, 1) } };
        link.Command(Commands.GetDevices);
        await link.WaitFor(Commands.GetDevices, p => p!.AsArray().Count == 9);

        Set("Dome Simulator", "DOME_SHUTTER", "[{\"name\":\"SHUTTER_OPEN\",\"state\":1}]");
        await nina.WaitForCall("open shutter");
        Set("Dome Simulator", "ABS_DOME_POSITION", "[{\"name\":\"DOME_ABSOLUTE_POSITION\",\"value\":120}]");
        await nina.WaitForCall("dome to 120");
        Set("Flat Panel", "CAP_PARK", "[{\"name\":\"UNPARK\",\"state\":1}]");
        await nina.WaitForCall("open cover");
        Set("Flat Panel", "FLAT_LIGHT_INTENSITY", "[{\"name\":\"FLAT_LIGHT_INTENSITY_VALUE\",\"value\":42}]");
        await nina.WaitForCall("brightness 42");
        Set("Rotator Simulator", "ABS_ROTATOR_ANGLE", "[{\"name\":\"ANGLE\",\"value\":45}]");
        await nina.WaitForCall("rotate 45");
        Set("Power Box", "SWITCH_3", "[{\"name\":\"ON\",\"state\":1}]");
        await nina.WaitForCall("switch 3 1");
    }

    // Mount extras ----------------------------------------------------------

    [Test]
    public async Task DirectionPadMovesAndStopsTheAxis()
    {
        link.Command(Commands.MountSetSlewRate, "{\"rate\":0}");
        link.Command(Commands.MountSetMotion, "{\"direction\":\"N\",\"action\":true}");
        await nina.WaitForCall($"move dec {360.0 / 86164.0905:F4}");
        await link.WaitFor(Commands.NewMountState, p => (string?)p!["status"] == "Moving N");
        link.Command(Commands.MountSetMotion, "{\"direction\":\"N\",\"action\":false}");
        await nina.WaitForCall("move dec 0.0000");
    }

    [Test]
    public async Task MeridianFlipSettingRoundTrips()
    {
        link.Command(Commands.MountSetAllSettings, "{\"executeMeridianFlip\":true,\"meridianFlipOffsetDegrees\":2.5}");
        link.Command(Commands.MountGetAllSettings);
        var settings = await link.WaitFor(Commands.MountGetAllSettings, p => (double?)p!["meridianFlipOffsetDegrees"] == 2.5);
        Assert.That(nina.MeridianFlipMinutesAfter, Is.EqualTo(10));
        Assert.That((bool?)settings!["executeMeridianFlip"], Is.True);
    }

    // Align -----------------------------------------------------------------

    [Test]
    public async Task AlignSendsTheSolution()
    {
        link.Command(Commands.AlignSetAllSettings, "{\"nothingR\":true}");
        link.Command(Commands.AlignSolve);
        await nina.WaitForCall("align Solve");
        var state = await link.WaitFor(Commands.NewAlignState, p => p!["solution"] != null);
        Assert.That((double?)state!["solution"]!["ra.Hours"], Is.EqualTo(83.82 / 15).Within(1e-3));
        Assert.That((string?)state["solution"]!["de"], Is.EqualTo("-05:23:24"));
        await link.WaitFor(Commands.NewAlignState, p => (string?)p!["status"] == "Complete");
    }

    // Focus -----------------------------------------------------------------

    [Test]
    public async Task AutofocusDrawsTheGraph()
    {
        link.Command(Commands.FocusStart);
        await link.WaitFor(Commands.NewNotification, p => (string?)p!["message"] == "Autofocus operation started");
        await link.WaitFor(Commands.NewFocusState, p => (string?)p!["status"] == "In Progress");
        await link.WaitFor(Commands.NewFocusState, p => (int?)p!["pos"] == 4900 && (double?)p["hfr"] == 3.1);
        await link.WaitFor(Commands.NewFocusState, p => (string?)p!["status"] == "Complete");
    }

    [Test]
    public async Task FocusInOutAndFrames()
    {
        link.Command(Commands.FocusIn, "{\"steps\":50}");
        await nina.WaitForCall("focus by -50");
        link.Command(Commands.FocusOut, "{\"steps\":\"25\"}");
        await nina.WaitForCall("focus by 25");
        link.Command(Commands.FocusSetAllSettings, "{\"focusExposure\":3}");
        link.Command(Commands.FocusCapture);
        await nina.WaitForCall("focus frame 3");
        await link.WaitFor(Commands.NewFocusState, p => (double?)p!["hfr"] == 2.5);
        Set("Focuser Simulator", "ABS_FOCUS_POSITION", "[{\"name\":\"FOCUS_ABSOLUTE_POSITION\",\"value\":6000}]");
        await nina.WaitForCall("focus to 6000");
    }

    // Guide -----------------------------------------------------------------

    [Test]
    public async Task GuidingReportsDriftAndRms()
    {
        link.Command(Commands.GuideStart);
        await nina.WaitForCall("guide");
        await link.WaitFor(Commands.NewGuideState, p => (string?)p!["status"] == "Guiding");
        var step = await link.WaitFor(Commands.NewGuideState, p => p!["drift_ra"] != null);
        Assert.That((double?)step!["drift_ra"], Is.EqualTo(0.3));
        Assert.That((double?)step["rarms"], Is.EqualTo(0.5));
        link.Command(Commands.GuideClear);
        await nina.WaitForCall("clear calibration");
        link.Command(Commands.GuideStop);
        await nina.WaitForCall("stop guiding");
    }

    // Sequence and logs -----------------------------------------------------

    [Test]
    public async Task StartsAndStopsNinasSequence()
    {
        link.Command(Commands.CaptureGetSequences);
        var rows = await link.WaitFor(Commands.CaptureGetSequences);
        Assert.That((string?)rows!.AsArray()[0]!["Count"], Is.EqualTo("0/10"));
        Assert.That((string?)rows.AsArray()[0]!["Bin"], Is.EqualTo("1x1"));

        link.Command(Commands.CaptureStart);
        await nina.WaitForCall("sequence start");

        nina.Sequence = new SequenceSnapshot
        {
            Running = true, Target = "M42", Completed = 3, Total = 10, ExposureTime = 60, ExposureRemaining = 20, OverallPercent = 30,
            Jobs = new[] { new SequenceJob("In Progress", 3, 10, "L", "LIGHT", 1, 1, 60, 10) },
        };
        var progress = await link.WaitFor(Commands.NewCaptureState, p => (int?)p!["seqv"] == 3);
        Assert.That((int?)progress!["seqr"], Is.EqualTo(10));
        Assert.That((string?)progress["seql"], Is.EqualTo("00:07:00"));
        Assert.That((string?)progress["status"], Is.EqualTo("Capturing"));
        await link.WaitFor(Commands.NewMountState, p => (string?)p!["target"] == "M42");

        link.Command(Commands.CaptureStop);
        await nina.WaitForCall("sequence stop");
    }

    [Test]
    public async Task SendsNinasLogNewestFirstAndClearsIt()
    {
        lock (nina.Log) nina.Log.AddRange(new[] { "line 3", "line 2", "line 1" });
        await link.WaitFor(Commands.NewCaptureState, p => (string?)p!["log"] == "line 3\nline 2\nline 1");
        // A browser that attaches gets the log once, empty here: wait for the clear's own message.
        bool Empty(JsonNode? p) => (string?)p!["log"] == "";
        var before = link.All(Commands.NewCaptureState).Count(Empty);
        link.Command(Commands.InvokeMethod, "{\"object\":\"capture\",\"name\":\"clearLog\"}");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (link.All(Commands.NewCaptureState).Count(Empty) == before && DateTime.UtcNow < until) await Task.Delay(10);
        Assert.That(link.All(Commands.NewCaptureState).Count(Empty), Is.GreaterThan(before));
        lock (nina.Log) nina.Log.Insert(0, "line 4");
        await link.WaitFor(Commands.NewCaptureState, p => (string?)p!["log"] == "line 4", 4000);
    }

    // Cloud -----------------------------------------------------------------

    [Test]
    public async Task SavedFramesGoToTheCloudWhenTurnedOn()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ekoslive-test-{Guid.NewGuid():N}.fits");
        var data = Encoding.ASCII.GetBytes("SIMPLE  =                    T");
        await File.WriteAllBytesAsync(path, data);
        try
        {
            var image = new SavedImage
            {
                Path = path,
                Preview = new PreviewImage { Jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, Width = 10, Height = 10 },
                Header = new() { ["OBJECT"] = "M42", ["EXPTIME"] = "60", ["DATE-OBS"] = "2026-12-17T01:02:03" },
            };

            nina.RaiseImageSaved(image);
            await Task.Delay(100);
            Assert.That(link.Cloud, Is.Empty, "cloud storage starts off");

            var changed = false;
            bridge.CloudEnabledChanged += on => changed = on;
            link.Command(Commands.OptionSet, "{\"options\":[{\"name\":\"ekosLiveCloud\",\"value\":true}]}");
            link.Command(Commands.OptionGet, "{\"options\":[{\"name\":\"ekosLiveCloud\"}]}");
            var options = await link.WaitFor(Commands.OptionGet);
            Assert.That((bool?)options!.AsArray()[0]!["value"], Is.True);
            Assert.That(changed, Is.True);

            nina.RaiseImageSaved(image);
            var until = DateTime.UtcNow.AddSeconds(5);
            while (link.Cloud.IsEmpty && DateTime.UtcNow < until) await Task.Delay(10);
            var frame = link.Cloud.Single();
            var metadata = Header(frame, Bridge.CloudMetadataPacket);
            Assert.That((string?)metadata["object"], Is.EqualTo("M42"));
            Assert.That((double?)metadata["exptime"], Is.EqualTo(60));
            Assert.That((string?)metadata["date-obs"], Is.EqualTo("2026-12-17T01:02:03"));
            Assert.That((string?)metadata["filename"], Does.EndWith(".fits.gz"));

            // The preview went first, with the same uuid.
            var preview = Header(link.Images.Last(), PreviewFrame.MetadataPacket);
            Assert.That((string?)preview["uuid"], Is.EqualTo((string?)metadata["uuid"]));

            using var gzip = new GZipStream(new MemoryStream(frame, Bridge.CloudMetadataPacket, frame.Length - Bridge.CloudMetadataPacket), CompressionMode.Decompress);
            using var unzipped = new MemoryStream();
            gzip.CopyTo(unzipped);
            Assert.That(unzipped.ToArray(), Is.EqualTo(data));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Live stacking ---------------------------------------------------------

    [Test]
    public async Task LiveStackingDrivesNinasLivestackPlugin()
    {
        link.Command(Commands.LivestackerInitialize);
        link.Command(Commands.LivestackerStart, "{\"stackingDirectory\":\"/x\"}");
        await nina.WaitForCall("livestack start");

        nina.RaiseStack(new StackImage
        {
            Preview = new PreviewImage { Jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, Width = 10, Height = 10 },
            Frames = 7,
            Target = "M42",
        });
        await link.WaitFor(Commands.NewLivestackerState, p => (string?)p!["state"] == "stacking" && (int?)p["frames_stacked"] == 7);
        var stack = Header(link.Images.Last(), PreviewFrame.MetadataPacket);
        Assert.That((string?)stack["uuid"], Is.EqualTo("+LS"));

        link.Command(Commands.LivestackerStop);
        await nina.WaitForCall("livestack stop");
        await link.WaitFor(Commands.NewLivestackerState, p => (string?)p!["state"] == "stopped");
    }

    [Test]
    public async Task LiveStackingExplainsWhenThePluginIsMissing()
    {
        nina.LiveStackAvailable = false;
        link.Command(Commands.LivestackerStart);
        var state = await link.WaitFor(Commands.NewLivestackerState, p => (string?)p!["state"] == "error");
        Assert.That((string?)state!["message"], Does.Contain("Livestack plugin"));
        Assert.That(nina.Calls, Does.Not.Contain("livestack start"));
    }
}
