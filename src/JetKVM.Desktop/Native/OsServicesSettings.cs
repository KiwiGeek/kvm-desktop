using System.Text.Json;

namespace JetKVM.Desktop.Native;

/// <summary>OS Services settings stored on the JetKVM. Field names match the firmware JSON.</summary>
internal sealed class OsServicesSettings
{
    public bool Enabled { get; init; }
    public bool TerminalEnabled { get; init; }
    public bool FilesEnabled { get; init; }
    public bool VideoEnabled { get; init; }
    public bool ClipboardEnabled { get; init; }
    public bool AccessibilityEnabled { get; init; }

    public static OsServicesSettings Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The device returned no OS Services settings.");
        return new OsServicesSettings
        {
            Enabled = Flag(element, "enabled"),
            TerminalEnabled = Flag(element, "terminal_enabled"),
            FilesEnabled = Flag(element, "files_enabled"),
            VideoEnabled = Flag(element, "video_enabled"),
            ClipboardEnabled = Flag(element, "clipboard_enabled"),
            AccessibilityEnabled = Flag(element, "accessibility_enabled"),
        };
    }

    public OsServicesSettings With(string field, bool value) => field switch
    {
        "enabled" => Copy(enabled: value),
        "terminal_enabled" => Copy(terminal: value),
        "files_enabled" => Copy(files: value),
        "video_enabled" => Copy(video: value),
        "clipboard_enabled" => Copy(clipboard: value),
        "accessibility_enabled" => Copy(accessibility: value),
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown OS Services setting."),
    };

    private OsServicesSettings Copy(
        bool? enabled = null,
        bool? terminal = null,
        bool? files = null,
        bool? video = null,
        bool? clipboard = null,
        bool? accessibility = null) => new()
    {
        Enabled = enabled ?? Enabled,
        TerminalEnabled = terminal ?? TerminalEnabled,
        FilesEnabled = files ?? FilesEnabled,
        VideoEnabled = video ?? VideoEnabled,
        ClipboardEnabled = clipboard ?? ClipboardEnabled,
        AccessibilityEnabled = accessibility ?? AccessibilityEnabled,
    };

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

/// <summary>Live OS Services status from getVideoState / videoInputState.</summary>
internal sealed class OsServicesStatus
{
    public bool Enabled { get; init; }
    public bool Connected { get; init; }
    public bool ApprovalPending { get; init; }
    public bool Clipboard { get; init; }
    public bool Video { get; init; }
    public string Os { get; init; } = "";

    public static OsServicesStatus? Parse(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object) return null;
        if (!state.TryGetProperty("osServices", out var os) || os.ValueKind != JsonValueKind.Object)
            return null;
        return new OsServicesStatus
        {
            Enabled = Flag(os, "enabled"),
            Connected = Flag(os, "connected"),
            ApprovalPending = Flag(os, "approvalPending"),
            Clipboard = Flag(os, "clipboard"),
            Video = Flag(os, "video"),
            Os = os.TryGetProperty("os", out var name) ? name.GetString() ?? "" : "",
        };
    }

    public string Describe()
    {
        if (!Enabled) return "OS Services is off on this JetKVM.";
        if (ApprovalPending) return "The target is waiting for this JetKVM to be allowed.";
        if (!Connected) return "OS Services is on, but the target app is not connected.";
        var os = string.IsNullOrEmpty(Os) ? "" : $" ({Os})";
        return Clipboard
            ? $"OS Services is connected{os}. Clipboard sharing is available."
            : $"OS Services is connected{os}. Clipboard sharing is off or unavailable.";
    }

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
