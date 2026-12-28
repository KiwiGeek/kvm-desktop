using System.Runtime.CompilerServices;

namespace JetKVM.Desktop.Native;

internal static class Nv12Convert
{
    public static void ToBgra(ReadOnlySpan<byte> nv12, int width, int height, int stride, Span<byte> bgra)
    {
        unsafe
        {
            fixed (byte* src = nv12)
            fixed (byte* dst = bgra)
                ToBgra(src, nv12.Length, width, height, stride, dst);
        }
    }

    public static unsafe void ToBgra(byte* nv12, int nv12Length, int width, int height, int stride, byte* bgra)
    {
        var needed = stride * height * 3 / 2;
        if (width <= 0 || height <= 0 || nv12Length < needed) return;
        var uvPlane = nv12 + stride * height;
        for (var y = 0; y < height; y++)
        {
            var yRow = nv12 + y * stride;
            var uvRow = uvPlane + (y / 2) * stride;
            var dst = bgra + y * width * 4;
            var x = 0;
            for (; x + 1 < width; x += 2)
            {
                var u = uvRow[x] - 128;
                var v = uvRow[x + 1] - 128;
                WritePixel(yRow[x], u, v, dst + x * 4);
                WritePixel(yRow[x + 1], u, v, dst + (x + 1) * 4);
            }
            if (x < width)
                WritePixel(yRow[x], uvRow[x] - 128, uvRow[x + 1] - 128, dst + x * 4);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void WritePixel(int y, int u, int v, byte* dst)
    {
        var c = y - 16;
        dst[0] = Clamp((298 * c + 516 * u + 128) >> 8);
        dst[1] = Clamp((298 * c - 100 * u - 208 * v + 128) >> 8);
        dst[2] = Clamp((298 * c + 409 * v + 128) >> 8);
        dst[3] = 255;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
