namespace JetKVM.Desktop.Native;

internal static class AnnexB
{
    public static byte[] EnsureStartCodes(byte[] frame)
    {
        if (frame.Length >= 3 && frame[0] == 0 && frame[1] == 0 && (frame[2] == 1 || (frame.Length >= 4 && frame[2] == 0 && frame[3] == 1)))
            return frame;
        var copy = new byte[frame.Length + 4];
        copy[3] = 1;
        Buffer.BlockCopy(frame, 0, copy, 4, frame.Length);
        return copy;
    }

    public static bool LooksLikeKeyframe(VideoCodec codec, byte[] frame)
    {
        for (var i = 0; i + 4 < frame.Length; i++)
        {
            int nal;
            if (frame[i] == 0 && frame[i + 1] == 0 && frame[i + 2] == 1)
                nal = i + 3;
            else if (frame[i] == 0 && frame[i + 1] == 0 && frame[i + 2] == 0 && frame[i + 3] == 1)
                nal = i + 4;
            else
                continue;
            if (nal >= frame.Length) break;
            if (codec == VideoCodec.H264)
            {
                var type = frame[nal] & 0x1F;
                if (type is 5 or 7 or 8) return true;
            }
            else
            {
                var type = (frame[nal] >> 1) & 0x3F;
                if (type is 19 or 20 or 21 or 32 or 33 or 34) return true;
            }
        }
        return false;
    }
}
