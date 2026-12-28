using System.IO;
using System.Text.Json;

namespace JetKVM.Desktop.Native;

internal enum VirtualMediaMode
{
    CdRom,
    Disk,
}

internal sealed class VirtualMediaState
{
    public string Source { get; init; } = "";
    public string Mode { get; init; } = "";
    public string Filename { get; init; } = "";
    public string Url { get; init; } = "";
    public long Size { get; init; }

    public bool IsMounted => !string.IsNullOrEmpty(Source);

    public static VirtualMediaState? Parse(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (element.ValueKind != JsonValueKind.Object) return null;
        var source = Str(element, "source");
        var filename = Str(element, "filename");
        var url = Str(element, "url");
        if (string.IsNullOrEmpty(source) && string.IsNullOrEmpty(filename) && string.IsNullOrEmpty(url))
            return null;
        return new VirtualMediaState
        {
            Source = source,
            Mode = Str(element, "mode"),
            Filename = filename,
            Url = url,
            Size = Long(element, "size"),
        };
    }

    public string Describe()
    {
        if (!IsMounted) return "Nothing is mounted.";
        var name = !string.IsNullOrEmpty(Filename) ? Filename
            : !string.IsNullOrEmpty(Url) && Url != "/" ? Url
            : Source;
        var kind = Mode.Equals("CDROM", StringComparison.OrdinalIgnoreCase) ? "CD-ROM" : "disk";
        return $"Mounted {name} as a USB {kind} ({FormatBytes(Size)}).";
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double value = bytes;
        string[] units = ["KB", "MB", "GB", "TB"];
        var unit = -1;
        do
        {
            value /= 1024;
            unit++;
        } while (value >= 1024 && unit < units.Length - 1);
        return $"{value:0.#} {units[unit]}";
    }

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static long Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var n) ? n : 0;
}

internal sealed class StorageFileInfo
{
    public required string Filename { get; init; }
    public long Size { get; init; }
    public DateTime CreatedAt { get; init; }

    public string SizeLabel => VirtualMediaState.FormatBytes(Size);

    public static IReadOnlyList<StorageFileInfo> ParseList(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("files", out var files)
            || files.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<StorageFileInfo>();
        foreach (var file in files.EnumerateArray())
        {
            var name = file.TryGetProperty("filename", out var n) ? n.GetString() : null;
            if (string.IsNullOrEmpty(name) || name.EndsWith(".incomplete", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(new StorageFileInfo
            {
                Filename = name,
                Size = file.TryGetProperty("size", out var s) && s.TryGetInt64(out var size) ? size : 0,
                CreatedAt = file.TryGetProperty("createdAt", out var c) && c.TryGetDateTime(out var created)
                    ? created
                    : default,
            });
        }
        return list.OrderBy(f => f.Filename, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

internal sealed class StorageSpaceInfo
{
    public long BytesUsed { get; init; }
    public long BytesFree { get; init; }

    public static StorageSpaceInfo Parse(JsonElement element) => new()
    {
        BytesUsed = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("bytesUsed", out var used) && used.TryGetInt64(out var u) ? u : 0,
        BytesFree = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("bytesFree", out var free) && free.TryGetInt64(out var f) ? f : 0,
    };

    public string Describe() =>
        $"{VirtualMediaState.FormatBytes(BytesFree)} free of {VirtualMediaState.FormatBytes(BytesUsed + BytesFree)} on the JetKVM.";
}

internal sealed class StorageUploadStart
{
    public long AlreadyUploadedBytes { get; init; }
    public required string DataChannel { get; init; }

    public static StorageUploadStart Parse(JsonElement element)
    {
        var channel = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("dataChannel", out var ch)
            ? ch.GetString()
            : null;
        if (string.IsNullOrEmpty(channel))
            throw new InvalidOperationException("The device did not open an upload channel.");
        var already = element.TryGetProperty("alreadyUploadedBytes", out var bytes) && bytes.TryGetInt64(out var n) ? n : 0;
        return new StorageUploadStart { AlreadyUploadedBytes = already, DataChannel = channel };
    }
}

internal static class VirtualMediaNames
{
    public static string FirmwareMode(VirtualMediaMode mode) => mode == VirtualMediaMode.CdRom ? "CDROM" : "Disk";

    public static VirtualMediaMode DefaultMode(string filename) =>
        filename.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? VirtualMediaMode.CdRom : VirtualMediaMode.Disk;

    public static string Sanitize(string filename)
    {
        var name = Path.GetFileName(filename.Trim());
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException("That file name can't be stored on the JetKVM.");
        return name;
    }
}
