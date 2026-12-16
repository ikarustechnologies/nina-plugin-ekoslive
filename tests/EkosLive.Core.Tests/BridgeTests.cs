using System.Text;
using System.Text.Json.Nodes;
using EkosLive.Core;
using NUnit.Framework;

namespace EkosLive.Core.Tests;

[TestFixture]
public class BridgeTests
{
    private FakeLink link = null!;
    private FakeNina nina = null!;
    private Bridge bridge = null!;

    [SetUp]
    public void SetUp()
    {
        link = new FakeLink();
        nina = new FakeNina();
        bridge = new Bridge(link, nina, refreshPeriod: TimeSpan.FromMilliseconds(30));
        bridge.Start();
    }

    [TearDown]
    public void TearDown() => bridge.Dispose();

    /// <summary>Act like the server when a browser attaches, with its bootstrap requests.</summary>
    private void AttachBrowser()
    {
        link.Attach();
        foreach (var type in new[] { Commands.GetConnection, Commands.GetDrivers, Commands.GetScopes, Commands.GetProfiles, Commands.GetDevices })
            link.Command(type);
    }

    [Test]
    public async Task SendsNothingButEventsUntilABrowserAttaches()
    {
        link.Command(Commands.GetDevices);
        await Task.Delay(100);
        Assert.That(link.Sent, Is.Empty);
    }

    [Test]
    public async Task LooksLikeAnOnlineEkosWithNinaEquipment()
    {
        AttachBrowser();
        var connection = await link.WaitFor(Commands.NewConnectionState);
        Assert.That((bool?)connection!["online"], Is.True);

        var devices = await link.WaitFor(Commands.GetDevices, p => p!.AsArray().Count == 3);
        var names = devices!.AsArray().Select(d => (string?)d!["name"]).ToList();
        Assert.That(names, Is.EqualTo(new[] { "Mount Simulator", "Camera Simulator", "Filter Wheel Simulator" }));
        Assert.That(devices.AsArray().Select(d => (int?)d!["interface"]), Is.EqualTo(new int?[] { 1, 2, 16 }));

        var train = (await link.WaitFor(Commands.TrainGetAll))!.AsArray()[0]!;
        Assert.That((string?)train["camera"], Is.EqualTo("Camera Simulator"));
        Assert.That((string?)train["filterwheel"], Is.EqualTo("Filter Wheel Simulator"));

        var profiles = await link.WaitFor(Commands.GetProfiles);
        Assert.That((string?)profiles!["selectedProfile"], Is.EqualTo("NINA"));
    }

    [Test]
    public async Task DescribesDevicesWithEnoughIndiProperties()
    {
        AttachBrowser();
        await link.WaitFor(Commands.GetDevices, p => p!.AsArray().Count == 3);
        link.Command(Commands.DeviceGet, "{\"device\":\"Camera Simulator\"}");
        var camera = await link.WaitFor(Commands.DeviceGet);
        var props = camera!["properties"]!.AsArray().Select(p => (string?)p!["name"]).ToList();
        // The website treats a device with fewer than 10 properties as not ready.
        Assert.That(props.Count, Is.GreaterThanOrEqualTo(10));
        Assert.That(props, Does.Contain("CCD_TEMPERATURE").And.Contain("CCD_GAIN").And.Contain("DRIVER_INFO"));
    }

    [Test]
    public async Task SendsMountPositionInDegrees()
    {
        link.Attach();
        var state = await link.WaitFor(Commands.NewMountState, p => p!["ra"] != null);
        Assert.That((double?)state!["ra"], Is.EqualTo(150));
        Assert.That((double?)state["ra0"], Is.EqualTo(149.7));
        // LST 11 h = 165 degrees, RA 150 degrees: hour angle 15 degrees.
        Assert.That((double?)state["ha"], Is.EqualTo(15).Within(1e-9));
    }

    [Test]
    public async Task GotoConvertsRaHoursToDegrees()
    {
        link.Attach();
        link.Command(Commands.MountGotoRaDe, "{\"ra\":\"10:30:00\",\"de\":\"-5:30:00\",\"isJ2000\":true}");
        await nina.WaitForCall("slew 157.500 -5.500 J2000");
        link.Command(Commands.MountGotoRaDe, "{\"ra\":2.5,\"de\":45}");
        await nina.WaitForCall("slew 37.500 45.000 JNow");
    }

    [Test]
    public async Task ParksAndControlsTracking()
    {
        link.Attach();
        link.Command(Commands.MountPark);
        await nina.WaitForCall("park");
        link.Command(Commands.MountSetTracking, "{\"enabled\":false}");
        await nina.WaitForCall("tracking Stopped");
        link.Command(Commands.DevicePropertySet,
            "{\"device\":\"Mount Simulator\",\"property\":\"TELESCOPE_TRACK_MODE\",\"elements\":[{\"name\":\"TRACK_LUNAR\",\"state\":1}]}");
        await nina.WaitForCall("tracking Lunar");
    }

