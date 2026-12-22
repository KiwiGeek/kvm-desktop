using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace JetKVM.Desktop.Core;

/// <summary>
/// Keeps one app instance per Windows user. A second launch (e.g. a jetkvm:// link or a
/// shortcut) hands its arguments to the running instance over a named pipe and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static readonly string Id = $"JetKVMDesktop-{Environment.UserName}";
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>Returns the instance guard if we're first; null if another instance took the arguments.</summary>
    public static SingleInstance? TryAcquire(string[] args)
    {
        var mutex = new Mutex(initiallyOwned: true, Id, out var createdNew);
        if (createdNew) return new SingleInstance(mutex);

        mutex.Dispose();
        if (TrySend(args)) return null;
        // The other instance isn't answering (hung or shutting down): run independently.
        Log.Info("Existing instance did not accept arguments; starting a separate instance");
        return new SingleInstance(new Mutex(false));
    }

    private static bool TrySend(string[] args)
    {
        try
        {
            // Let the running instance bring its window to the front.
            AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", Id, PipeDirection.Out);
            pipe.Connect(3000);
            using var w = new StreamWriter(pipe);
            w.Write(JsonSerializer.Serialize(args));
            w.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts listening; <paramref name="onArgs"/> is called on a worker thread.</summary>
    public void Listen(Action<string[]> onArgs)
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(Id, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(_cts.Token);
                    using var r = new StreamReader(pipe);
                    var json = await r.ReadToEndAsync(_cts.Token);
                    var args = JsonSerializer.Deserialize<string[]>(json) ?? [];
                    onArgs(args);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Log.Error("Single-instance pipe error", ex);
                    await Task.Delay(500);
                }
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    public void Dispose()
    {
        _cts.Cancel();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
    }
}
