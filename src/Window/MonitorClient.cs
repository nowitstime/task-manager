using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>Receives readings from the monitor, starting it if it isn't running.</summary>
internal sealed class MonitorClient(Action<Snapshot> onReading, Action<string> onTrouble)
{
    private CancellationTokenSource? _cancel;

    public void Start()
    {
        if (_cancel != null) return;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _ = Task.Run(() => Run(token));
    }

    /// <summary>Used while minimized, so the monitor can go back to reading less often.</summary>
    public void Stop()
    {
        _cancel?.Cancel();
        _cancel = null;
    }

    private async Task Run(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", MonitorNames.Pipe, PipeDirection.In,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(500, cancel);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                while (await reader.ReadLineAsync(cancel) is { } line)
                    if (JsonSerializer.Deserialize(line, SnapshotJson.Default.Snapshot) is { } reading) onReading(reading);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is TimeoutException or IOException or JsonException or UnauthorizedAccessException) { }
            if (cancel.IsCancellationRequested) return;

            string path = Path.Combine(AppContext.BaseDirectory, "Monitor.exe");
            if (!Mutex.TryOpenExisting(MonitorNames.Mutex, out var running))
            {
                if (!File.Exists(path)) onTrouble("Monitor.exe is missing");
                else
                {
                    onTrouble("Starting the monitor…");
                    try { Process.Start(path)?.Dispose(); }
                    catch (System.ComponentModel.Win32Exception) { onTrouble("The monitor couldn't start"); }
                }
            }
            running?.Dispose();
            try { await Task.Delay(100, cancel); } catch (OperationCanceledException) { return; }
        }
    }
}
