using System.Text;
using System.Text.RegularExpressions;

namespace JetKVM.Desktop.Native;

/// <summary>
/// Client side of the JetKVM "guest-terminal" data channel.
/// Binary messages are keystrokes, a text JSON size resizes, and a text
/// "\r\n[reason]\r\n" line is the close reason. Terminal contents are never logged.
/// </summary>
internal static class GuestTerminal
{
    public const string ChannelLabel = "guest-terminal";
    public const int InputChunk = 16 * 1024;

    private static readonly Regex CloseLine = new(@"^\r\n\[(.*)\]\r\n$", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    public static string ResizeJson(int rows, int cols) =>
        $"{{\"rows\":{Math.Clamp(rows, 1, 512)},\"cols\":{Math.Clamp(cols, 1, 512)}}}";

    public static string? CloseReason(string text)
    {
        var match = CloseLine.Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static IEnumerable<byte[]> ChunkInput(byte[] data)
    {
        for (var offset = 0; offset < data.Length; offset += InputChunk)
        {
            var count = Math.Min(InputChunk, data.Length - offset);
            var chunk = new byte[count];
            Buffer.BlockCopy(data, offset, chunk, 0, count);
            yield return chunk;
        }
    }

    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
