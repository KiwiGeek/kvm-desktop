using JetKVM.Desktop.Core;
using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;

namespace JetKVM.Desktop.Native;

/// <summary>Decodes JetKVM HDMI audio (G.722 or PCMU) and plays it on this PC.</summary>
internal sealed class HdmiAudioPlayer : IDisposable
{
    private readonly object _gate = new();
    private readonly AudioEncoder _decoder = new();
    private readonly WaveOutPlayer _player = new();
    private bool _enabled = true;
    private bool _loggedFirst;
    private bool _disposed;
    private string _codec = "";

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set
        {
            lock (_gate)
            {
                _enabled = value;
                if (!value) _player.Stop();
            }
        }
    }

    public string Codec => _codec;

    public void Play(EncodedAudioFrame frame)
    {
        var encoded = frame.EncodedAudio;
        if (encoded == null || encoded.Length == 0) return;
        lock (_gate)
        {
            if (_disposed || !_enabled) return;
            try
            {
                var pcm = _decoder.DecodeAudio(encoded, frame.AudioFormat);
                if (pcm == null || pcm.Length == 0) return;
                var rate = PlaybackRate(frame.AudioFormat);
                _codec = string.IsNullOrEmpty(frame.AudioFormat.FormatName)
                    ? frame.AudioFormat.Codec.ToString()
                    : frame.AudioFormat.FormatName;
                if (!_loggedFirst)
                {
                    _loggedFirst = true;
                    Log.Info($"HDMI audio playing codec={_codec} rate={rate} samples={pcm.Length}");
                }
                _player.Write(pcm, rate);
            }
            catch (Exception ex)
            {
                Log.Error("HDMI audio decode failed", ex);
            }
        }
    }

    internal static int PlaybackRate(AudioFormat format)
    {
        if (format.Codec == AudioCodecsEnum.G722)
            return format.ClockRate >= 16000 ? format.ClockRate : 16000;
        return format.ClockRate > 0 ? format.ClockRate : 8000;
    }

    public void Reset()
    {
        lock (_gate)
        {
            _loggedFirst = false;
            _codec = "";
            _player.Stop();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _player.Dispose();
            _decoder.Dispose();
        }
    }
}
