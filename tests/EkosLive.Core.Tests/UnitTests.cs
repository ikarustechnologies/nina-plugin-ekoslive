using System.Text.Json.Nodes;
using EkosLive.Core;
using NUnit.Framework;

namespace EkosLive.Core.Tests;

[TestFixture]
public class UnitTests
{
    [TestCase("12:30:45", 12.5125)]
    [TestCase("12 30 45", 12.5125)]
    [TestCase("12h30m45s", 12.5125)]
    [TestCase("-05:30:00", -5.5)]
    [TestCase("+05:30", 5.5)]
    [TestCase("12.5", 12.5)]
    public void ParsesSexagesimal(string text, double expected) =>
        Assert.That(Sexagesimal.Parse(text), Is.EqualTo(expected).Within(1e-9));

    [TestCase("")]
    [TestCase("abc")]
    [TestCase("1:2:3:4")]
    public void RejectsBadCoordinates(string text) => Assert.That(double.IsNaN(Sexagesimal.Parse(text)));

    [TestCase(190, -170)]
    [TestCase(-190, 170)]
    [TestCase(45, 45)]
    public void WrapsAngles(double input, double expected) => Assert.That(Sexagesimal.Wrap180(input), Is.EqualTo(expected));

    [TestCase(512, "512 B")]
    [TestCase(1536, "1.5 KiB")]
    [TestCase(3 * 1024 * 1024, "3.0 MiB")]
    public void FormatsSizes(long bytes, string expected) => Assert.That(PreviewFrame.FormatSize(bytes), Is.EqualTo(expected));

    [Test]
    public void UuidsAre32Hex() => Assert.That(PreviewFrame.NewUuid(), Does.Match("^[0-9a-f]{32}$"));

    [Test]
    public void FramesPadTheHeaderTo512Bytes()
    {
        var frame = PreviewFrame.Build(new JsonObject { ["a"] = 1 }, new byte[] { 1, 2, 3 });
        Assert.That(frame.Length, Is.EqualTo(515));
        Assert.That(frame[7], Is.EqualTo(0));
        Assert.That(frame[512..], Is.EqualTo(new byte[] { 1, 2, 3 }));
    }

    [Test]
    public void RefusesHeadersOver512Bytes() =>
        Assert.Throws<InvalidOperationException>(() => PreviewFrame.Build(new JsonObject { ["a"] = new string('x', 600) }, Array.Empty<byte>()));

    [Test]
    public void RealMetadataFitsInTheHeader()
    {
        var image = new PreviewImage { Jpeg = new byte[100], Width = 9576, Height = 6388, Mean = 1234.5678, Median = 1200, StdDev = 345.678, Min = 0, Max = 65535, Exposure = 300, Gain = 100, PixelSize = 3.76 };
        Assert.DoesNotThrow(() => PreviewFrame.Build(PreviewFrame.Metadata(image, PreviewFrame.NewUuid()), image.Jpeg));
    }

    [Test]
    public void CompactDropsLabelsAndLimits()
    {
        var prop = IndiProperties.NumberProp("Cam", "CCD_TEMPERATURE", "Temperature", "Main", IndiProperties.Perm.RW,
            new[] { new IndiProperties.Number("CCD_TEMPERATURE_VALUE", "Temp", -10, -50, 50) });
        var compact = IndiProperties.Compact(prop);
        Assert.That(compact.ToJsonString(), Is.EqualTo("{\"device\":\"Cam\",\"name\":\"CCD_TEMPERATURE\",\"state\":1,\"numbers\":[{\"name\":\"CCD_TEMPERATURE_VALUE\",\"value\":-10}]}"));
    }

    [Test]
    public void MissingNumbersBecomeZero()
    {
        var camera = new CameraSnapshot { Name = "Cam", Temperature = double.NaN, CanSetTemperature = true };
        var props = IndiProperties.Camera(camera, new CaptureSettings(), 0, "NINA");
        var temperature = props.Single(p => (string?)p["name"] == "CCD_TEMPERATURE");
        Assert.That((double?)temperature["numbers"]![0]!["value"], Is.EqualTo(0));
    }
}
