using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace JetKVM.Desktop.Native;

internal enum GuestShellKind
{
    Unix,
    Windows,
}

internal sealed class GuestFileEntry
{
    public required string Name { get; init; }
    public bool IsDirectory { get; init; }
    public string DisplayName => IsDirectory ? Name + "/" : Name;
}

internal sealed class GuestShellInfo
{
    public required GuestShellKind Kind { get; init; }
    public required string Os { get; init; }
    public required string Home { get; init; }
    public string Downloads { get; init; } = "";
    public string StartPath => string.IsNullOrEmpty(Downloads) ? Home : Downloads;
}

/// <summary>
/// Helpers for pulling files back through an OS Services terminal.
/// Commands print markers that are not present as contiguous text in the command itself,
/// so PTY echo cannot be mistaken for the payload. Terminal contents are never logged.
/// </summary>
internal static class GuestFilePull
{
    public const string BeginMarker = "JKBEGIN";
    public const string EndMarker = "JKEND";
    public const string StatusPrefix = "JKSTAT:";
    public const int MaxFileBytes = 64 * 1024 * 1024;
    public const int MaxCaptureBytes = 96 * 1024 * 1024;

    private static readonly Regex Ansi = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string StripAnsi(string text) => Ansi.Replace(text, "");

    public static string NormalizeNewlines(string text) =>
        StripAnsi(text).Replace("\r\n", "\n").Replace('\r', '\n');

    public static bool TryExtractBlock(string raw, out string body, out int status, out int consumed)
    {
        body = "";
        status = 1;
        consumed = 0;
        var text = NormalizeNewlines(raw);
        var lines = text.Split('\n');
        var begin = -1;
        var end = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (begin < 0)
            {
                if (line == BeginMarker) begin = i;
                continue;
            }
            if (line == EndMarker)
            {
                end = i;
                break;
            }
        }
        if (begin < 0 || end < 0) return false;

        var payload = new List<string>();
        for (var i = begin + 1; i < end; i++)
        {
            var line = lines[i].TrimEnd();
            if (line.StartsWith(StatusPrefix, StringComparison.Ordinal)
                && int.TryParse(line[StatusPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                status = parsed;
                continue;
            }
            payload.Add(lines[i].TrimEnd('\r'));
        }
        body = string.Join("\n", payload).Trim('\n');

        var consumedText = string.Join("\n", lines.Take(end + 1));
        consumed = Math.Min(raw.Length, Encoding.UTF8.GetByteCount(consumedText));
        // Prefer a character index into the original buffer after newline normalisation would
        // change length. Callers pass the normalised capture and consume by character count.
        consumed = consumedText.Length;
        if (end + 1 < lines.Length) consumed += 1;
        return true;
    }

    public static byte[] DecodeBase64(string text)
    {
        var cleaned = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            cleaned.Append(c);
        }
        if (cleaned.Length == 0) return [];
        return Convert.FromBase64String(cleaned.ToString());
    }

    public static IReadOnlyList<GuestFileEntry> ParseListing(string body)
    {
        var entries = new List<GuestFileEntry>();
        foreach (var raw in NormalizeNewlines(body).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || line is "." or ".." or "./" or "../") continue;
            var directory = line.EndsWith('/');
            var name = directory ? line[..^1] : line;
            if (name.Length == 0 || name is "." or "..") continue;
            if (name.Contains('/') || name.Contains('\\')) continue;
            entries.Add(new GuestFileEntry { Name = name, IsDirectory = directory });
        }
        return entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static GuestShellInfo ParseHandshake(GuestShellKind kind, string body)
    {
        string os = kind == GuestShellKind.Windows ? "windows" : "";
        string home = "";
        string downloads = "";
        foreach (var raw in NormalizeNewlines(body).Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("OS:", StringComparison.Ordinal)) os = line[3..].Trim();
            else if (line.StartsWith("HOME:", StringComparison.Ordinal)) home = line[5..].Trim();
            else if (line.StartsWith("DL:", StringComparison.Ordinal)) downloads = line[3..].Trim();
        }
        if (string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("The target shell did not report a home folder.");
        return new GuestShellInfo
        {
            Kind = kind,
            Os = os,
            Home = home,
            Downloads = downloads,
        };
    }

    public static string QuoteUnix(string path) => "'" + path.Replace("'", "'\\''") + "'";

    public static string QuotePowerShell(string path) => "'" + path.Replace("'", "''") + "'";

    public static string Join(GuestShellKind kind, string directory, string name)
    {
        if (kind == GuestShellKind.Windows)
        {
            var root = directory.TrimEnd('\\', '/');
            return root + "\\" + name;
        }
        if (directory == "/") return "/" + name;
        return directory.TrimEnd('/') + "/" + name;
    }

    public static string Parent(GuestShellKind kind, string path)
    {
        if (kind == GuestShellKind.Windows)
        {
            var trimmed = path.TrimEnd('\\', '/');
            var slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
            if (slash <= 2 && trimmed.Length >= 2 && trimmed[1] == ':')
                return trimmed[..2] + "\\";
            return slash <= 0 ? trimmed : trimmed[..slash];
        }
        var unix = path.TrimEnd('/');
        if (unix.Length == 0 || unix == "/") return "/";
        var index = unix.LastIndexOf('/');
        return index <= 0 ? "/" : unix[..index];
    }

