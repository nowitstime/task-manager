#nullable enable
namespace TaskManager.Core;

/// <summary>Takes one reading of the whole PC at a time. Use is measured since the previous reading.</summary>
public sealed class Sampler : IDisposable
{
    private readonly ProcessReader _processes = new();
    private readonly FactsReader _facts = new();
    private readonly GpuCounters? _counters;
    private readonly ActivityReader? _activity;
    private long _readAt = Environment.TickCount64;
    private GpuAdapter? _gpu;
    private Dictionary<int, ProcessInfo> _before;
    private long _idle, _total;
    private readonly Dictionary<int, DateTime> _stuck = new();

    public IReadOnlyDictionary<string, AppGroup>? Corrections { get; set; }

    public Sampler()
    {
        _gpu = GpuAdapters.Read().Where(a => a.DedicatedBytes > 0).MaxBy(a => a.DedicatedBytes);
        if (_gpu != null)
        {
            _counters = new GpuCounters();
            _counters.Collect();
        }
        try { _activity = new ActivityReader(); }
        catch (InvalidOperationException) { } // the drive counters are missing; the rest still works
        SystemReader.CpuTimes(out _idle, out _total);
        _before = _processes.Read().ToDictionary(p => p.Pid);
    }

    public Snapshot Read()
    {
        SystemReader.CpuTimes(out long idle, out long total);
        var now = _processes.Read();
        long readAt = Environment.TickCount64;
        double seconds = Math.Max(0.1, (readAt - _readAt) / 1000.0);
        _readAt = readAt;
        var usage = new GpuUsage();
        if (_gpu != null)
        {
            _counters!.Collect();
            usage = _counters.Read(_gpu.Luid);
            _gpu = GpuAdapters.Read().FirstOrDefault(a => a.Luid == _gpu.Luid) ?? _gpu;
        }
        SystemReader.Memory(out ulong used, out ulong installed);

        double span = Math.Max(1, total - _total);
        double cpu = 100 * (span - (idle - _idle)) / span;
        var facts = _facts.Read(now);
        var (windows, stuck) = OpenWindows.PidsAndStuck();
        foreach (int fine in _stuck.Keys.Where(pid => !stuck.Contains(pid)).ToList()) _stuck.Remove(fine);
        // Windows waits five seconds before it calls a window stuck. Five more keep short stalls out of sight.
        foreach (int pid in stuck) _stuck.TryAdd(pid, DateTime.Now.AddSeconds(-5));
        var identities = Grouping.Assign(facts, windows, Corrections);
        var factsOf = facts.ToDictionary(f => f.Pid);

        int front = OpenWindows.FullScreenPid();
        string? fullScreen = front != 0 && identities.TryGetValue(front, out var game) && game.Group != AppGroup.Windows ? game.Name : null;

        var apps = new List<AppUsage>();
        foreach (var app in now.Where(p => p.Pid != 0).GroupBy(p => identities[p.Pid]))
        {
            double appCpu = 0, files = 0;
            long memory = 0, gpuMemory = 0;
            var engines = new Dictionary<string, double>();
            var parts = new List<PartUse>();
            foreach (var p in app)
            {
                // A new process counts from zero.
                bool known = _before.TryGetValue(p.Pid, out var old) && old.CreateTime == p.CreateTime;
                double partCpu = 100 * (p.CpuTime - (known ? old!.CpuTime : 0)) / span, partFiles = Math.Max(0, p.FileBytes - (known ? old!.FileBytes : 0)) / seconds;
                usage.BytesByPid.TryGetValue(p.Pid, out double bytes);
                appCpu += partCpu;
                files += partFiles;
                memory += p.PrivateWorkingSet;
                gpuMemory += (long)bytes;
                parts.Add(new PartUse(Math.Round(partCpu, 2), p.PrivateWorkingSet, 0, (long)bytes, Math.Round(partFiles)));
                if (usage.EnginesByPid.TryGetValue(p.Pid, out var mine))
                    foreach (var e in mine.Where(e => !GpuCounters.IsVideo(e.Key))) engines[e.Key] = engines.GetValueOrDefault(e.Key) + e.Value;
            }
            double gpu = engines.Count == 0 ? 0 : Math.Min(100, engines.Values.Max());
            if (gpu > 0)
            {
                string busiest = engines.MaxBy(e => e.Value).Key;
                foreach (var (p, i) in app.Select((p, i) => (p, i)))
                    if (usage.EnginesByPid.TryGetValue(p.Pid, out var mine) && mine.TryGetValue(busiest, out double use) && use > 0) parts[i] = parts[i] with { Gpu = Math.Round(use, 2) };
            }
            var since = app.Where(p => _stuck.ContainsKey(p.Pid)).Select(p => (DateTime?)_stuck[p.Pid]).Min();
            apps.Add(new AppUsage(app.Key.Name, app.Key.Group, app.Count(), Math.Min(100, appCpu), memory, gpu, gpuMemory)
            {
                Pids = app.Select(p => new ProcessRef(p.Pid, p.CreateTime)).ToList(),
                Parts = parts,
                StuckSince = (DateTime.Now - since)?.TotalSeconds >= 10 ? since : null,
                Files = Math.Round(files),
                Path = Grouping.IconFile(app.Key, app.Select(p => factsOf[p.Pid]).ToList(), windows)
            });
        }

        _before = now.ToDictionary(p => p.Pid);
        _idle = idle;
        _total = total;
        return new Snapshot(DateTime.Now, cpu, (long)used, (long)installed, Math.Max(0, (long)used - apps.Sum(a => a.Memory)),
            _gpu?.Name, usage.Percent, (long)usage.UsedBytes, (long)(_gpu?.DedicatedBytes ?? 0), _gpu?.TemperatureC, apps) { Drives = _activity?.Drives() ?? [], Network = _activity?.Network(), FullScreen = fullScreen, GpuVideo = usage.VideoPercent };
    }

    public void Dispose()
    {
        _processes.Dispose();
        _counters?.Dispose();
        _activity?.Dispose();
    }
}
