using SIPSorcery.Net;

namespace JetKVM.Desktop.Native;

/// <summary>
/// One accessory serial data channel. Contents are never logged.
/// </summary>
internal sealed class SerialConsoleLink : IDisposable
{
    private RTCDataChannel? _channel;
    private bool _closedNotified;

    public event Action<byte[]>? Output;
    public event Action<string>? Closed;
    public bool IsOpen => _channel?.readyState == RTCDataChannelState.open;

    public async Task OpenAsync(RTCPeerConnection pc, CancellationToken ct = default)
    {
        Close(notify: false);
        _closedNotified = false;
        var channel = await pc.createDataChannel(SerialConsole.ChannelLabel, null).ConfigureAwait(false);
        _channel = channel;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (channel.readyState == RTCDataChannelState.open) opened.TrySetResult();
        channel.onopen += () => opened.TrySetResult();
        channel.onmessage += (_, protocol, data) =>
        {
            if (!ReferenceEquals(_channel, channel) || data.Length == 0) return;
            Output?.Invoke(data.ToArray());
        };
        channel.onclose += () =>
        {
            if (!ReferenceEquals(_channel, channel)) return;
            _channel = null;
            NotifyClosed("The serial console closed.");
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
            throw new InvalidOperationException("The JetKVM did not open the serial console.");
        }
    }

    public void SendText(string text)
    {
        var channel = _channel;
        if (channel?.readyState != RTCDataChannelState.open)
            throw new InvalidOperationException("The serial console is not open.");
        channel.send(text);
    }

    public void Close() => Close(notify: false);

    public void Dispose() => Close();

    private void Close(bool notify)
    {
        var channel = _channel;
        _channel = null;
        if (channel == null) return;
        try { channel.close(); } catch { /* ignore */ }
        if (notify) NotifyClosed("The serial console closed.");
    }

    private void NotifyClosed(string reason)
    {
        if (_closedNotified) return;
        _closedNotified = true;
        Closed?.Invoke(reason);
    }
}
