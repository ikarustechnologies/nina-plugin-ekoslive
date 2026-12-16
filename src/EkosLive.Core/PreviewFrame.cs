using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace EkosLive.Core;

/// <summary>
/// Preview images go to EkosLive as one binary websocket frame: a JSON header
/// padded with zero bytes to <see cref="MetadataPacket"/> bytes, then the JPEG.
/// This matches KStars (kstars/ekos/ekoslive/media.cpp).
/// </summary>
public static class PreviewFrame
{
    public const int MetadataPacket = 512;
    public const int MaxWidth = 1920;
    public const int JpegQuality = 90;

    /// <summary>A capture uuid as KStars makes it: 32 hex characters.</summary>
    public static string NewUuid() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>A byte size as text, like KDE's KFormat ("1.2 MiB").</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KiB", "MiB", "GiB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes} B"
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.0} {units[unit]}");
    }

    /// <summary>The metadata header with the fields KStars sends, several of them as strings.</summary>
    public static JsonObject Metadata(PreviewImage image, string uuid)
    {
        static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);
        static double Round(double value) => double.IsFinite(value) ? Math.Round(value, 2) : 0;

        return new JsonObject
        {
            ["resolution"] = $"{image.Width}x{image.Height}",
            ["size"] = FormatSize(image.Jpeg.Length),
            ["channels"] = image.Channels,
            ["mean"] = Round(image.Mean),
            ["median"] = Round(image.Median),
            ["stddev"] = Round(image.StdDev),
            ["min"] = Round(image.Min),
            ["max"] = Round(image.Max),
            ["bin"] = $"{image.BinX}x{image.BinY}",
            ["bpp"] = image.BitDepth.ToString(CultureInfo.InvariantCulture),
            ["uuid"] = uuid,
            ["exposure"] = Text(double.IsFinite(image.Exposure) ? image.Exposure : 0),
            ["focal_length"] = "0",
            ["aperture"] = "0",
            ["gain"] = image.Gain.ToString(CultureInfo.InvariantCulture),
            ["pixel_size"] = (double.IsFinite(image.PixelSize) ? image.PixelSize * image.BinX : 0).ToString("0.0000", CultureInfo.InvariantCulture),
            ["shadows"] = 0,
            ["midtones"] = 0.5,
            ["highlights"] = 1,
            ["hasWCS"] = false,
            ["hfr"] = -1,
            ["ext"] = "jpg",
        };
    }

    /// <summary>Build the binary frame for /media/ekos.</summary>
    public static byte[] Build(JsonObject metadata, byte[] jpeg)
    {
        var header = Encoding.UTF8.GetBytes(metadata.ToJsonString());
        if (header.Length > MetadataPacket)
            throw new InvalidOperationException($"Image metadata is {header.Length} bytes, more than {MetadataPacket}");

        var frame = new byte[MetadataPacket + jpeg.Length];
        header.CopyTo(frame, 0);
        jpeg.CopyTo(frame, MetadataPacket);
        return frame;
    }
}
