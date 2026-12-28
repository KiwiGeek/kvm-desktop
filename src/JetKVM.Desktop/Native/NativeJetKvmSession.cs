using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using JetKVM.Desktop.Core;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace JetKVM.Desktop.Native;

internal sealed class NativeSessionStatus
{
    public string Kind { get; init; } = "busy";
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
}

/// <summary>
/// Native WebRTC session to a JetKVM: login cookie, signaling WebSocket, H.265/H.264 video,
/// HDMI audio, HID data channels. If H.265 is offered but never decodes, reconnects with H.264 only.
/// </summary>
internal sealed class NativeJetKvmSession : IDisposable
{
    private readonly Device _device;
    private readonly object _gate = new();
    private readonly MfVideoDecoder _decoder = new();
    private readonly HdmiAudioPlayer _audio = new();
    private readonly ConcurrentQueue<(byte[] Frame, VideoFormat Format)> _encoded = new();
    private readonly AutoResetEvent _frameSignal = new(false);
    private readonly List<RTCIceCandidateInit> _heldRemoteIce = [];
    private Thread? _decodeThread;
    private ClientWebSocket? _ws;
    private RTCPeerConnection? _pc;
    private RTCDataChannel? _hid;
    private RTCDataChannel? _hidOrdered;
    private RTCDataChannel? _rpcChannel;
    private GuestTerminalLink? _guestTerminal;
    private SerialConsoleLink? _serialConsole;
    private JetRpc? _rpc;
    private CookieContainer? _authCookies;
    private CancellationTokenSource? _cts;
    private Timer? _keepAlive;
    private bool _hidReady;
    private byte _macroRun;
    private byte _macroStarted;
    private TaskCompletionSource<bool>? _macroDone;
    private readonly SemaphoreSlim _guestOp = new(1, 1);
    private bool _lastCopyTruncated;
    private bool _forceH264;
    private bool _h265Tried;
    private bool _gotFrame;
    private bool _loggedVirtualMedia;
    private bool _disposed;
    private bool _remoteSet;
    private DateTime _connectedAt;
    private int _frames;
    private int _encodedFrames;
    private int _decodeMisses;
    private int _audioFrames;
    private byte _buttons;
    private int _lastX = 16384;
    private int _lastY = 16384;
    private readonly HashSet<byte> _keysDown = [];

    public NativeJetKvmSession(Device device) => _device = device;

    public event Action<NativeSessionStatus>? StatusChanged;
    public event Action<DecodedPicture, string>? FrameReady;
    public event Action? NeedPassword;
    public event Action? GuestServicesChanged;
    public event Action? OsServicesChanged;
    public event Action<byte[]>? GuestTerminalOutput;
    public event Action<string>? GuestTerminalClosed;
    public event Action<byte[]>? SerialConsoleOutput;
    public event Action<string>? SerialConsoleClosed;
    public event Action? KeyboardLedChanged;
    public event Action? MouseModeChanged;
    public string CodecLabel { get; private set; } = "";
    public bool GuestClipboardRead { get; private set; }
    public bool GuestClipboardWrite { get; private set; }
    public bool GuestClipboardPrimary { get; private set; }
    public string GuestOs { get; private set; } = "";
    public bool GuestFileReceive { get; private set; }
    public OsServicesStatus? OsServices { get; private set; }
    public OsServicesSettings? OsServicesSettings { get; private set; }
    public bool HasOsServices =>
        OsServices?.Connected == true || GuestClipboardRead || GuestClipboardWrite || GuestFileReceive;
    public bool LastCopyTruncated => _lastCopyTruncated;
    public bool? DeviceAudioEnabled { get; private set; }
    public KeyboardLedState? KeyboardLeds { get; private set; }
    public bool RelativeMouse { get; private set; }
    public UsbMouseDevices? UsbMice { get; private set; }
    public Uri DeviceBaseUri => _device.BaseUri;
    public string AudioCodec => _audio.Codec;

