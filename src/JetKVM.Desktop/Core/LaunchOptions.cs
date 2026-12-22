namespace JetKVM.Desktop.Core;

/// <summary>
/// Command line:
///   JetKVM.exe                                  open the device list
///   JetKVM.exe &lt;name|ip&gt;                         connect to a device
///   JetKVM.exe --connect &lt;name|ip&gt; [--fullscreen]
///   JetKVM.exe jetkvm://&lt;name|ip&gt;[?fullscreen=1]
/// </summary>
public sealed record LaunchOptions(string? Target, bool Fullscreen, bool ShowHelp, string? Error)
{
    public const string UsageText =
        "Usage:\n" +
        "  JetKVM.exe                                   Open the device list\n" +
        "  JetKVM.exe <name|ip>                         Connect to a device\n" +
        "  JetKVM.exe --connect <name|ip> [--fullscreen]\n" +
        "  JetKVM.exe jetkvm://<name|ip>[?fullscreen=1]\n\n" +
        "Options:\n" +
        "  -c, --connect <name|ip>   Device name, IP address or host name to connect to\n" +
        "  -f, --fullscreen          Start the session in full screen\n" +
        "  -h, --help                Show this help\n\n" +
        "Devices that aren't saved yet will ask for their password.";

    public static LaunchOptions Parse(IReadOnlyList<string> args)
    {
        string? target = null;
        var fullscreen = false;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i].Trim();
            if (a.Length == 0) continue;
            var lower = a.ToLowerInvariant();
            switch (lower)
            {
                case "-h" or "--help" or "/?" or "-?":
                    return new(null, false, true, null);
                case "-f" or "--fullscreen" or "/fullscreen":
                    fullscreen = true;
                    continue;
                case "-c" or "--connect" or "/connect":
                    if (i + 1 >= args.Count) return new(null, false, true, "--connect needs a device name or IP address.");
                    target = args[++i].Trim();
                    continue;
            }
            if (lower.StartsWith("--connect=", StringComparison.Ordinal))
            {
                target = a["--connect=".Length..];
                continue;
            }
            if (lower.StartsWith("jetkvm:", StringComparison.Ordinal))
            {
                var (t, fs) = ParseUrl(a);
                target = t;
                fullscreen |= fs;
                continue;
            }
            if (a.StartsWith('-'))
                return new(null, false, true, $"Unknown option: {a}");
            target = a;
        }
        if (target != null && string.IsNullOrWhiteSpace(target))
            return new(null, false, true, "No device was given to connect to.");
        return new(target, fullscreen, false, null);
    }

    /// <summary>jetkvm://Lab%20Server/?fullscreen=1 → ("Lab Server", true)</summary>
    public static (string? Target, bool Fullscreen) ParseUrl(string url)
    {
        var rest = url["jetkvm:".Length..].TrimStart('/');
        string query = "";
        var q = rest.IndexOf('?');
        if (q >= 0)
        {
            query = rest[(q + 1)..];
            rest = rest[..q];
        }
        rest = Uri.UnescapeDataString(rest.Trim('/'));
        var fullscreen = false;
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]).ToLowerInvariant();
            var val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]).ToLowerInvariant() : "1";
            if (key is "fullscreen" or "fs") fullscreen = val is "1" or "true" or "yes" or "on";
        }
        return (rest.Length == 0 ? null : rest, fullscreen);
    }

    public static string BuildUrl(string target, bool fullscreen = false) =>
        $"jetkvm://{Uri.EscapeDataString(target)}{(fullscreen ? "/?fullscreen=1" : "")}";
}
