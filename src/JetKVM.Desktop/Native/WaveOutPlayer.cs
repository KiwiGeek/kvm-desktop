using System.Runtime.InteropServices;
using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Native;

/// <summary>Streams 16-bit mono PCM to the default Windows playback device.</summary>
internal sealed class WaveOutPlayer : IDisposable
{
    private const int BufferCount = 8;
    private const int MaxQueuedMs = 160;
    private const int WhdrDone = 0x00000001;
    private const int CallbackNull = 0;
    private const int WaveMapper = -1;
    private const int WaveFormatPcm = 1;

    private readonly object _gate = new();
    private readonly List<short> _pending = [];
    private BufferSlot[]? _slots;
    private Thread? _pump;
    private IntPtr _waveOut;
    private int _sampleRate;
    private bool _disposed;

    public void Write(ReadOnlySpan<short> pcm, int sampleRate)
    {
        if (pcm.Length == 0 || sampleRate <= 0) return;
        lock (_gate)
        {
            if (_disposed) return;
            if (!EnsureOpen_NoLock(sampleRate)) return;
            var maxSamples = Math.Max(sampleRate * MaxQueuedMs / 1000, pcm.Length);
            if (_pending.Count + pcm.Length > maxSamples)
            {
                var drop = _pending.Count + pcm.Length - maxSamples;
                if (drop > 0 && drop < _pending.Count) _pending.RemoveRange(0, drop);
                else _pending.Clear();
            }
            foreach (var sample in pcm) _pending.Add(sample);
            FillFreeBuffers_NoLock();
        }
    }

    public void Stop()
    {
        lock (_gate) Close_NoLock();
    }

    public void Dispose()
    {
        Thread? pump;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Close_NoLock();
            pump = _pump;
            _pump = null;
        }
        pump?.Join(500);
    }

    private bool EnsureOpen_NoLock(int sampleRate)
    {
        if (_waveOut != IntPtr.Zero && _sampleRate == sampleRate) return true;
        Close_NoLock();
        var format = new WaveFormatEx
        {
            wFormatTag = WaveFormatPcm,
            nChannels = 1,
            nSamplesPerSec = sampleRate,
            wBitsPerSample = 16,
            nBlockAlign = 2,
            nAvgBytesPerSec = sampleRate * 2,
            cbSize = 0,
        };
        var result = waveOutOpen(out _waveOut, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, CallbackNull);
        if (result != 0 || _waveOut == IntPtr.Zero)
        {
            _waveOut = IntPtr.Zero;
            Log.Info($"Windows audio output open failed rate={sampleRate} code={result}");
            return false;
        }
        Log.Info($"Windows audio output open rate={sampleRate}");
        _sampleRate = sampleRate;
        var samplesPerBuffer = Math.Max(sampleRate / 50, 80); // 20 ms
        _slots = new BufferSlot[BufferCount];
        for (var i = 0; i < BufferCount; i++)
        {
            var slot = new BufferSlot(samplesPerBuffer);
            _slots[i] = slot;
            waveOutPrepareHeader(_waveOut, slot.HeaderPtr, Marshal.SizeOf<WaveHdr>());
            slot.Prepared = true;
            slot.SetDone();
        }
        _pump ??= new Thread(PumpLoop) { IsBackground = true, Name = "JetKVM audio" };
        if (!_pump.IsAlive) _pump.Start();
        return true;
    }

    private void PumpLoop()
    {
        while (true)
        {
            lock (_gate)
            {
                if (_disposed) return;
                FillFreeBuffers_NoLock();
            }
            Thread.Sleep(5);
        }
    }

    private void FillFreeBuffers_NoLock()
    {
        if (_slots == null || _waveOut == IntPtr.Zero) return;
        foreach (var slot in _slots)
        {
            if (!slot.IsDone || _pending.Count == 0) continue;
            var take = Math.Min(slot.SampleCapacity, _pending.Count);
            slot.CopyFrom(_pending, take);
            _pending.RemoveRange(0, take);
            slot.ClearDone();
            waveOutWrite(_waveOut, slot.HeaderPtr, Marshal.SizeOf<WaveHdr>());
        }
    }

    private void Close_NoLock()
    {
        _pending.Clear();
        if (_waveOut != IntPtr.Zero)
        {
            waveOutReset(_waveOut);
            if (_slots != null)
            {
                foreach (var slot in _slots)
                {
                    if (slot.Prepared)
                        waveOutUnprepareHeader(_waveOut, slot.HeaderPtr, Marshal.SizeOf<WaveHdr>());
                    slot.Dispose();
                }
            }
            waveOutClose(_waveOut);
            _waveOut = IntPtr.Zero;
        }
        else if (_slots != null)
        {
            foreach (var slot in _slots) slot.Dispose();
        }
        _slots = null;
        _sampleRate = 0;
    }

    private sealed class BufferSlot : IDisposable
    {
        private readonly short[] _samples;
        private readonly GCHandle _sampleHandle;
        private readonly GCHandle _headerHandle;
        private WaveHdr _header;

        public BufferSlot(int sampleCapacity)
        {
            SampleCapacity = sampleCapacity;
            _samples = new short[sampleCapacity];
            _sampleHandle = GCHandle.Alloc(_samples, GCHandleType.Pinned);
            _header = new WaveHdr
            {
                lpData = _sampleHandle.AddrOfPinnedObject(),
                dwBufferLength = sampleCapacity * 2,
                dwFlags = WhdrDone,
            };
            _headerHandle = GCHandle.Alloc(_header, GCHandleType.Pinned);
            Marshal.StructureToPtr(_header, HeaderPtr, false);
        }

        public int SampleCapacity { get; }
        public bool Prepared { get; set; }
        public IntPtr HeaderPtr => _headerHandle.AddrOfPinnedObject();
        public bool IsDone => (ReadHeader().dwFlags & WhdrDone) != 0;

        public void SetDone()
        {
            var header = ReadHeader();
            header.dwFlags |= WhdrDone;
            Marshal.StructureToPtr(header, HeaderPtr, false);
        }

        public void ClearDone()
        {
            var header = ReadHeader();
            header.dwFlags &= ~WhdrDone;
            Marshal.StructureToPtr(header, HeaderPtr, false);
        }

        public void CopyFrom(List<short> source, int count)
        {
            for (var i = 0; i < count; i++) _samples[i] = source[i];
            if (count < _samples.Length) Array.Clear(_samples, count, _samples.Length - count);
            var header = ReadHeader();
            header.dwBufferLength = count * 2;
            Marshal.StructureToPtr(header, HeaderPtr, false);
        }

        public void Dispose()
        {
            if (_headerHandle.IsAllocated) _headerHandle.Free();
            if (_sampleHandle.IsAllocated) _sampleHandle.Free();
        }

        private WaveHdr ReadHeader() => Marshal.PtrToStructure<WaveHdr>(HeaderPtr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public short wFormatTag;
        public short nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public short nBlockAlign;
        public short wBitsPerSample;
        public short cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr lpData;
        public int dwBufferLength;
        public int dwBytesRecorded;
        public IntPtr dwUser;
        public int dwFlags;
        public int dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr hWaveOut, int uDeviceID, ref WaveFormatEx lpFormat, IntPtr dwCallback, IntPtr dwInstance, int dwFlags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hWaveOut);
}