    public static string SafeLocalName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) || cleaned is "." or ".." ? "file" : cleaned;
    }

    public static string UniqueLocalPath(string directory, string name)
    {
        var safe = SafeLocalName(name);
        var path = System.IO.Path.Combine(directory, safe);
        if (!System.IO.File.Exists(path) && !System.IO.Directory.Exists(path)) return path;
        var stem = System.IO.Path.GetFileNameWithoutExtension(safe);
        var ext = System.IO.Path.GetExtension(safe);
        for (var i = 1; i < 1000; i++)
        {
            path = System.IO.Path.Combine(directory, $"{stem} ({i}){ext}");
            if (!System.IO.File.Exists(path) && !System.IO.Directory.Exists(path)) return path;
        }
        throw new InvalidOperationException("Could not choose a free file name on this PC.");
    }

    public static GuestShellKind PreferShell(string? guestOs)
    {
        if (string.Equals(guestOs, "windows", StringComparison.OrdinalIgnoreCase)
            || string.Equals(guestOs, "win", StringComparison.OrdinalIgnoreCase))
            return GuestShellKind.Windows;
        return GuestShellKind.Unix;
    }

    public static string HandshakeCommand(GuestShellKind kind) => kind == GuestShellKind.Windows
        ? "Write-Output ('JK'+'BEGIN'); Write-Output ('OS:Windows'); Write-Output ('HOME:' + $HOME); Write-Output ('PWD:' + (Get-Location).Path); $dl = Join-Path $HOME 'Downloads'; if (Test-Path -LiteralPath $dl) { Write-Output ('DL:' + $dl) }; Write-Output 'JKSTAT:0'; Write-Output ('JK'+'END')"
        : "printf '%s\\n' \"$(printf 'JK')BEGIN\"; printf 'OS:%s\\n' \"$(uname -s)\"; printf 'HOME:%s\\n' \"$HOME\"; printf 'PWD:%s\\n' \"$PWD\"; if [ -d \"$HOME/Downloads\" ]; then printf 'DL:%s\\n' \"$HOME/Downloads\"; fi; printf 'JKSTAT:0\\n'; printf '%s\\n' \"$(printf 'JK')END\"";

    public static string UnixQuietCommand() => "stty -echo 2>/dev/null; export CLICOLOR=0";

    public static string ListCommand(GuestShellKind kind, string path) => kind == GuestShellKind.Windows
        ? $"Write-Output ('JK'+'BEGIN'); $p={QuotePowerShell(path)}; if (Test-Path -LiteralPath $p -PathType Container) {{ Get-ChildItem -LiteralPath $p -Force | ForEach-Object {{ if ($_.PSIsContainer) {{ Write-Output ($_.Name + '/') }} else {{ Write-Output $_.Name }} }}; Write-Output 'JKSTAT:0' }} else {{ Write-Output 'JKSTAT:1' }}; Write-Output ('JK'+'END')"
        : $"printf '%s\\n' \"$(printf 'JK')BEGIN\"; if [ -d {QuoteUnix(path)} ]; then /bin/ls -1Ap {QuoteUnix(path)}; printf 'JKSTAT:0\\n'; else printf 'JKSTAT:1\\n'; fi; printf '%s\\n' \"$(printf 'JK')END\"";

    public static string SizeCommand(GuestShellKind kind, string path) => kind == GuestShellKind.Windows
        ? $"Write-Output ('JK'+'BEGIN'); $p={QuotePowerShell(path)}; if (Test-Path -LiteralPath $p -PathType Leaf) {{ Write-Output ((Get-Item -LiteralPath $p).Length); Write-Output 'JKSTAT:0' }} else {{ Write-Output 'JKSTAT:1' }}; Write-Output ('JK'+'END')"
        : $"printf '%s\\n' \"$(printf 'JK')BEGIN\"; if [ -f {QuoteUnix(path)} ]; then wc -c < {QuoteUnix(path)}; printf 'JKSTAT:0\\n'; else printf 'JKSTAT:1\\n'; fi; printf '%s\\n' \"$(printf 'JK')END\"";

    public static string ReadCommand(GuestShellKind kind, string path) => kind == GuestShellKind.Windows
        ? $"Write-Output ('JK'+'BEGIN'); $p={QuotePowerShell(path)}; if (Test-Path -LiteralPath $p -PathType Leaf) {{ [Convert]::ToBase64String([IO.File]::ReadAllBytes($p), 'InsertLineBreaks'); Write-Output 'JKSTAT:0' }} else {{ Write-Output 'JKSTAT:1' }}; Write-Output ('JK'+'END')"
        : $"printf '%s\\n' \"$(printf 'JK')BEGIN\"; if [ -f {QuoteUnix(path)} ] && [ -r {QuoteUnix(path)} ]; then base64 < {QuoteUnix(path)}; printf '\\nJKSTAT:0\\n'; else printf 'JKSTAT:1\\n'; fi; printf '%s\\n' \"$(printf 'JK')END\"";

    public static long ParseSize(string body)
    {
        var text = NormalizeNewlines(body).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) || size < 0)
            throw new InvalidOperationException("The target did not report a file size.");
        return size;
    }
}
