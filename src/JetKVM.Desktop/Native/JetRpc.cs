using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using JetKVM.Desktop.Core;
using SIPSorcery.Net;

namespace JetKVM.Desktop.Native;

/// <summary>JSON-RPC 2.0 over the JetKVM "rpc" data channel. Clipboard text is never logged.</summary>
internal sealed class JetRpc
{
    private readonly RTCDataChannel _channel;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private int _nextId;

    public JetRpc(RTCDataChannel channel)
    {
        _channel = channel;
        channel.onmessage += OnMessage;
        channel.onclose += FailPending;
    }

    public event Action<string, JsonElement>? EventReceived;

    public bool IsOpen => _channel.readyState == RTCDataChannelState.open;

    public async Task<JsonElement> CallAsync(string method, object? args, TimeSpan timeout, CancellationToken ct)
    {
        if (!IsOpen) throw new InvalidOperationException("The device RPC channel is not open.");
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = args ?? new Dictionary<string, object?>(),
            });
            _channel.send(payload);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            await using (timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token)))
                return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public void Dispose()
    {
        _channel.onmessage -= OnMessage;
        _channel.onclose -= FailPending;
        FailPending();
    }

    private void OnMessage(RTCDataChannel _, DataChannelPayloadProtocols __, byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(data));
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var id) && _pending.TryRemove(id, out var waiter))
            {
                if (root.TryGetProperty("error", out var err))
                {
                    var message = err.TryGetProperty("data", out var detail) && detail.ValueKind == JsonValueKind.String
                        ? detail.GetString()
                        : err.TryGetProperty("message", out var msg) ? msg.GetString() : "RPC error";
                    waiter.TrySetException(new InvalidOperationException(message ?? "RPC error"));
                    return;
                }
                waiter.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
                return;
            }
            if (root.TryGetProperty("method", out var methodEl))
            {
                var method = methodEl.GetString();
                if (string.IsNullOrEmpty(method)) return;
                var parms = root.TryGetProperty("params", out var p) ? p.Clone() : default;
                EventReceived?.Invoke(method, parms);
            }
        }
        catch (Exception ex)
        {
            Log.Error("RPC message parse failed", ex);
        }
    }

    private void FailPending()
    {
        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var waiter))
                waiter.TrySetException(new InvalidOperationException("The device RPC channel closed."));
        }
    }
}