    public async Task StartAsync(string? typedPassword = null)
    {
        StopCore();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StartDecodeThread(ct);
        try
        {
            Raise("busy", "Connecting…", $"Signing in to {_device.Host}");
            var baseUri = _device.BaseUri;
            var status = await JetKvmApi.GetStatusAsync(baseUri, ct).ConfigureAwait(false);
            if (status == null)
            {
                Raise("error", "Can't reach the device", $"Nothing answered at {baseUri.Authority}.");
                return;
            }

            CookieContainer cookies = new();
            if (status.IsSetup)
            {
                var password = typedPassword ?? _device.GetPassword();
                if (password == null)
                {
                    NeedPassword?.Invoke();
                    return;
                }
                var login = await JetKvmApi.LoginAsync(baseUri, password, ct).ConfigureAwait(false);
                if (!login.Success)
                {
                    var bad = login.Error?.Contains("password", StringComparison.OrdinalIgnoreCase) == true;
                    if (bad) NeedPassword?.Invoke();
                    Raise(bad ? "password" : "error", "Sign-in failed", login.Error ?? "Unknown error");
                    return;
                }
                foreach (var c in login.Cookies) cookies.Add(baseUri, c);
            }
            _authCookies = cookies;

            var offerH265 = !_forceH264 && VideoCodecChoice.OfferH265;
            _h265Tried = offerH265;
            CodecLabel = offerH265 ? "H.265" : "H.264";
            Raise("busy", "Connecting…", VideoCodecChoice.DescribeOffer() + ( _forceH264 ? " · using H.264 fallback" : ""));

            await OpenSignalingAsync(baseUri, cookies, offerH265, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Native session failed", ex);
            Raise("error", "Couldn't connect", ex.Message);
        }
    }

    public void SendCtrlAltDel()
    {
        SendKey("ControlLeft", press: true);
        SendKey("AltLeft", press: true);
        SendKey("Delete", press: true);
        SendKey("Delete", press: false);
        SendKey("AltLeft", press: false);
        SendKey("ControlLeft", press: false);
    }

    public void SendKey(string code, bool press)
    {
        if (HidProtocol.Modifiers.TryGetValue(code, out var mod))
        {
            // Modifiers travel as their own HID usages in keypress reports (0xE0–0xE7).
            var hid = code switch
            {
                "ControlLeft" => (byte)0xE0,
                "ShiftLeft" => (byte)0xE1,
                "AltLeft" => (byte)0xE2,
                "MetaLeft" => (byte)0xE3,
                "ControlRight" => (byte)0xE4,
                "ShiftRight" => (byte)0xE5,
                "AltRight" => (byte)0xE6,
                "MetaRight" => (byte)0xE7,
                _ => mod,
            };
            SendHid(HidProtocol.Keypress(hid, press), reliable: true);
        }
        else if (HidProtocol.Keys.TryGetValue(code, out var hid))
        {
            SendHid(HidProtocol.Keypress(hid, press), reliable: true);
            lock (_gate)
            {
                if (press) _keysDown.Add(hid);
                else _keysDown.Remove(hid);
            }
        }
    }

    public void SendPointer(int x, int y, byte buttons)
    {
        var changed = buttons != _buttons;
        _buttons = buttons;
        _lastX = x;
        _lastY = y;
        SendHid(HidProtocol.Pointer(x, y, buttons), reliable: changed);
    }

    public void SendWheel(int deltaY, int deltaX)
    {
        static int Steps(int delta) => Math.Abs(delta) >= 100 ? delta / 120 : Math.Sign(delta);
        var y = (sbyte)Math.Clamp(-Steps(deltaY), -127, 127);
        var x = (sbyte)Math.Clamp(Steps(deltaX), -127, 127);
        if (y == 0 && x == 0) return;
        SendHid(HidProtocol.Wheel(y, x), reliable: true);
    }

    public void SendRelativeMouse(int dx, int dy, byte buttons)
    {
        _buttons = buttons;
        foreach (var step in HidProtocol.RelativeSteps(dx, dy))
            SendHid(HidProtocol.Mouse(step.Dx, step.Dy, buttons), reliable: true);
    }

    public void ReleaseButtons()
    {
        if (RelativeMouse) SendRelativeMouse(0, 0, 0);
        else SendPointer(_lastX, _lastY, 0);
    }

    public async Task<string> PasteAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text)) return "empty";
        if (!await _guestOp.WaitAsync(0, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Another clipboard or file transfer is already running.");
        try
        {
            await WaitForHidAsync(ct).ConfigureAwait(false);
            if (_rpc?.IsOpen == true && FitsGuestClipboard(text))
            {
                try
                {
                    var result = await _rpc.CallAsync("guestClipboardSet", new { text }, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    var status = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("status", out var s) ? s.GetString() : null;
                    if (status == "ok")
                    {
                        ResetKeyboard();
                        await Task.Delay(40, ct).ConfigureAwait(false);
                        await SendPasteShortcutAsync(ct).ConfigureAwait(false);
                        return "guest";
                    }
                    if (status is "denied" or "failed" or "empty")
                        return status!;
                }
                catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    Log.Info("Guest clipboard paste unavailable; typing instead");
                }
            }
            await TypeTextAsync(text, paste: true, ct).ConfigureAwait(false);
            return "typed";
        }
        finally
        {
            _guestOp.Release();
        }
    }

    public async Task<string?> CopyAsync(CancellationToken ct = default)
    {
        _lastCopyTruncated = false;
        if (_rpc?.IsOpen != true || !GuestClipboardRead)
            throw new InvalidOperationException("Copying from the target needs the JetKVM OS Services app running on the target computer.");
        if (!await _guestOp.WaitAsync(0, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Another clipboard or file transfer is already running.");
        try
        {
            await WaitForHidAsync(ct).ConfigureAwait(false);
            ResetKeyboard();
            await Task.Delay(40, ct).ConfigureAwait(false);
            await SendCopyShortcutAsync(ct).ConfigureAwait(false);
            await Task.Delay(250, ct).ConfigureAwait(false);
            var result = await _rpc.CallAsync("guestClipboardGet", new { }, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            var status = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("status", out var s) ? s.GetString() : null;
            if (status == "empty") return "";
            if (status != "ok")
                throw new InvalidOperationException(status == "denied" ? "The target refused to share its clipboard." : "The target did not return clipboard text.");
            _lastCopyTruncated = result.TryGetProperty("truncated", out var trunc) && trunc.ValueKind == JsonValueKind.True;
            return result.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "";
        }
        finally
        {
            _guestOp.Release();
        }
    }

    public async Task SendFilesAsync(IReadOnlyList<string> paths, IProgress<string>? progress, CancellationToken ct = default)
    {
        if (_rpc?.IsOpen != true || _pc == null)
            throw new InvalidOperationException("The session is not connected.");
        if (!GuestFileReceive)
            throw new InvalidOperationException("The target isn't accepting files. File transfer needs the JetKVM OS Services app on the target with file transfer turned on.");

        var files = new List<FileInfo>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
                throw new InvalidOperationException("Folders can't be sent. Drop the files inside the folder instead.");
            var info = new FileInfo(path);
            if (!info.Exists) continue;
            if (!HidProtocol.IsGuestFileName(info.Name))
                throw new InvalidOperationException($"The target can't receive a file named {info.Name}.");
            files.Add(info);
        }
        if (files.Count == 0) throw new InvalidOperationException("No files to send.");
        if (files.Count > 256) throw new InvalidOperationException("A drop can include at most 256 files.");
        if (!await _guestOp.WaitAsync(0, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Another clipboard or file transfer is already running.");

        RTCDataChannel? channel = null;
        try
        {
            var drop = new
            {
                files = files.Select(f => new { name = f.Name, size = f.Length }).ToArray(),
            };
            var result = await _rpc.CallAsync("guestFileDrop", new { drop }, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            var channelName = result.GetProperty("channel").GetString() ?? throw new InvalidOperationException("The device did not open a file channel.");
            var transfers = result.GetProperty("transfers").EnumerateArray().Select(t => t.GetUInt32()).ToArray();
            if (transfers.Length != files.Count)
                throw new InvalidOperationException("The device returned a different number of file transfers.");

            channel = await _pc.createDataChannel(channelName, null).ConfigureAwait(false);
            var credit = new ConcurrentDictionary<uint, long>();
            var creditPulse = new ConcurrentDictionary<uint, TaskCompletionSource>();
            var done = new ConcurrentDictionary<uint, TaskCompletionSource<string>>();
            foreach (var id in transfers)
            {
                credit[id] = 0;
                creditPulse[id] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                done[id] = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (channel.readyState == RTCDataChannelState.open) opened.TrySetResult();
            channel.onopen += () => opened.TrySetResult();
            channel.onmessage += (_, _, data) =>
            {
                if (data.Length == 0 || data[0] != (byte)'{') return;
                try
                {
                    using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(data));
                    var root = doc.RootElement;
                    var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                    var transfer = root.TryGetProperty("transfer", out var tr) ? tr.GetUInt32() : 0u;
                    if (type == "credit" && root.TryGetProperty("bytes", out var bytes))
                    {
                        credit.AddOrUpdate(transfer, bytes.GetInt64(), (_, current) => current + bytes.GetInt64());
                        if (creditPulse.TryGetValue(transfer, out var pulse))
                            pulse.TrySetResult();
                    }
                    else if (type == "done" && done.TryGetValue(transfer, out var waiter))
                    {
                        var status = root.TryGetProperty("status", out var st) ? st.GetString() ?? "failed" : "failed";
                        waiter.TrySetResult(status);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("File channel message failed", ex);
                }
            };
            channel.onclose += () =>
            {
                foreach (var waiter in done.Values)
                    waiter.TrySetCanceled(ct);
                foreach (var pulse in creditPulse.Values)
                    pulse.TrySetCanceled(ct);
            };

            using var openCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            openCts.CancelAfter(TimeSpan.FromSeconds(10));
            await opened.Task.WaitAsync(openCts.Token).ConfigureAwait(false);

            for (var i = 0; i < files.Count; i++)
            {
                var file = files[i];
                var transfer = transfers[i];
                progress?.Report(files.Count == 1 ? $"Sending {file.Name}…" : $"Sending {file.Name} ({i + 1}/{files.Count})…");
                await SendOneFileAsync(channel, file, transfer, credit, creditPulse, done[transfer], ct).ConfigureAwait(false);
                var status = await done[transfer].Task.WaitAsync(TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
                if (status != "ok")
                    throw new InvalidOperationException($"The target did not accept {file.Name} ({status}).");
            }
        }
        finally
        {
            if (channel != null)
            {
                try { channel.close(); } catch { /* ignore */ }
            }
            _guestOp.Release();
        }
    }

    private static async Task SendOneFileAsync(
        RTCDataChannel channel,
        FileInfo file,
        uint transfer,
        ConcurrentDictionary<uint, long> credit,
        ConcurrentDictionary<uint, TaskCompletionSource> creditPulse,
        TaskCompletionSource<string> done,
        CancellationToken ct)
    {
        const int chunk = 32 * 1024;
        const int highWater = 96 * 1024;
        if (file.Length == 0) return;

        await using var stream = file.OpenRead();
        var buffer = new byte[chunk];
        long sent = 0;
        var stalled = DateTime.UtcNow;
        while (sent < file.Length)
        {
            ct.ThrowIfCancellationRequested();
            if (done.Task.IsCompleted) return;
            var available = credit.GetValueOrDefault(transfer);
            if (available <= 0)
            {
                if (DateTime.UtcNow - stalled > TimeSpan.FromSeconds(20))
                    throw new InvalidOperationException($"The target stopped accepting {file.Name}.");
                var pulse = creditPulse.GetOrAdd(transfer, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                try { await Task.WhenAny(pulse.Task, Task.Delay(50, ct), done.Task).ConfigureAwait(false); }
                catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
                if (pulse.Task.IsCompleted)
                    creditPulse[transfer] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                continue;
            }
            stalled = DateTime.UtcNow;
            var want = (int)Math.Min(buffer.Length, Math.Min(available, file.Length - sent));
            var read = await stream.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
            if (read == 0) break;
            while (channel.bufferedAmount > highWater)
            {
                if (channel.readyState != RTCDataChannelState.open)
                    throw new InvalidOperationException("The file channel closed.");
                await Task.Delay(10, ct).ConfigureAwait(false);
            }
            channel.send(HidProtocol.FileChunk(transfer, buffer.AsSpan(0, read)));
            credit.AddOrUpdate(transfer, 0, (_, current) => Math.Max(0, current - read));
            sent += read;
        }
    }

    public async Task<OsServicesSettings> GetOsServicesSettingsAsync(CancellationToken ct = default)
    {
        if (_rpc?.IsOpen != true)
            throw new InvalidOperationException("The device RPC channel is not open.");
        var result = await _rpc.CallAsync("getOsServicesSettings", new { }, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        var settings = OsServicesSettings.Parse(result);
        ApplyOsServicesSettings(settings);
        return settings;
    }

    public async Task<OsServicesSettings> SetOsServicesSettingAsync(string field, bool value, CancellationToken ct = default)
    {
        if (_rpc?.IsOpen != true)
            throw new InvalidOperationException("The device RPC channel is not open.");
        var timeout = field == "enabled" ? TimeSpan.FromSeconds(20) : TimeSpan.FromSeconds(8);
        var result = await _rpc.CallAsync(
            "setOsServicesSettings",
            new Dictionary<string, object?>
            {
                ["settings"] = new Dictionary<string, object?> { [field] = value },
            },
            timeout,
            ct).ConfigureAwait(false);
        var settings = OsServicesSettings.Parse(result);
        ApplyOsServicesSettings(settings);
        await RefreshGuestStateAsync().ConfigureAwait(false);
        return settings;
    }

    public async Task<VirtualMediaState?> GetVirtualMediaStateAsync(CancellationToken ct = default)
    {
        var result = await RpcAsync("getVirtualMediaState", new { }, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        return VirtualMediaState.Parse(result);
    }

    public async Task<IReadOnlyList<StorageFileInfo>> ListStorageFilesAsync(CancellationToken ct = default)
    {
        var result = await RpcAsync("listStorageFiles", new { }, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        return StorageFileInfo.ParseList(result);
    }

    public async Task<StorageSpaceInfo> GetStorageSpaceAsync(CancellationToken ct = default)
    {
        var result = await RpcAsync("getStorageSpace", new { }, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        return StorageSpaceInfo.Parse(result);
    }

    public async Task MountStorageAsync(string filename, VirtualMediaMode mode, CancellationToken ct = default)
    {
        await RpcAsync(
            "mountWithStorage",
            new { filename = VirtualMediaNames.Sanitize(filename), mode = VirtualMediaNames.FirmwareMode(mode) },
            TimeSpan.FromSeconds(25),
            ct).ConfigureAwait(false);
        Log.Info($"Mounted virtual media {VirtualMediaNames.Sanitize(filename)} as {VirtualMediaNames.FirmwareMode(mode)}");
    }

    public async Task MountHttpAsync(string url, VirtualMediaMode mode, CancellationToken ct = default)
    {
        url = url.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Enter an HTTP or HTTPS image URL.");
        await RpcAsync(
            "mountWithHTTP",
            new { url, mode = VirtualMediaNames.FirmwareMode(mode) },
            TimeSpan.FromSeconds(25),
            ct).ConfigureAwait(false);
        Log.Info($"Mounted virtual media URL as {VirtualMediaNames.FirmwareMode(mode)}");
    }

    public async Task UnmountImageAsync(CancellationToken ct = default)
    {
        await RpcAsync("unmountImage", new { }, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        Log.Info("Unmounted virtual media");
    }

    public async Task DeleteStorageFileAsync(string filename, CancellationToken ct = default)
    {
        await RpcAsync("deleteStorageFile", new { filename = VirtualMediaNames.Sanitize(filename) }, TimeSpan.FromSeconds(8), ct)
            .ConfigureAwait(false);
    }

    public async Task UploadStorageFileAsync(string path, IProgress<string>? progress, CancellationToken ct = default)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new InvalidOperationException("That file is no longer on this PC.");
        var filename = VirtualMediaNames.Sanitize(file.Name);
        if (_pc == null) throw new InvalidOperationException("The session is not connected.");
        if (!await _guestOp.WaitAsync(0, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Another clipboard, file, or virtual media transfer is already running.");

        RTCDataChannel? channel = null;
        try
        {
            progress?.Report($"Preparing {filename}…");
            var start = StorageUploadStart.Parse(await RpcAsync(
                "startStorageFileUpload",
                new { filename, size = file.Length },
                TimeSpan.FromSeconds(15),
                ct).ConfigureAwait(false));

            channel = await _pc.createDataChannel(start.DataChannel, null).ConfigureAwait(false);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (channel.readyState == RTCDataChannelState.open) opened.TrySetResult();
            channel.onopen += () => opened.TrySetResult();
            channel.onclose += () => finished.TrySetResult();
            channel.onmessage += (_, _, data) =>
            {
                if (data.Length == 0 || data[0] != (byte)'{') return;
                try
                {
                    using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(data));
                    var root = doc.RootElement;
                    var done = root.TryGetProperty("alreadyUploadedBytes", out var uploaded) && uploaded.TryGetInt64(out var n)
                        ? n
                        : 0;
                    var size = root.TryGetProperty("size", out var total) && total.TryGetInt64(out var s) ? s : file.Length;
                    if (size > 0)
                        progress?.Report($"Uploading {filename}… {VirtualMediaState.FormatBytes(done)} / {VirtualMediaState.FormatBytes(size)}");
                    if (done >= size && size > 0) finished.TrySetResult();
                }
                catch (Exception ex)
                {
                    Log.Error("Virtual media upload progress failed", ex);
                }
            };

            using var openCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            openCts.CancelAfter(TimeSpan.FromSeconds(15));
            await opened.Task.WaitAsync(openCts.Token).ConfigureAwait(false);

            const int chunk = 16 * 1024;
            const int highWater = 96 * 1024;
            await using var stream = file.OpenRead();
            if (start.AlreadyUploadedBytes > 0)
                stream.Seek(start.AlreadyUploadedBytes, SeekOrigin.Begin);
            var buffer = new byte[chunk];
            var sent = start.AlreadyUploadedBytes;
            progress?.Report($"Uploading {filename}… {VirtualMediaState.FormatBytes(sent)} / {VirtualMediaState.FormatBytes(file.Length)}");
            while (sent < file.Length)
            {
                ct.ThrowIfCancellationRequested();
                while (channel.bufferedAmount > highWater)
                {
                    if (channel.readyState != RTCDataChannelState.open)
                        throw new InvalidOperationException("The upload channel closed.");
                    await Task.Delay(10, ct).ConfigureAwait(false);
                }
                var want = (int)Math.Min(buffer.Length, file.Length - sent);
                var read = await stream.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                if (read == 0) break;
                channel.send(buffer.AsSpan(0, read).ToArray());
                sent += read;
            }
            if (sent < file.Length)
                throw new InvalidOperationException($"The upload of {filename} ended early.");

            using var finishCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            finishCts.CancelAfter(TimeSpan.FromSeconds(30));
            try { await finished.Task.WaitAsync(finishCts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The device may finish without a last progress message. Confirm the file landed.
            }

            for (var i = 0; i < 20; i++)
            {
                var files = await ListStorageFilesAsync(ct).ConfigureAwait(false);
                if (files.Any(f => f.Filename.Equals(filename, StringComparison.OrdinalIgnoreCase)))
                {
                    Log.Info($"Uploaded virtual media image {filename} ({file.Length} bytes)");
                    progress?.Report($"Uploaded {filename}.");
                    return;
                }
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
            throw new InvalidOperationException($"The JetKVM did not keep {filename} after the upload.");
        }
        finally
        {
            if (channel != null)
            {
                try { channel.close(); } catch { /* ignore */ }
            }
            _guestOp.Release();
        }
    }

    /// <summary>Calls a device setting over the live session. Arguments and results are not logged.</summary>
    public Task<JsonElement> CallDeviceAsync(string method, object? args = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
        RpcAsync(method, args ?? new Dictionary<string, object?>(), timeout ?? TimeSpan.FromSeconds(8), ct);

    public async Task<JsonElement> TryCallDeviceAsync(string method, object? args = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        try
        {
            return await CallDeviceAsync(method, args, timeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return default;
        }
    }

    public Task<string?> GetDeviceAuthModeAsync(CancellationToken ct = default)
    {
        var cookies = _authCookies;
        if (cookies == null) return Task.FromResult<string?>(null);
        return JetKvmApi.GetAuthModeAsync(_device.BaseUri, cookies, ct);
    }

    /// <summary>Updates the device password and renews the session cookie. Passwords are not logged.</summary>
    public async Task<string?> UpdateDevicePasswordAsync(string oldPassword, string newPassword, CancellationToken ct = default)
    {
        var cookies = RequireAuthCookies();
        var error = await JetKvmApi.UpdatePasswordAsync(_device.BaseUri, cookies, oldPassword, newPassword, ct).ConfigureAwait(false);
        if (error != null) return error;
        return await RenewAuthCookieAsync(newPassword, ct).ConfigureAwait(false);
    }

    public async Task<string?> CreateDevicePasswordAsync(string password, CancellationToken ct = default)
    {
        var cookies = RequireAuthCookies();
        var error = await JetKvmApi.CreatePasswordAsync(_device.BaseUri, cookies, password, ct).ConfigureAwait(false);
        if (error != null) return error;
        return await RenewAuthCookieAsync(password, ct).ConfigureAwait(false);
    }

    public async Task<string?> DeleteDevicePasswordAsync(string password, CancellationToken ct = default)
    {
        var cookies = RequireAuthCookies();
        return await JetKvmApi.DeletePasswordAsync(_device.BaseUri, cookies, password, ct).ConfigureAwait(false);
    }

    private CookieContainer RequireAuthCookies() =>
        _authCookies ?? throw new InvalidOperationException("Sign in to the JetKVM before changing access settings.");

    private async Task<string?> RenewAuthCookieAsync(string password, CancellationToken ct)
    {
        var login = await JetKvmApi.LoginAsync(_device.BaseUri, password, ct).ConfigureAwait(false);
        if (!login.Success) return login.Error ?? "The password changed, but signing in again failed.";
        var cookies = new CookieContainer();
        foreach (var cookie in login.Cookies) cookies.Add(_device.BaseUri, cookie);
        _authCookies = cookies;
        return null;
    }

    private async Task<JsonElement> RpcAsync(string method, object? args, TimeSpan timeout, CancellationToken ct)
    {
        if (_rpc?.IsOpen != true)
            throw new InvalidOperationException("The device RPC channel is not open.");
        return await _rpc.CallAsync(method, args, timeout, ct).ConfigureAwait(false);
    }

    private async Task RefreshGuestStateAsync()
    {
        try
        {
            if (_rpc?.IsOpen != true) return;
            var ct = _cts?.Token ?? CancellationToken.None;
            var state = await _rpc.CallAsync("getVideoState", new { }, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            ApplyVideoState(state);
            try
            {
                await RefreshMouseDevicesAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Info($"USB mouse devices unavailable: {ex.Message}");
            }
            try
            {
                await RefreshKeyboardLedsAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Info($"Keyboard LED state unavailable: {ex.Message}");
            }
            try
            {
                await GetOsServicesSettingsAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Info($"OS Services settings unavailable: {ex.Message}");
            }
            try
            {
                var deviceAudio = await GetAudioConfigAsync(ct).ConfigureAwait(false);
                if (_device.AudioEnabled && !deviceAudio)
                    await SetDeviceAudioEnabledAsync(true, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Info($"Audio config unavailable: {ex.Message}");
            }
            if (!_loggedVirtualMedia)
            {
                try
                {
                    var media = await GetVirtualMediaStateAsync(ct).ConfigureAwait(false);
                    var files = await ListStorageFilesAsync(ct).ConfigureAwait(false);
                    Log.Info($"Virtual media {(media?.Describe() ?? "Nothing is mounted.")} images={files.Count}");
                    _loggedVirtualMedia = true;
                }
                catch (Exception ex)
                {
                    Log.Info($"Virtual media unavailable: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Guest service state unavailable: {ex.Message}");
        }
    }

    private void OnRpcEvent(string method, JsonElement parms)
    {
        if (method == "videoInputState") ApplyVideoState(parms);
        else if (method == "osServicesSettings") ApplyOsServicesSettingsEvent(parms);
        else if (method == "keyboardLedState" && KeyboardLedState.TryParse(parms, out var leds))
            ApplyKeyboardLeds(leds);
    }

    public async Task RefreshKeyboardLedsAsync(CancellationToken ct = default)
    {
        if (_rpc?.IsOpen != true) return;
        try
        {
            var result = await _rpc.CallAsync("getKeyboardLedState", new { }, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (KeyboardLedState.TryParse(result, out var leds))
                ApplyKeyboardLeds(leds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            Log.Info($"Keyboard LED state unavailable: {ex.Message}");
        }
    }

    public async Task RefreshMouseDevicesAsync(CancellationToken ct = default)
    {
        if (_rpc?.IsOpen != true) return;
        try
        {
            var result = await _rpc.CallAsync("getUsbDevices", new { }, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (!UsbMouseDevices.TryParse(result, out var mice)) return;
            UsbMice = mice;
            if (mice.RelativeOnly && !RelativeMouse)
                SetRelativeMouse(true);
            else if (!mice.Relative && RelativeMouse && mice.Absolute)
                SetRelativeMouse(false);
            else
                MouseModeChanged?.Invoke();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            Log.Info($"USB mouse devices unavailable: {ex.Message}");
        }
    }

    /// <summary>
    /// Switch the session between absolute and relative reports. Absolute stays the default
    /// when both USB mice are present. Enabling a missing mouse rebinds USB on the target.
    /// </summary>
    public async Task EnsureMouseModeAsync(bool relative, CancellationToken ct = default)
    {
        await RefreshMouseDevicesAsync(ct).ConfigureAwait(false);
        var mice = UsbMice;
        if (mice != null)
        {
            var needAbsolute = !relative && !mice.Absolute;
            var needRelative = relative && !mice.Relative;
            if (needAbsolute || needRelative)
            {
                var updated = mice.WithMice(absolute: mice.Absolute || needAbsolute, relative: mice.Relative || needRelative);
                try
                {
                    await SetUsbMiceAsync(updated, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex) when (
                    ex.Message.Contains("only one mouse", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("cannot operate this combination", StringComparison.OrdinalIgnoreCase))
                {
                    // Some firmware builds keep only one mouse, or cannot fit both mice
                    // with the rest of the USB devices.
                    updated = mice.WithMice(absolute: !relative, relative: relative);
                    await SetUsbMiceAsync(updated, ct).ConfigureAwait(false);
                }
                await Task.Delay(1500, ct).ConfigureAwait(false);
                await RefreshMouseDevicesAsync(ct).ConfigureAwait(false);
            }
            if (relative && UsbMice is { Relative: false })
                throw new InvalidOperationException("The JetKVM relative mouse is still off.");
            if (!relative && UsbMice is { Absolute: false })
                throw new InvalidOperationException("The JetKVM absolute mouse is still off.");
        }
        else
        {
            var pointer = await TryCallDeviceAsync("getUsbPointerType", ct: ct).ConfigureAwait(false);
            var current = DeviceSettingsJson.StringResult(pointer);
            if (current is "absolute" or "relative")
            {
                var want = relative ? "relative" : "absolute";
                if (!string.Equals(current, want, StringComparison.OrdinalIgnoreCase))
                    await CallDeviceAsync("setUsbPointerType", new { type = want }, ct: ct).ConfigureAwait(false);
            }
        }
        SetRelativeMouse(relative);
    }

    private Task SetUsbMiceAsync(System.Text.Json.Nodes.JsonObject devices, CancellationToken ct) =>
        CallDeviceAsync("setUsbDevices", new Dictionary<string, object?>
        {
            ["devices"] = JsonSerializer.SerializeToElement(devices),
        }, TimeSpan.FromSeconds(15), ct);

    private void SetRelativeMouse(bool relative)
    {
        if (RelativeMouse == relative)
        {
            MouseModeChanged?.Invoke();
            return;
        }
        RelativeMouse = relative;
        Log.Info(relative ? "Mouse mode relative" : "Mouse mode absolute");
        MouseModeChanged?.Invoke();
    }

    private void ApplyKeyboardLeds(KeyboardLedState leds)
    {
        if (KeyboardLeds == leds) return;
        KeyboardLeds = leds;
        Log.Info($"Keyboard LEDs caps={(leds.CapsLock ? "on" : "off")} num={(leds.NumLock ? "on" : "off")}");
        KeyboardLedChanged?.Invoke();
    }

    private void ApplyOsServicesSettingsEvent(JsonElement parms)
    {
        try
        {
            var settingsEl = parms.ValueKind == JsonValueKind.Object && parms.TryGetProperty("settings", out var nested)
                ? nested
                : parms;
            ApplyOsServicesSettings(OsServicesSettings.Parse(settingsEl));
        }
        catch (Exception ex)
        {
            Log.Info($"OS Services settings event ignored: {ex.Message}");
        }
    }

    private void ApplyOsServicesSettings(OsServicesSettings settings)
    {
        OsServicesSettings = settings;
        OsServicesChanged?.Invoke();
    }

    private void ApplyVideoState(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object) return;
        var read = false;
        var write = false;
        var primary = false;
        var os = "";
        var files = false;
        if (state.TryGetProperty("guestClipboard", out var clip) && clip.ValueKind == JsonValueKind.Object)
        {
            read = clip.TryGetProperty("read", out var r) && r.ValueKind == JsonValueKind.True;
            write = clip.TryGetProperty("write", out var w) && w.ValueKind == JsonValueKind.True;
            primary = clip.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True;
            os = clip.TryGetProperty("os", out var o) ? o.GetString() ?? "" : "";
        }
        if (state.TryGetProperty("guestFile", out var file) && file.ValueKind == JsonValueKind.Object)
            files = file.TryGetProperty("receive", out var rec) && rec.ValueKind == JsonValueKind.True;
        GuestClipboardRead = read;
        GuestClipboardWrite = write;
        GuestClipboardPrimary = primary;
        GuestOs = os;
        GuestFileReceive = files;
        OsServices = OsServicesStatus.Parse(state);
        Log.Info($"Guest services clipboardRead={read} clipboardWrite={write} files={files} os={os} osServicesConnected={OsServices?.Connected == true}");
        GuestServicesChanged?.Invoke();
        OsServicesChanged?.Invoke();
    }

    private async Task WaitForHidAsync(CancellationToken ct)
    {
        for (var i = 0; i < 50 && !_hidReady; i++)
            await Task.Delay(100, ct).ConfigureAwait(false);
        if (!_hidReady)
            throw new InvalidOperationException("The keyboard channel is not ready yet.");
    }

    private static bool FitsGuestClipboard(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > 65528) return false;
        return Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(text)) <= 160 * 1024 - 256;
    }

    private void ResetKeyboard() => SendHid(HidProtocol.KeyboardReset(), reliable: true);

    private async Task SendPasteShortcutAsync(CancellationToken ct)
    {
        if (GuestOs == "macos")
            await TapAsync("MetaLeft", "KeyV", ct).ConfigureAwait(false);
        else if (GuestClipboardPrimary)
            await TapAsync("ShiftLeft", "Insert", ct).ConfigureAwait(false);
        else
            await TapAsync("ControlLeft", "KeyV", ct).ConfigureAwait(false);
    }

    private async Task SendCopyShortcutAsync(CancellationToken ct)
    {
        if (GuestOs == "macos")
            await TapAsync("MetaLeft", "KeyC", ct).ConfigureAwait(false);
        else if (GuestOs == "linux")
            await TapAsync("ControlLeft", "Insert", ct).ConfigureAwait(false);
        else
            await TapAsync("ControlLeft", "KeyC", ct).ConfigureAwait(false);
    }

    private async Task TapAsync(string modifier, string key, CancellationToken ct)
    {
        SendKey(modifier, press: true);
        SendKey(key, press: true);
        await Task.Delay(20, ct).ConfigureAwait(false);
        SendKey(key, press: false);
        SendKey(modifier, press: false);
    }

    private async Task TypeTextAsync(string text, bool paste, CancellationToken ct)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Normalize(NormalizationForm.FormC);
        if (Encoding.UTF8.GetByteCount(normalized) > 1 << 20)
            throw new InvalidOperationException("The text is larger than the 1 MiB paste limit.");
        var pieces = ChunkText(normalized, 512);
        if (pieces.Count == 0) return;
        _macroRun = (byte)(_macroRun % 255 + 1);
        var run = _macroRun;
        _macroStarted = 0;
        _macroDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        for (var i = 0; i < pieces.Count; i++)
        {
            byte flags = 0;
            if (paste) flags |= HidProtocol.TypeTextPaste;
            if (i == 0) flags |= HidProtocol.TypeTextFirst;
            if (i == pieces.Count - 1) flags |= HidProtocol.TypeTextLast;
            SendHid(HidProtocol.TypeTextMessage(pieces[i], flags, run, 20), reliable: true);
        }
        var timeout = TimeSpan.FromSeconds(Math.Clamp(8 + normalized.Length * 0.06, 8, 120));
        try
        {
            if (!await _macroDone.Task.WaitAsync(timeout, ct).ConfigureAwait(false))
                throw new InvalidOperationException("The paste did not finish on the device.");
        }
        catch (TimeoutException)
        {
            SendHid(HidProtocol.CancelMacroMessage(), reliable: true);
            throw new InvalidOperationException("The paste did not finish on the device.");
        }
    }

    private static List<string> ChunkText(string text, int maxGraphemes)
    {
        var pieces = new List<string>();
        var piece = new StringBuilder();
        var count = 0;
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var grapheme = enumerator.GetTextElement();
            if (count >= maxGraphemes)
            {
                pieces.Add(piece.ToString());
                piece.Clear();
                count = 0;
            }
            piece.Append(grapheme);
            count++;
        }
        if (piece.Length > 0) pieces.Add(piece.ToString());
        return pieces;
    }

    private async Task OpenSignalingAsync(Uri baseUri, CookieContainer cookies, bool offerH265, CancellationToken ct)
    {
        var wsUri = new UriBuilder(baseUri)
        {
            Scheme = baseUri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
            Path = "/webrtc/signaling/client",
        }.Uri;

        var ws = new ClientWebSocket();
        ws.Options.Cookies = cookies;
        ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
        await ws.ConnectAsync(wsUri, ct).ConfigureAwait(false);
        _ws = ws;
        Log.Info($"Native signaling connected to {wsUri.Authority}, offer H.265={offerH265}");

        _ = Task.Run(() => ReceiveLoopAsync(ws, offerH265, ct), ct);
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                try { await SendTextAsync(ws, "ping", ct).ConfigureAwait(false); }
                catch { break; }
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
        }, ct);
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, bool offerH265, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var acc = new System.IO.MemoryStream();
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                acc.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    acc.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var text = Encoding.UTF8.GetString(acc.GetBuffer(), 0, (int)acc.Length);
                if (text == "pong") continue;
                if (text == "ping")
                {
                    await SendTextAsync(ws, "pong", ct).ConfigureAwait(false);
                    continue;
                }

                using var doc = JsonDocument.Parse(text);
                var type = doc.RootElement.GetProperty("type").GetString();
                if (type == "device-metadata")
                {
                    await StartPeerAsync(ws, offerH265, ct).ConfigureAwait(false);
                }
                else if (type == "answer")
                {
                    await ApplyAnswerAsync(doc.RootElement.GetProperty("data").GetString() ?? "").ConfigureAwait(false);
                }
                else if (type == "new-ice-candidate")
                {
                    AddRemoteIce(doc.RootElement.GetProperty("data"));
                }
                else if (type == "other-session-connected")
                {
                    Raise("error", "Another session is using this device", "Close the other session, then reconnect.");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                Log.Error("Signaling loop ended", ex);
                Raise("error", "Connection lost", ex.Message);
            }
        }
    }

    private async Task StartPeerAsync(ClientWebSocket ws, bool offerH265, CancellationToken ct)
    {
        ClosePeer();
        var pc = new RTCPeerConnection(null);
        _pc = pc;
        _gotFrame = false;
        _loggedVirtualMedia = false;
        _encodedFrames = 0;
        _decodeMisses = 0;
        _audioFrames = 0;
        _remoteSet = false;
        _heldRemoteIce.Clear();

        var formats = new List<VideoFormat>();
        if (offerH265)
            formats.Add(new VideoFormat(VideoCodecsEnum.H265, 97, 90000, null));
        formats.Add(new VideoFormat(VideoCodecsEnum.H264, 96, 90000, "packetization-mode=1;profile-level-id=42e01f"));
        pc.addTrack(new MediaStreamTrack(formats, MediaStreamStatusEnum.RecvOnly));
        var audioFormats = new List<AudioFormat>
        {
            new(AudioCodecsEnum.G722, 9, 16000, 8000, 1, null),
            new(AudioCodecsEnum.PCMU, 0, 8000, 1, null),
        };
        pc.addTrack(new MediaStreamTrack(audioFormats, MediaStreamStatusEnum.RecvOnly));

        _hid = await pc.createDataChannel("hidrpc", null).ConfigureAwait(false);
        _hidOrdered = await pc.createDataChannel("hidrpc-unreliable-ordered", new RTCDataChannelInit { ordered = true, maxRetransmits = 0 }).ConfigureAwait(false);
        await pc.createDataChannel("hidrpc-unreliable-nonordered", new RTCDataChannelInit { ordered = false, maxRetransmits = 0 }).ConfigureAwait(false);
        _rpcChannel = await pc.createDataChannel("rpc", null).ConfigureAwait(false);
        _rpc = new JetRpc(_rpcChannel);
        _rpc.EventReceived += OnRpcEvent;
        _rpcChannel.onopen += () => _ = RefreshGuestStateAsync();
        _audio.Enabled = _device.AudioEnabled;

        void WireHid(RTCDataChannel ch)
        {
            ch.onopen += () =>
            {
                try { ch.send(HidProtocol.HandshakeMessage()); }
                catch (Exception ex) { Log.Error("HID handshake send failed", ex); }
            };
            ch.onmessage += (_, _, data) =>
            {
                if (data.Length >= 2 && data[0] == HidProtocol.KeyboardLedState)
                {
                    ApplyKeyboardLeds(KeyboardLedState.FromHid(data[1]));
                    return;
                }
                if (data.Length >= 3 && data[0] == HidProtocol.KeyboardMacroState)
                {
                    var run = data[2];
                    var started = data[1] == 1;
                    if (started) _macroStarted = run;
                    else if (_macroDone != null && run == _macroRun)
                        _macroDone.TrySetResult(_macroStarted == run);
                    return;
                }
                if (data.Length >= 2 && data[0] == HidProtocol.Handshake)
                {
                    _hidReady = true;
                    Log.Info($"HID RPC handshake version {data[1]}");
                    _keepAlive?.Dispose();
                    _keepAlive = new Timer(_ =>
                    {
                        bool held;
                        lock (_gate) held = _keysDown.Count > 0;
                        if (held) SendHid(HidProtocol.KeepAliveMessage(), reliable: true);
                    }, null, 50, 50);
                    Raise("busy", "Connected", "Waiting for video…");
                    _ = RefreshKeyboardLedsAsync();
                }
            };
        }
        WireHid(_hid);

        pc.OnVideoFrameReceived += (_, _, frame, fmt) => OnEncodedFrame(frame, fmt);
        pc.OnVideoFormatsNegotiated += formats =>
            Log.Info("Video formats negotiated: " + string.Join(", ", formats.Select(f => f.FormatName)));
        pc.OnAudioFrameReceived += frame =>
        {
            if (Interlocked.Increment(ref _audioFrames) == 1)
                Log.Info($"First audio packet from {_device.Host} codec={frame.AudioFormat.FormatName} bytes={frame.EncodedAudio?.Length ?? 0}");
            _audio.Play(frame);
        };
        pc.OnAudioFormatsNegotiated += formats =>
            Log.Info("Audio formats negotiated: " + string.Join(", ", formats.Select(f => f.FormatName)));
        pc.onicecandidate += candidate =>
        {
            if (candidate == null) return;
            var json = JsonSerializer.Serialize(new
            {
                candidate = CandidateSdp(candidate),
                sdpMid = string.IsNullOrEmpty(candidate.sdpMid) ? "0" : candidate.sdpMid,
                sdpMLineIndex = candidate.sdpMLineIndex,
            });
            _ = SendJsonAsync(ws, "new-ice-candidate", JsonDocument.Parse(json).RootElement.Clone(), ct);
        };
        pc.onconnectionstatechange += state =>
        {
            Log.Info($"Peer connection {state}");
            if (state == RTCPeerConnectionState.connected)
            {
                _connectedAt = DateTime.UtcNow;
                _ = WatchVideoAsync(ct);
            }
            else if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.disconnected)
            {
                Raise("error", "Connection failed", "The video session dropped. Press Reconnect.");
            }
        };

        var offer = pc.createOffer(null);
        await pc.setLocalDescription(offer).ConfigureAwait(false);
        var local = pc.localDescription;
        var payload = JsonSerializer.Serialize(new { type = local.type.ToString(), sdp = local.sdp.ToString() });
        var sd = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
        var offerJson = JsonSerializer.Serialize(new { type = "offer", data = new { sd } });
        await SendTextAsync(ws, offerJson, ct).ConfigureAwait(false);
        var sdpText = local.sdp.ToString();
        Log.Info($"Sent offer ({(offerH265 ? "H.265+H.264" : "H.264")}), SDP has H265={sdpText.Contains("H265", StringComparison.OrdinalIgnoreCase)} G722={sdpText.Contains("G722/8000", StringComparison.OrdinalIgnoreCase)} PCMU={sdpText.Contains("PCMU/8000", StringComparison.OrdinalIgnoreCase)}");
    }

    private async Task ApplyAnswerAsync(string data)
    {
        var pc = _pc;
        if (pc == null) return;
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(data));
        using var doc = JsonDocument.Parse(json);
        var sdp = doc.RootElement.GetProperty("sdp").GetString() ?? "";
        var type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : "answer";
        var result = pc.setRemoteDescription(new RTCSessionDescriptionInit
        {
            type = type == "offer" ? RTCSdpType.offer : RTCSdpType.answer,
            sdp = sdp,
        });
        if (result != SetDescriptionResultEnum.OK)
        {
            Raise("error", "Couldn't apply the device answer", result.ToString());
            return;
        }
        _remoteSet = true;
        if (sdp.Contains("H265", StringComparison.OrdinalIgnoreCase)) CodecLabel = "H.265";
        else if (sdp.Contains("H264", StringComparison.OrdinalIgnoreCase)) CodecLabel = "H.264";
        Log.Info($"Device answer audio G722={sdp.Contains("G722/8000", StringComparison.OrdinalIgnoreCase)} PCMU={sdp.Contains("PCMU/8000", StringComparison.OrdinalIgnoreCase)}");
        List<RTCIceCandidateInit> held;
        lock (_gate)
        {
            held = [.. _heldRemoteIce];
            _heldRemoteIce.Clear();
        }
        foreach (var c in held) pc.addIceCandidate(c);
        await Task.CompletedTask;
    }

    private void AddRemoteIce(JsonElement data)
    {
        var init = new RTCIceCandidateInit
        {
            candidate = data.TryGetProperty("candidate", out var c) ? c.GetString() : null,
            sdpMid = data.TryGetProperty("sdpMid", out var m) ? m.GetString() : "0",
            sdpMLineIndex = data.TryGetProperty("sdpMLineIndex", out var i) && i.TryGetUInt16(out var n) ? n : (ushort)0,
        };
        if (string.IsNullOrEmpty(init.candidate)) return;
        var pc = _pc;
        if (pc == null || !_remoteSet)
        {
            lock (_gate) _heldRemoteIce.Add(init);
            return;
        }
        pc.addIceCandidate(init);
    }

    private void OnEncodedFrame(byte[] frame, VideoFormat fmt)
    {
        if (_disposed || frame.Length == 0) return;
        _encodedFrames++;
        if (_encodedFrames == 1)
            Log.Info($"First encoded frame codec={fmt.Codec} bytes={frame.Length} start={frame[0]:X2}{frame[1]:X2}{frame[2]:X2}{frame[3]:X2}");

        // SIPSorcery may reuse the receive buffer, so keep a copy for the decode thread.
        var copy = new byte[frame.Length];
        Buffer.BlockCopy(frame, 0, copy, 0, frame.Length);
        var codec = fmt.Codec == VideoCodecsEnum.H265 ? VideoCodec.H265 : VideoCodec.H264;

        // If decode falls behind, skip ahead to the next keyframe instead of building delay.
        if (_encoded.Count > 12 && !AnnexB.LooksLikeKeyframe(codec, copy))
            return;
        if (_encoded.Count > 12 && AnnexB.LooksLikeKeyframe(codec, copy))
        {
            while (_encoded.TryDequeue(out _)) { }
        }

        _encoded.Enqueue((copy, fmt));
        _frameSignal.Set();
    }

    private void StartDecodeThread(CancellationToken ct)
    {
        _decodeThread = new Thread(() => DecodeLoop(ct))
        {
            IsBackground = true,
            Name = "JetKVM decode",
        };
        _decodeThread.Start();
        ct.Register(() => _frameSignal.Set());
    }

    private void DecodeLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_disposed)
        {
            _frameSignal.WaitOne(50);
            try { ProcessEncodedBatch(); }
            catch (Exception ex) { Log.Error("Video frame decode failed", ex); }
        }
    }

    private void ProcessEncodedBatch()
    {
        var produced = false;
        VideoCodec codec = VideoCodec.H264;
        while (_encoded.TryDequeue(out var item))
        {
            codec = item.Format.Codec == VideoCodecsEnum.H265 ? VideoCodec.H265 : VideoCodec.H264;
            if (!_decoder.Ensure(codec))
            {
                if (codec == VideoCodec.H265) _ = FailoverToH264Async("HEVC decoder could not start");
                return;
            }
            if (_decoder.Decode(item.Frame)) produced = true;
            else
            {
                _decodeMisses++;
                if (_decodeMisses == 180 && codec == VideoCodec.H265 && !_gotFrame)
                    _ = FailoverToH264Async("H.265 frames arrived but did not decode");
            }
        }

        if (!produced) return;
        var picture = _decoder.ConvertLatest();
        if (picture == null) return;
        var accel = _decoder.Hardware ? "HW" : "SW";
        if (!_gotFrame) Log.Info($"First decoded frame {codec} {accel} {(picture.Gpu ? "GPU" : "CPU")} {picture.Width}x{picture.Height}");
        _gotFrame = true;
        _frames++;
        var label = $"{CodecLabel} {accel} · {picture.Width}×{picture.Height}";
        var handlers = FrameReady;
        if (handlers == null)
        {
            picture.Dispose();
            return;
        }
        handlers(picture, label);
    }

    private async Task WatchVideoAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || _gotFrame || _disposed) return;
            if (_h265Tried && !_forceH264)
                await FailoverToH264Async("No H.265 frames arrived").ConfigureAwait(false);
            else
                Raise("error", "No video", "The device connected but no picture arrived. Press Reconnect.");
        }
        catch (OperationCanceledException) { }
    }

    private async Task FailoverToH264Async(string reason)
    {
        if (_forceH264 || _disposed) return;
        _forceH264 = true;
        Log.Info($"Falling back to H.264: {reason}");
        Raise("busy", "Falling back to H.264", reason);
        await StartAsync().ConfigureAwait(false);
    }

    private void SendHid(byte[] data, bool reliable)
    {
        if (!_hidReady) return;
        try
        {
            var ch = !reliable && _hidOrdered?.readyState == RTCDataChannelState.open ? _hidOrdered : _hid;
            if (ch?.readyState == RTCDataChannelState.open)
                ch.send(data);
        }
        catch (Exception ex)
        {
            Log.Error("HID send failed", ex);
        }
    }

    private static string CandidateSdp(RTCIceCandidate candidate)
    {
        var s = candidate.ToString();
        return s.StartsWith("candidate:", StringComparison.OrdinalIgnoreCase) ? s : "candidate:" + s;
    }

    private async Task SendJsonAsync(ClientWebSocket ws, string type, JsonElement data, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object?> { ["type"] = type, ["data"] = JsonSerializer.Deserialize<object>(data.GetRawText()) });
        await SendTextAsync(ws, json, ct).ConfigureAwait(false);
    }

    private static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
    }

    private void Raise(string kind, string title, string message) =>
        StatusChanged?.Invoke(new NativeSessionStatus { Kind = kind, Title = title, Message = message });

    private void ClosePeer()
    {
        _hidReady = false;
        GuestClipboardRead = GuestClipboardWrite = GuestClipboardPrimary = GuestFileReceive = false;
        GuestOs = "";
        OsServices = null;
        OsServicesSettings = null;
        DeviceAudioEnabled = null;
        KeyboardLeds = null;
        RelativeMouse = false;
        UsbMice = null;
        _audio.Reset();
        _macroDone?.TrySetCanceled();
        _macroDone = null;
        CloseGuestTerminal();
        CloseSerialConsole();
        try { _rpc?.Dispose(); } catch { /* ignore */ }
        _rpc = null;
        _rpcChannel = null;
        try { _pc?.close(); } catch { /* ignore */ }
        _pc = null;
        _hid = null;
        _hidOrdered = null;
        _keepAlive?.Dispose();
        _keepAlive = null;
    }

    private void StopCore()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        _frameSignal.Set();
        try { _decodeThread?.Join(2000); } catch { /* ignore */ }
        _decodeThread = null;
        while (_encoded.TryDequeue(out _)) { }
        ClosePeer();
        _authCookies = null;
        try { _ws?.Dispose(); } catch { /* ignore */ }
        _ws = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { ReleaseButtons(); } catch { /* ignore */ }
        StopCore();
        _decoder.Dispose();
        _audio.Dispose();
        _guestOp.Dispose();
    }

    public void SetPlaybackEnabled(bool enabled)
    {
        _device.AudioEnabled = enabled;
        _audio.Enabled = enabled;
    }

    public async Task<bool> GetAudioConfigAsync(CancellationToken ct = default)
    {
        if (_rpc?.IsOpen != true)
            throw new InvalidOperationException("The device RPC channel is not open.");
        var result = await _rpc.CallAsync("getAudioConfig", new { }, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        var enabled = result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("enabled", out var flag)
            && flag.ValueKind == JsonValueKind.True;
        DeviceAudioEnabled = enabled;
        Log.Info($"Device audio enabled={enabled}");
        return enabled;
    }

    public async Task OpenGuestTerminalAsync(CancellationToken ct = default)
    {
        if (_pc == null)
            throw new InvalidOperationException("The session is not connected.");
        if (OsServices?.Connected != true)
            throw new InvalidOperationException("The OS Services terminal needs the target app connected.");
        if (OsServicesSettings?.TerminalEnabled == false)
            throw new InvalidOperationException("Terminal access is off. Turn it on in OS Services settings.");

        CloseGuestTerminal();
        var link = new GuestTerminalLink();
        _guestTerminal = link;
        link.Output += data =>
        {
            if (!ReferenceEquals(_guestTerminal, link)) return;
            GuestTerminalOutput?.Invoke(data);
        };
        link.Closed += reason =>
        {
            if (!ReferenceEquals(_guestTerminal, link)) return;
            _guestTerminal = null;
            GuestTerminalClosed?.Invoke(reason);
        };
        try
        {
            await link.OpenAsync(_pc, ct).ConfigureAwait(false);
        }
        catch
        {
            if (ReferenceEquals(_guestTerminal, link)) CloseGuestTerminal();
            throw;
        }
        Log.Info("Guest terminal channel opened");
    }

    internal async Task OpenGuestFilePullTerminalAsync(GuestTerminalLink link, CancellationToken ct = default)
    {
        if (_pc == null)
            throw new InvalidOperationException("The session is not connected.");
        if (OsServices?.Connected != true)
            throw new InvalidOperationException("Receiving files needs the OS Services app connected.");
        if (OsServicesSettings?.TerminalEnabled == false)
            throw new InvalidOperationException("Receiving files uses the OS Services terminal. Turn Terminal access on in OS Services settings.");
        await link.OpenAsync(_pc, ct).ConfigureAwait(false);
        Log.Info("Guest file receive terminal opened");
    }

    public void SendGuestTerminalInput(ReadOnlySpan<byte> data)
    {
        var link = _guestTerminal;
        if (link?.IsOpen != true)
            throw new InvalidOperationException("The terminal is not open.");
        link.Send(data);
    }

    public void ResizeGuestTerminal(int rows, int cols) => _guestTerminal?.Resize(rows, cols);

    public void CloseGuestTerminal()
    {
        var link = _guestTerminal;
        _guestTerminal = null;
        link?.Dispose();
    }

    public async Task<string> GetActiveExtensionAsync(CancellationToken ct = default)
    {
        var result = await CallDeviceAsync("getActiveExtension", ct: ct).ConfigureAwait(false);
        return DeviceSettingsJson.StringResult(result);
    }

    public async Task SetActiveExtensionAsync(string extensionId, CancellationToken ct = default)
    {
        await CallDeviceAsync("setActiveExtension", new { extensionId }, ct: ct).ConfigureAwait(false);
        Log.Info($"Accessory extension set to {AccessoryExtension.Describe(extensionId)}");
    }

    public Task WakeHostAsync(CancellationToken ct = default) =>
        CallDeviceAsync("wakeHost", ct: ct);

    public async Task<IReadOnlyList<WakeOnLanDevice>> GetWakeOnLanDevicesAsync(CancellationToken ct = default)
    {
        var result = await CallDeviceAsync("getWakeOnLanDevices", ct: ct).ConfigureAwait(false);
        return PowerControl.ParseWakeDevices(result);
    }

    public Task SaveWakeOnLanDevicesAsync(IReadOnlyList<WakeOnLanDevice> devices, CancellationToken ct = default)
    {
        var payload = devices.Select(device =>
        {
            var item = new Dictionary<string, string>
            {
                ["name"] = device.Name,
                ["macAddress"] = device.MacAddress,
            };
            if (!string.IsNullOrWhiteSpace(device.BroadcastIp))
                item["broadcastIP"] = device.BroadcastIp;
            return item;
        }).ToList();
        return CallDeviceAsync("setWakeOnLanDevices", new { @params = new { devices = payload } }, ct: ct);
    }

    public Task SendWakeOnLanAsync(string macAddress, string? broadcastIp = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(broadcastIp))
            return CallDeviceAsync("sendWOLMagicPacket", new { macAddress }, ct: ct);
        return CallDeviceAsync("sendWOLMagicPacket", new { macAddress, broadcastIP = broadcastIp }, ct: ct);
    }

    public async Task<AtxPowerState> GetAtxStateAsync(CancellationToken ct = default)
    {
        var result = await CallDeviceAsync("getATXState", ct: ct).ConfigureAwait(false);
        return PowerControl.ParseAtx(result);
    }

    public Task SetAtxPowerActionAsync(string action, CancellationToken ct = default) =>
        CallDeviceAsync("setATXPowerAction", new { action }, timeout: TimeSpan.FromSeconds(12), ct: ct);

    public async Task<DcPowerState> GetDcPowerStateAsync(CancellationToken ct = default)
    {
        var result = await CallDeviceAsync("getDCPowerState", ct: ct).ConfigureAwait(false);
        return PowerControl.ParseDc(result);
    }

    public Task SetDcPowerStateAsync(bool enabled, CancellationToken ct = default) =>
        CallDeviceAsync("setDCPowerState", new { enabled }, ct: ct);

    public Task SetDcRestoreStateAsync(int state, CancellationToken ct = default) =>
        CallDeviceAsync("setDCRestoreState", new { state }, ct: ct);

    public async Task<JsonElement> GetSerialSettingsAsync(CancellationToken ct = default) =>
        await CallDeviceAsync("getSerialSettings", ct: ct).ConfigureAwait(false);

    public async Task OpenSerialConsoleAsync(CancellationToken ct = default)
    {
        if (_pc == null)
            throw new InvalidOperationException("The session is not connected.");
        var active = await GetActiveExtensionAsync(ct).ConfigureAwait(false);
        var missing = AccessoryExtension.MissingMessage(AccessoryExtension.Serial, active);
        if (!string.IsNullOrEmpty(missing))
            throw new InvalidOperationException(missing);

        CloseSerialConsole();
        var link = new SerialConsoleLink();
        _serialConsole = link;
        link.Output += data =>
        {
            if (!ReferenceEquals(_serialConsole, link)) return;
            SerialConsoleOutput?.Invoke(data);
        };
        link.Closed += reason =>
        {
            if (!ReferenceEquals(_serialConsole, link)) return;
            _serialConsole = null;
            SerialConsoleClosed?.Invoke(reason);
        };
        try
        {
            await link.OpenAsync(_pc, ct).ConfigureAwait(false);
        }
        catch
        {
            if (ReferenceEquals(_serialConsole, link)) CloseSerialConsole();
            throw;
        }
        Log.Info("Serial console channel opened");
    }

    public void SendSerialConsoleText(string text)
    {
        var link = _serialConsole;
        if (link?.IsOpen != true)
            throw new InvalidOperationException("The serial console is not open.");
        if (text.Length == 0) return;
        link.SendText(SerialConsole.Envelope(text));
    }

    public void ResizeSerialConsole(int rows, int cols)
    {
        var link = _serialConsole;
        if (link?.IsOpen != true) return;
        link.SendText(SerialConsole.SizeEnvelope(rows, cols));
    }

    public void CloseSerialConsole()
    {
        var link = _serialConsole;
        _serialConsole = null;
        link?.Dispose();
    }

    public async Task<bool> SetDeviceAudioEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (_rpc?.IsOpen != true)
            throw new InvalidOperationException("The device RPC channel is not open.");
        await _rpc.CallAsync(
            "setAudioConfig",
            new Dictionary<string, object?>
            {
                ["params"] = new Dictionary<string, object?> { ["enabled"] = enabled },
            },
            TimeSpan.FromSeconds(8),
            ct).ConfigureAwait(false);
        return await GetAudioConfigAsync(ct).ConfigureAwait(false);
    }
}
