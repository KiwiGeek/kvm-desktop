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
/// HID data channels. If H.265 is offered but never decodes, reconnects with H.264 only.
/// </summary>
internal sealed class NativeJetKvmSession : IDisposable
{
    private readonly Device _device;
    private readonly object _gate = new();
    private readonly MfVideoDecoder _decoder = new();
    private readonly ConcurrentQueue<(byte[] Frame, VideoFormat Format)> _encoded = new();
    private readonly AutoResetEvent _frameSignal = new(false);
    private readonly List<RTCIceCandidateInit> _heldRemoteIce = [];
    private Thread? _decodeThread;
    private ClientWebSocket? _ws;
    private RTCPeerConnection? _pc;
    private RTCDataChannel? _hid;
    private RTCDataChannel? _hidOrdered;
    private CancellationTokenSource? _cts;
    private Timer? _keepAlive;
    private bool _hidReady;
    private bool _forceH264;
    private bool _h265Tried;
    private bool _gotFrame;
    private bool _disposed;
    private bool _remoteSet;
    private DateTime _connectedAt;
    private int _frames;
    private int _encodedFrames;
    private int _decodeMisses;
    private byte _buttons;
    private int _lastX = 16384;
    private int _lastY = 16384;
    private readonly HashSet<byte> _keysDown = [];

    public NativeJetKvmSession(Device device) => _device = device;

    public event Action<NativeSessionStatus>? StatusChanged;
    public event Action<DecodedPicture, string>? FrameReady;
    public event Action? NeedPassword;

    public string CodecLabel { get; private set; } = "";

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

    public void ReleaseButtons() => SendPointer(_lastX, _lastY, 0);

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
        _encodedFrames = 0;
        _decodeMisses = 0;
        _remoteSet = false;
        _heldRemoteIce.Clear();

        var formats = new List<VideoFormat>();
        if (offerH265)
            formats.Add(new VideoFormat(VideoCodecsEnum.H265, 97, 90000, null));
        formats.Add(new VideoFormat(VideoCodecsEnum.H264, 96, 90000, "packetization-mode=1;profile-level-id=42e01f"));
        pc.addTrack(new MediaStreamTrack(formats, MediaStreamStatusEnum.RecvOnly));

        _hid = await pc.createDataChannel("hidrpc", null).ConfigureAwait(false);
        _hidOrdered = await pc.createDataChannel("hidrpc-unreliable-ordered", new RTCDataChannelInit { ordered = true, maxRetransmits = 0 }).ConfigureAwait(false);
        await pc.createDataChannel("hidrpc-unreliable-nonordered", new RTCDataChannelInit { ordered = false, maxRetransmits = 0 }).ConfigureAwait(false);
        await pc.createDataChannel("rpc", null).ConfigureAwait(false);

        void WireHid(RTCDataChannel ch)
        {
            ch.onopen += () =>
            {
                try { ch.send(HidProtocol.HandshakeMessage()); }
                catch (Exception ex) { Log.Error("HID handshake send failed", ex); }
            };
            ch.onmessage += (_, _, data) =>
            {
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
                }
            };
        }
        WireHid(_hid);

        pc.OnVideoFrameReceived += (_, _, frame, fmt) => OnEncodedFrame(frame, fmt);
        pc.OnVideoFormatsNegotiated += formats =>
            Log.Info("Video formats negotiated: " + string.Join(", ", formats.Select(f => f.FormatName)));
        pc.onicecandidate += candidate =>
        {
            if (candidate == null) return;
            var json = JsonSerializer.Serialize(new
            {
                candidate = CandidateSdp(candidate),
                sdpMid = "0",
                sdpMLineIndex = 0,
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
        Log.Info($"Sent offer ({(offerH265 ? "H.265+H.264" : "H.264")}), SDP has H265={local.sdp.ToString().Contains("H265", StringComparison.OrdinalIgnoreCase)}");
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
        if (!_gotFrame) Log.Info($"First decoded frame {codec} {picture.Width}x{picture.Height}");
        _gotFrame = true;
        _frames++;
        var label = $"{CodecLabel} · {picture.Width}×{picture.Height}";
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
    }
}
