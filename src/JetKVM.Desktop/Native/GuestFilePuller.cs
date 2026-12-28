using System.IO;
using System.Text;
using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Native;

/// <summary>
/// Pulls files from the signed-in target user through a private OS Services terminal.
/// The interactive terminal window keeps its own channel. Contents are never logged.
/// </summary>
internal sealed class GuestFilePuller : IDisposable
{
    private readonly NativeJetKvmSession _session;
    private readonly GuestTerminalLink _link = new();
    private readonly StringBuilder _capture = new();
    private readonly object _gate = new();
    private DateTime _lastOutput = DateTime.MinValue;
    private string? _closedReason;
    private GuestShellInfo? _shell;

    public GuestFilePuller(NativeJetKvmSession session)
    {
        _session = session;
        _link.Output += OnOutput;
        _link.Closed += reason => _closedReason = reason;
    }

    public GuestShellInfo Shell => _shell ?? throw new InvalidOperationException("The receive terminal is not ready.");

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _session.OpenGuestFilePullTerminalAsync(_link, ct).ConfigureAwait(false);
        _link.Resize(40, 120);
        await WaitForIdleAsync(TimeSpan.FromMilliseconds(450), TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);

        var prefer = GuestFilePull.PreferShell(_session.GuestOs);
        if (await TryHandshakeAsync(prefer, ct).ConfigureAwait(false)) return;
        var other = prefer == GuestShellKind.Unix ? GuestShellKind.Windows : GuestShellKind.Unix;
        if (await TryHandshakeAsync(other, ct).ConfigureAwait(false)) return;
        throw new InvalidOperationException(_closedReason ?? "The target terminal did not answer. Sign in on the target and keep OS Services running.");
    }

    public async Task<IReadOnlyList<GuestFileEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var body = await RunAsync(GuestFilePull.ListCommand(Shell.Kind, path), TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        return GuestFilePull.ParseListing(body);
    }

    public async Task<long> GetSizeAsync(string path, CancellationToken ct = default)
    {
        var body = await RunAsync(GuestFilePull.SizeCommand(Shell.Kind, path), TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        return GuestFilePull.ParseSize(body);
    }

    public async Task ReceiveAsync(string remotePath, string localPath, IProgress<string>? progress, CancellationToken ct = default)
    {
        var size = await GetSizeAsync(remotePath, ct).ConfigureAwait(false);
        if (size > GuestFilePull.MaxFileBytes)
            throw new InvalidOperationException($"That file is larger than {GuestFilePull.MaxFileBytes / (1024 * 1024)} MB. Copy a smaller file, or use another path such as virtual media.");
        progress?.Report($"Receiving {size:N0} bytes…");
        var timeout = TimeSpan.FromSeconds(Math.Clamp(30 + size / 40_000, 30, 300));
        var body = await RunAsync(GuestFilePull.ReadCommand(Shell.Kind, remotePath), timeout, ct).ConfigureAwait(false);
        byte[] data;
        try
        {
            data = GuestFilePull.DecodeBase64(body);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("The target terminal returned a file that could not be decoded.");
        }
        if (data.LongLength != size)
            throw new InvalidOperationException("The received file size did not match the target.");
        var directory = System.IO.Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);
        var temp = localPath + ".partial";
        try
        {
            await System.IO.File.WriteAllBytesAsync(temp, data, ct).ConfigureAwait(false);
            System.IO.File.Move(temp, localPath, overwrite: true);
        }
        catch
        {
            try { if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp); } catch { /* ignore */ }
            throw;
        }
        Log.Info("Guest file receive finished");
    }

    public void Dispose()
    {
        _link.Output -= OnOutput;
        _link.Dispose();
    }

    private async Task<bool> TryHandshakeAsync(GuestShellKind kind, CancellationToken ct)
    {
        try
        {
            ClearCapture();
            var body = await RunAsync(GuestFilePull.HandshakeCommand(kind), TimeSpan.FromSeconds(12), ct, requireOk: true).ConfigureAwait(false);
            _shell = GuestFilePull.ParseHandshake(kind, body);
            if (kind == GuestShellKind.Unix)
            {
                _link.SendLine(GuestFilePull.UnixQuietCommand());
                await WaitForIdleAsync(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                ClearCapture();
            }
            Log.Info("Guest file receive terminal ready");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            ClearCapture();
            return false;
        }
    }

    private async Task<string> RunAsync(string command, TimeSpan timeout, CancellationToken ct, bool requireOk = true)
    {
        if (_closedReason != null)
            throw new InvalidOperationException(_closedReason);
        ClearCapture();
        _link.SendLine(command);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (_closedReason != null)
                throw new InvalidOperationException(_closedReason);
            string snapshot;
            lock (_gate) snapshot = _capture.ToString();
            if (snapshot.Length > GuestFilePull.MaxCaptureBytes)
                throw new InvalidOperationException("The target terminal sent more data than this client can receive.");
            var normalised = GuestFilePull.NormalizeNewlines(snapshot);
            if (GuestFilePull.TryExtractBlock(normalised, out var body, out var status, out _))
            {
                if (requireOk && status != 0)
                    throw new InvalidOperationException("The target could not read that path.");
                return body;
            }
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The target terminal did not answer in time.");
    }

    private async Task WaitForIdleAsync(TimeSpan quiet, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (_closedReason != null)
                throw new InvalidOperationException(_closedReason);
            DateTime last;
            int length;
            lock (_gate)
            {
                last = _lastOutput;
                length = _capture.Length;
            }
            if (length > 0 && DateTime.UtcNow - last >= quiet) return;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    private void OnOutput(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        lock (_gate)
        {
            _capture.Append(text);
            _lastOutput = DateTime.UtcNow;
        }
    }

    private void ClearCapture()
    {
        lock (_gate) _capture.Clear();
    }
}