    [Test]
    public async Task PreviewUsesTheWebsiteSettingsAndSendsTheImage()
    {
        AttachBrowser();
        await link.WaitFor(Commands.GetDevices, p => p!.AsArray().Count == 3);
        link.Command(Commands.CaptureSetAllSettings,
            "{\"captureExposureN\":\"2.5\",\"captureGainN\":120,\"captureOffsetN\":10,\"captureBinHN\":2,\"captureBinVN\":2,\"captureTypeS\":\"Dark\",\"FilterPosCombo\":\"R\"}");
        link.Command(Commands.CapturePreview);

        await link.WaitFor(Commands.NewCaptureState, p => (string?)p!["status"] == "Image Received");
        var request = nina.Captures.Single();
        Assert.That(request, Is.EqualTo(new CaptureRequest(2.5, 120, 10, 2, 2, "DARK", 1)));

        var frame = link.Images.Single();
        var header = Encoding.UTF8.GetString(frame, 0, PreviewFrame.MetadataPacket).TrimEnd('\0');
        var metadata = JsonNode.Parse(header)!;
        Assert.That((string?)metadata["resolution"], Is.EqualTo("1920x1440"));
        Assert.That((string?)metadata["bin"], Is.EqualTo("2x2"));
        Assert.That((string?)metadata["exposure"], Is.EqualTo("2.5"));
        Assert.That((string?)metadata["ext"], Is.EqualTo("jpg"));
        Assert.That(frame.Skip(PreviewFrame.MetadataPacket), Is.EqualTo(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }));
        await link.WaitFor(Commands.NewCaptureState, p => (string?)p!["status"] == "Idle");
    }

    [Test]
    public async Task LoopRunsUntilStopped()
    {
        link.Attach();
        link.Command(Commands.CaptureLoop);
        await Task.Delay(150);
        link.Command(Commands.CaptureStop);
        await link.WaitFor(Commands.NewCaptureState, p => (string?)p!["status"] == "Aborted");
        Assert.That(nina.Captures.Count, Is.GreaterThan(1));
        Assert.That(nina.Calls, Does.Contain("abort"));
    }

    [Test]
    public async Task RefusesAnUnknownFilter()
    {
        link.Attach();
        link.Command(Commands.CaptureSetAllSettings, "{\"FilterPosCombo\":\"Ha\"}");
        link.Command(Commands.CapturePreview);
        var note = await link.WaitFor(Commands.NewNotification);
        Assert.That((string?)note!["message"], Does.Contain("Filter Ha is not in the filter wheel"));
        Assert.That(nina.Captures, Is.Empty);
    }

    [Test]
    public async Task FilterSlotsStartAtOne()
    {
        link.Attach();
        await link.WaitFor(Commands.GetDevices);
        link.Command(Commands.DevicePropertySet,
            "{\"device\":\"Filter Wheel Simulator\",\"property\":\"FILTER_SLOT\",\"elements\":[{\"name\":\"FILTER_SLOT_VALUE\",\"value\":3}]}");
        await nina.WaitForCall("filter 2");
    }

    [Test]
    public async Task CoolsTheCamera()
    {
        link.Attach();
        await link.WaitFor(Commands.GetDevices);
        link.Command(Commands.DevicePropertySet,
            "{\"device\":\"Camera Simulator\",\"property\":\"CCD_TEMPERATURE\",\"elements\":[{\"name\":\"CCD_TEMPERATURE_VALUE\",\"value\":-10}]}");
        await nina.WaitForCall("cool -10");
        link.Command(Commands.DevicePropertySet,
            "{\"device\":\"Camera Simulator\",\"property\":\"CCD_COOLER\",\"elements\":[{\"name\":\"COOLER_ON\",\"state\":0},{\"name\":\"COOLER_OFF\",\"state\":1}]}");
        await nina.WaitForCall("warm");
    }

    [Test]
    public async Task PushesChangedPropertiesTheWebsiteSubscribedTo()
    {
        link.Attach();
        await link.WaitFor(Commands.GetDevices);
        link.Command(Commands.DevicePropertySubscribe, "{\"device\":\"Camera Simulator\",\"properties\":[\"CCD_TEMPERATURE\"]}");
        await Task.Delay(100);

        nina.Camera = new CameraSnapshot { Name = "Camera Simulator", Connected = true, CanSetTemperature = true, Temperature = -5 };
        nina.RaiseChanged();

        var update = await link.WaitFor(Commands.DevicePropertyGet, p => (string?)p!["name"] == "CCD_TEMPERATURE");
        Assert.That((double?)update!["numbers"]![0]!["value"], Is.EqualTo(-5));
        // Compact form: no labels.
        Assert.That(update["label"], Is.Null);
    }

    [Test]
    public async Task TellsTheWebsiteWhenDevicesComeAndGo()
    {
        link.Attach();
        await link.WaitFor(Commands.GetDevices, p => p!.AsArray().Count == 3);
        nina.FilterWheel = null;
        nina.RaiseChanged();
        await link.WaitFor(Commands.GetDevices, p => p!.AsArray().Count == 2);
    }

    [Test]
    public async Task ForwardsImagesNinaTakesItself()
    {
        link.Attach();
        // NINA's own sequence takes an image: the bridge did not ask for it.
        await nina.CaptureAsync(new CaptureRequest(30, null, null, 1, 1, "LIGHT", null), CancellationToken.None);
        Assert.That(link.Images, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ExplainsWhatNinaCannotDoYet()
    {
        link.Attach();
        link.Command(Commands.MountGotoTarget, "{\"target\":\"M31\"}");
        var note = await link.WaitFor(Commands.NewNotification);
        Assert.That((string?)note!["message"], Does.Contain("Goto by object name"));
    }
}
