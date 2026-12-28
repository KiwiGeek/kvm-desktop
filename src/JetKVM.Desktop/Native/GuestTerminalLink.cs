using System.Text;
using SIPSorcery.Net;

namespace JetKVM.Desktop.Native;

/// <summary>
/// One OS Services guest-terminal data channel. Firmware can run several of these
/// at once, so a background file pull can sit beside the interactive terminal.
/// Terminal contents are never logged.
/// </summary>
internal sealed class GuestTerminalLink : IDisposable
{
    private RTCDataChannel? _channel;
    private string? _closeReason;
    private bool _closedNotified;

    public event Action<byte[]>? Output;
    public event Action<string>? Closed;
    public bool IsOpen => _channel?.readyState == RTCDataChannelState.open;

    public async Task OpenAsync(RTCPeerConnection pc, CancellationToken ct = default)
    {
        Close(notify: false);
        _closeReason = null;
        _closedNotified = false;
        var channel = await pc.createDataChannel(GuestTerminal.ChannelLabel, null).ConfigureAwait(false);
        _channel = channel;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (channel.readyState == RTCDataChannelState.open) opened.TrySetResult();
        channel.onopen += () => opened.TrySetResult();
        channel.onmessage += (_, protocol, data) =>
        {
            if (!ReferenceEquals(_channel, channel)) return;
            if (protocol is DataChannelPayloadProtocols.WebRTC_String or DataChannelPayloadProtocols.WebRTC_String_Empty)
            {
                var reason = GuestTerminal.CloseReason(Encoding.UTF8.GetString(data));
                if (reason != null)
                {
                    _closeReason = reason;
                    return;
                }
            }
            if (data.Length > 0)
                Output?.Invoke(data.ToArray());
        };
        channel.onclose += () =>
        {
            if (!ReferenceEquals(_channel, channel)) return;
            _channel = null;
            NotifyClosed(_closeReason ?? "The terminal closed.");
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await opened.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Close(notify: false);
            throw new InvalidOperationException("The JetKVM did not open the OS Services terminal.");
        }
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        var channel = _channel;
        if (channel?.readyState != RTCDataChannelState.open)
            throw new InvalidOperationException("The terminal is not open.");
        foreach (var chunk in GuestTerminal.ChunkInput(data.ToArray()))
            channel.send(chunk);
    }

    public void SendLine(string command) => Send(GuestTerminal.Utf8(command + "\r"));

    public void Resize(int rows, int cols)
    {
        var channel = _channel;
        if (channel?.readyState != RTCDataChannelState.open) return;
        channel.send(GuestTerminal.ResizeJson(rows, cols));
    }

    public void Close() => Close(notify: false);

    public void Dispose() => Close();

    private void Close(bool notify)
    {
        var channel = _channel;
        _channel = null;
        if (channel == null) return;
        try { channel.close(); } catch { /* ignore */ }
        if (notify) NotifyClosed(_closeReason ?? "The terminal closed.");
    }

    private void NotifyClosed(string reason)
    {
        if (_closedNotified) return;
        _closedNotified = true;
        Closed?.Invoke(reason);
        _closeReason = null;
    }
}
