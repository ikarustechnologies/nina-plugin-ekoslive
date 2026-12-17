using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace EkosLive.Core;

// Cloud storage: every frame NINA saves goes to the user's EkosLive cloud
// when "EkosLive Cloud" is on in the website's settings. Like KStars
// (media.cpp), the preview goes first on /media/ekos, then the file on
// /cloud/ekos with the same uuid.
public sealed partial class Bridge
{
    public const int CloudMetadataPacket = 2048;
    public const string CloudOption = "ekosLiveCloud";

    private readonly Dictionary<string, JsonNode?> options = new();

    /// <summary>Whether saved frames go to the cloud. The plugin keeps it between runs.</summary>
    public bool CloudEnabled
    {
        get
        {
            lock (options) return options.TryGetValue(CloudOption, out var v) && v is JsonValue j && j.TryGetValue(out bool b) && b;
        }
        set
        {
            lock (options) options[CloudOption] = value;
        }
    }

    /// <summary>Raised when the website turns cloud storage on or off.</summary>
    public event Action<bool>? CloudEnabledChanged;

    private static IEnumerable<JsonNode> OptionList(JsonNode payload) =>
        (payload as JsonArray ?? payload["options"] as JsonArray ?? new JsonArray()).Where(o => o != null)!;

    private void SetOptions(JsonNode payload)
    {
        var cloudBefore = CloudEnabled;
        foreach (var option in OptionList(payload))
        {
            if (Payload.Text(option, "name") is not { } name) continue;
            lock (options) options[name] = option["value"]?.DeepClone();
        }
        var cloud = CloudEnabled;
        if (cloud != cloudBefore)
        {
            log.Info($"Cloud storage {(cloud ? "on" : "off")}");
            CloudEnabledChanged?.Invoke(cloud);
        }
    }

    private void GetOptions(JsonNode payload)
    {
        var result = new JsonArray();
        foreach (var option in OptionList(payload))
        {
            if (Payload.Text(option, "name") is not { } name) continue;
            JsonNode? value;
            lock (options)
            {
                if (!options.TryGetValue(name, out value))
                {
                    // Unknown options are left out rather than guessed; cloud storage is off until turned on.
                    if (name != CloudOption) continue;
                    value = false;
                }
            }
            result.Add(new JsonObject { ["name"] = name, ["value"] = value?.DeepClone() });
        }
        link.SendResponse(Commands.OptionGet, result);
    }

    private void OnImageSaved(SavedImage image)
    {
        if (!CloudEnabled) return;
        _ = Task.Run(() =>
        {
            try
            {
                SendToCloud(image);
            }
            catch (Exception ex)
            {
                log.Warn($"Could not send {Path.GetFileName(image.Path)} to the cloud: {ex.Message}");
            }
        });
    }

    private void SendToCloud(SavedImage image)
    {
        var uuid = PreviewFrame.NewUuid();
        // The server makes the cloud preview from this, so send it even with no browser watching.
        link.SendImage(PreviewFrame.Build(PreviewFrame.Metadata(image.Preview, uuid), image.Preview.Jpeg), always: true);

        byte[] data;
        using (var file = new FileStream(image.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream())
        {
            file.CopyTo(memory);
            data = memory.ToArray();
        }

        var name = Path.GetFileName(image.Path);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext is ".fits" or ".fit" or ".fts" or ".xisf")
        {
            data = Gzip(data);
            name += ".gz";
        }

        var frame = BuildCloudFrame(CloudMetadata(image.Header, uuid, name, data.Length), data);
        var sent = link.SendCloud(frame);
        log.Info($"Cloud {name}, {PreviewFrame.FormatSize(data.Length)}{(sent ? "" : " (not sent: cloud uploads are off)")}");
    }

    internal static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(data);
        return output.ToArray();
    }

    internal static JsonObject CloudMetadata(IReadOnlyDictionary<string, string> header, string uuid, string filename, long size)
    {
        var metadata = new JsonObject();
        foreach (var (key, text) in header)
        {
            var value = text.Length > 80 ? text[..80] : text;
            metadata[key.ToLowerInvariant()] = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && key is not ("date-obs" or "DATE-OBS")
                ? JsonValue.Create(number)
                : JsonValue.Create(value);
        }
        metadata["uuid"] = uuid;
        metadata["filename"] = filename;
        metadata["filesize"] = size;
        metadata["Content-Disposition"] = $"attachment;filename={filename}";
        return metadata;
    }

    internal static byte[] BuildCloudFrame(JsonObject metadata, byte[] data)
    {
        var header = Encoding.UTF8.GetBytes(metadata.ToJsonString());
        if (header.Length > CloudMetadataPacket)
            throw new InvalidOperationException($"Cloud metadata is {header.Length} bytes, more than {CloudMetadataPacket}");
        var frame = new byte[CloudMetadataPacket + data.Length];
        header.CopyTo(frame, 0);
        data.CopyTo(frame, CloudMetadataPacket);
        return frame;
    }
}
