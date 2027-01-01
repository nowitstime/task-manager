using System.IO.Pipes;
using System.Text.Json;
using TaskManager.Core;

namespace TaskManager.Monitor;

/// <summary>Listens to the optional helper. Without the helper it just keeps trying, once every 10 seconds.</summary>
internal static class HelperClient
{
    private static volatile Latest? _latest;

    private sealed record Latest(HelperReading Reading, long At);

    private static HelperReading? Fresh => _latest is { } l && Environment.TickCount64 - l.At < 10_000 ? l.Reading : null;

    public static double? CpuTemperature => Fresh?.CpuTemperature is > 0 and < 130 and var c ? c : null;

    /// <summary>Adds what each app does on the network and on each drive.</summary>
    public static Snapshot AddTo(Snapshot s)
    {
        if (Fresh is not { Measured: true } r) return s;
        var use = r.Processes.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        var letters = s.Drives.ToDictionary(d => d.Disk, d => d.Letters);
        return s with
        {
            AppsMeasured = true,
            Apps = s.Apps.Select(a =>
            {
                double down = 0, up = 0;
                var drives = new Dictionary<string, double>();
                var parts = a.Parts.ToList();
                foreach (var (p, i) in a.Pids.Select((p, i) => (p, i)))
                {
                    if (!use.TryGetValue(p.Pid, out var mine)) continue;
                    var own = new Dictionary<string, double>();
                    down += mine.Down;
                    up += mine.Up;
                    foreach (var (disk, bytes) in mine.Disks ?? [])
                        if (letters.TryGetValue(disk, out string? name))
                        {
                            drives[name] = drives.GetValueOrDefault(name) + bytes;
                            own[name] = own.GetValueOrDefault(name) + bytes;
                        }
                    parts[i] = parts[i] with { Down = mine.Down, Up = mine.Up, OnDrives = own };
                }
                return a with { Down = down, Up = up, OnDrives = drives, Parts = parts };
            }).ToList()
        };
    }

    public static async Task Run(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", MonitorNames.HelperPipe, PipeDirection.In, PipeOptions.Asynchronous);
                // One try, because waiting for a pipe that isn't there spins. Asking whether it exists would use up a connection.
                pipe.Connect(0);
                using var reader = new StreamReader(pipe);
                while (await reader.ReadLineAsync(cancel) is { } line)
                    if (JsonSerializer.Deserialize(line, HelperJson.Default.HelperReading) is { } reading) _latest = new(reading, Environment.TickCount64);
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or JsonException) { }
            catch (OperationCanceledException) { return; }
            try { await Task.Delay(10_000, cancel); } catch (OperationCanceledException) { return; }
        }
    }
}
