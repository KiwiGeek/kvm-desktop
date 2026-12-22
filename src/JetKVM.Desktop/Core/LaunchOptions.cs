namespace JetKVM.Desktop.Core;

/// <summary>
/// Command line:
///   JetKVM.exe                                  open the device list
///   JetKVM.exe &lt;name|ip&gt;                         connect to a device
///   JetKVM.exe --connect &lt;name|ip&gt; [--fullscreen] [--display &lt;n|primary|name&gt;]
///   JetKVM.exe jetkvm://&lt;name|ip&gt;[?fullscreen=1&amp;display=2]
/// </summary>
public sealed record LaunchOptions(string? Target, bool Fullscreen, bool ShowHelp, string? Error, string? Display = null)
{
    public const string UsageText =
        "Usage:\n" +
        "  JetKVM.exe                                   Open the device list\n" +
        "  JetKVM.exe <name|ip>                         Connect to a device\n" +
        "  JetKVM.exe --connect <name|ip> [--fullscreen] [--display <n>]\n" +
        "  JetKVM.exe jetkvm://<name|ip>[?fullscreen=1&display=2]\n\n" +
        "Options:\n" +
        "  -c, --connect <name|ip>   Device name, IP address or host name to connect to\n" +
        "  -f, --fullscreen          Start the session in full screen\n" +
        "  -d, --display <n>         Display to use: its number in Windows Settings,\n" +
        "                            \"primary\", or the monitor's name (e.g. \"DELL U2720Q\").\n" +
        "                            Overrides the device's saved choice.\n" +
        "  -h, --help                Show this help\n\n" +
        "Devices that aren't saved yet will ask for their password.";

    public static LaunchOptions Parse(IReadOnlyList<string> args)
    {
        string? target = null;
        var fullscreen = false;
        string? display = null;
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
                case "-d" or "--display" or "/display" or "--monitor" or "/monitor":
                    if (i + 1 >= args.Count) return new(null, false, true, "--display needs a display number, \"primary\" or a monitor name.");
                    display = args[++i].Trim();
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
            if (lower.StartsWith("--display=", StringComparison.Ordinal))
            {
                display = a["--display=".Length..].Trim();
                continue;
            }
            if (lower.StartsWith("jetkvm:", StringComparison.Ordinal))
            {
                var url = ParseUrl(a);
                target = url.Target;
                fullscreen |= url.Fullscreen;
                display = url.Display ?? display;
                continue;
            }
            if (a.StartsWith('-'))
                return new(null, false, true, $"Unknown option: {a}");
            target = a;
        }
        if (target != null && string.IsNullOrWhiteSpace(target))
            return new(null, false, true, "No device was given to connect to.");
        if (display is { Length: 0 }) display = null;
        return new(target, fullscreen, false, null, display);
    }

    /// <summary>jetkvm://Lab%20Server/?fullscreen=1&amp;display=2 → ("Lab Server", true, "2")</summary>
    public static (string? Target, bool Fullscreen, string? Display) ParseUrl(string url)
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
        string? display = null;
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]).ToLowerInvariant();
            var val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]).ToLowerInvariant() : "1";
            if (key is "fullscreen" or "fs") fullscreen = val is "1" or "true" or "yes" or "on";
            // Keep the case of monitor names as given.
            if (key is "display" or "monitor" && kv.Length > 1) display = Uri.UnescapeDataString(kv[1]).Trim() is { Length: > 0 } d ? d : null;
        }
        return (rest.Length == 0 ? null : rest, fullscreen, display);
    }

    public static string BuildUrl(string target, bool fullscreen = false, string? display = null)
    {
        var query = new List<string>();
        if (fullscreen) query.Add("fullscreen=1");
        if (!string.IsNullOrWhiteSpace(display)) query.Add("display=" + Uri.EscapeDataString(display.Trim()));
        return $"jetkvm://{Uri.EscapeDataString(target)}" + (query.Count > 0 ? "/?" + string.Join("&", query) : "");
    }
}
