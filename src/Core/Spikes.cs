#nullable enable
namespace TaskManager.Core;

/// <summary>Drives is all of them together, and Drive the one picked in the window. The numbers are saved, so their order must stay.</summary>
public enum Metric { Cpu, Gpu, GpuMemory, Memory, Download, Upload, Drives, Drive }

public static class Metrics
{
    /// <summary>The columns of each page.</summary>
    public static readonly Metric[] Main = [Metric.Cpu, Metric.Gpu, Metric.GpuMemory, Metric.Memory],
        Activity = [Metric.Download, Metric.Upload, Metric.Drives, Metric.Drive];
}

/// <summary>Peak is a percentage for CPU and GPU, bytes for the two kinds of memory,
/// bytes a second for the network, and how busy the drive was, in percent. App is empty when it isn't known.</summary>
public sealed record Spike(DateTime Start, Metric Metric, string App, AppGroup Group, double Peak, bool Active)
{
    /// <summary>When use dropped again. Null while it lasts, and for spikes saved before this was kept.</summary>
    public DateTime? End { get; init; }

    /// <summary>"Drive C", for a busy drive.</summary>
    public string? Drive { get; init; }

    /// <summary>For an app that got in the way of a full-screen one: that one, and how much it was using itself.</summary>
    public string? FullScreen { get; init; }
    public double? FullScreenUse { get; init; }

    /// <summary>The app is the likely one, not a measured one.</summary>
    public bool Guess { get; init; }

    /// <summary>The app often does this. It is kept for the list and its weekly graph, but isn't worth a warning.</summary>
    public bool Usual { get; init; }

    /// <summary>The program file with the app's icon, for when the app has closed.</summary>
    public string? Path { get; init; }
}

/// <summary>Spots sustained high use and names the app whose use rose most when it began.</summary>
public sealed class SpikeDetector
{
    // Starting values from the plan, to be tuned.
    public const double PercentLimit = 80, MemoryLimit = 90, Hold = 5, EndMargin = 10;
    // Something competing with a game: another app using this much by itself, for this long, while the app that
    // fills the screen uses this much too. Not an app that has only just started, which may be the next game.
    public const double RivalLimit = 25, RivalHold = 10;
    private static readonly TimeSpan RivalAge = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FullScreenRest = TimeSpan.FromMinutes(10);
    private const double Lookback = 60;

    private sealed class State
    {
        public DateTime? AboveSince, BelowSince;
        public bool AlreadyHigh; // was high at the first reading, so nothing says when it began or who caused it
        public Spike? Current;
        public bool Rival; // Current is an app competing with a game, judged by its own use
        public readonly Dictionary<string, DateTime> Rivals = new(); // apps over that limit, and since when
        public readonly HashSet<string> OldRivals = []; // those that were at the first reading
    }

    private readonly State[] _states = [new(), new(), new(), new()];
    private readonly LinkedList<Snapshot> _recent = new();
    // Apps that fill a whole screen, or did in the last ten minutes, and when they last did. Being busy is normal
    // for a game, so these make no CPU or GPU spike, and what they use is left out of the total.
    private readonly Dictionary<string, DateTime> _fullScreen = new();
    private readonly HashSet<string> _filledOnce = []; // since they opened

    /// <summary>Says whether an app is often this busy. Its use is then not a spike.</summary>
    public Func<string, Metric, double, bool>? IsUsual { get; set; }

    /// <summary>The spikes happening now.</summary>
    public IEnumerable<Spike> Active => _states.Where(s => s.Current != null).Select(s => s.Current!);

    /// <summary>Returns every spike that started, grew or ended with this reading.</summary>
    public List<Spike> Add(Snapshot now)
    {
        var changed = new List<Spike>();
        // After sleep or a long gap, old readings say nothing about what is happening now.
        if (_recent.Last != null && (now.Time - _recent.Last.Value.Time).TotalSeconds is > 30 or < 0)
        {
            var last = _recent.Last.Value.Time;
            _recent.Clear();
            foreach (var s in _states)
            {
                if (s.Current != null) changed.Add(s.Current with { Active = false, End = last });
                s.Current = null;
                s.AboveSince = s.BelowSince = null;
                s.AlreadyHigh = false;
                s.Rivals.Clear();
                s.OldRivals.Clear();
            }
        }
        _recent.AddLast(now);
        while ((now.Time - _recent.First!.Value.Time).TotalSeconds > Lookback + Hold) _recent.RemoveFirst();

        if (now.FullScreen != null)
        {
            _fullScreen[now.FullScreen] = now.Time;
            _filledOnce.Add(now.FullScreen);
        }
        var open = now.Apps.Select(a => a.Name).ToHashSet();
        _filledOnce.RemoveWhere(name => !open.Contains(name));
        var over = _fullScreen.Where(f => now.Time - f.Value > FullScreenRest || !open.Contains(f.Key)).Select(f => f.Key).ToList();
        foreach (string name in over) _fullScreen.Remove(name);

        foreach (var metric in Metrics.Main)
        {
            var state = _states[(int)metric];
            bool work = metric is Metric.Cpu or Metric.Gpu;
            if (work && Rival(now, metric, state, changed)) continue;

            double percent = work ? Rest(now, metric) : Percent(now, metric), limit = work ? PercentLimit : MemoryLimit;
            if (work && over.Count > 0 && percent >= limit)
            {
                // The game counts again. If it still keeps the total high, that is nothing new.
                if (state.Current != null) changed.Add(state.Current with { Active = false, End = now.Time });
                state.Current = null;
                state.AboveSince = null;
                state.AlreadyHigh = true;
            }
            if (_recent.Count == 1 && percent >= limit) state.AlreadyHigh = true;
            if (percent < limit - EndMargin) state.AlreadyHigh = false;
            if (state.AlreadyHigh) continue;
            if (state.Current == null)
            {
                if (percent < limit) { state.AboveSince = null; continue; }
                state.AboveSince ??= now.Time;
                if ((now.Time - state.AboveSince.Value).TotalSeconds < Hold) continue;
                state.Current = Begin(metric, state.AboveSince.Value);
                state.BelowSince = null;
                if (state.Current != null) changed.Add(state.Current);
                continue;
            }
            Continue(now, state, work ? percent : Value(now, metric), percent >= limit - EndMargin, changed);
        }
        return changed;
    }

    // Keeps the peak, and ends the spike once use has been lower for a while.
    private static void Continue(Snapshot now, State state, double value, bool high, List<Spike> changed)
    {
        if (value > state.Current!.Peak) changed.Add(state.Current = state.Current with { Peak = value });
        if (high) { state.BelowSince = null; return; }
        state.BelowSince ??= now.Time;
        if ((now.Time - state.BelowSince.Value).TotalSeconds < Hold) return;
        changed.Add(state.Current with { Active = false, End = state.BelowSince });
        state.Current = null;
        state.AboveSince = null;
    }

    // An app competing with the game on the screen. True while one is being recorded.
    private bool Rival(Snapshot now, Metric metric, State state, List<Spike> changed)
    {
        if (state.Current != null)
        {
            if (!state.Rival) return false;
            double use = now.Apps.Where(a => a.Name == state.Current.App).Sum(a => Value(a, metric));
            Continue(now, state, use, use >= RivalLimit - EndMargin && !_fullScreen.ContainsKey(state.Current.App), changed);
            return true;
        }
        state.Rival = false;
        double game = now.FullScreen == null ? 0 : now.Apps.Where(a => a.Name == now.FullScreen).Sum(a => Value(a, metric));
        var rivals = now.Apps.Where(a => Value(a, metric) >= RivalLimit && !_filledOnce.Contains(a.Name)).ToList();
        if (_recent.Count == 1) state.OldRivals.UnionWith(rivals.Select(a => a.Name));
        state.OldRivals.RemoveWhere(name => !now.Apps.Any(a => a.Name == name && Value(a, metric) >= RivalLimit - EndMargin));
        rivals = game < RivalLimit ? [] : rivals.Where(a => !state.OldRivals.Contains(a.Name) && Age(now, a) >= RivalAge).ToList();
        foreach (string gone in state.Rivals.Keys.Except(rivals.Select(a => a.Name)).ToList()) state.Rivals.Remove(gone);
        foreach (var a in rivals) state.Rivals.TryAdd(a.Name, now.Time);

        var cause = rivals.Where(a => (now.Time - state.Rivals[a.Name]).TotalSeconds >= RivalHold).MaxBy(a => Value(a, metric));
        if (cause == null) return false;
        var since = state.Rivals[cause.Name];
        var uses = _recent.Where(s => s.Time >= since).Select(s => s.Apps.Where(a => a.Name == cause.Name).Sum(a => Value(a, metric))).ToList();
        if (IsUsual?.Invoke(cause.Name, metric, uses.Average()) == true) return false;
        state.Current = new Spike(since, metric, cause.Name, cause.Group, uses.Max(), true) { FullScreen = now.FullScreen, FullScreenUse = Math.Round(game, 1), Path = cause.Path };
        state.Rival = true;
        state.BelowSince = null;
        changed.Add(state.Current);
        return true;
    }

    // How long ago the app's first process started.
    private static TimeSpan Age(Snapshot now, AppUsage a) =>
        a.Pids.Count == 0 ? TimeSpan.MaxValue : now.Time - DateTime.FromFileTime(a.Pids.Min(p => p.Created));

    // The total without the apps that fill the screen.
    private double Rest(Snapshot s, Metric metric) =>
        Math.Max(0, Percent(s, metric) - s.Apps.Where(a => _fullScreen.ContainsKey(a.Name)).Sum(a => Value(a, metric)));

    private Spike? Begin(Metric metric, DateTime since)
    {
        var before = _recent.Where(s => s.Time < since).ToList();
        var during = _recent.Where(s => s.Time >= since).ToList();
        var normal = Average(before, metric);
        bool work = metric is Metric.Cpu or Metric.Gpu;
        AppUsage? cause = null;
        double most = double.MinValue, usage = 0;
        foreach (var (key, use) in Average(during, metric))
        {
            double rise = use.Value - (normal.TryGetValue(key, out var old) ? old.Value : 0);
            if (rise <= most || (work && _fullScreen.ContainsKey(key))) continue;
            most = rise;
            cause = use.App;
            usage = use.Value;
        }
        if (cause == null) return null;
        // Full memory gets in the way of everything else, so it is kept even when an app does it every day.
        bool usual = IsUsual?.Invoke(cause.Name, metric, usage) == true;
        return usual && work ? null
            : new Spike(since, metric, cause.Name, cause.Group, during.Max(s => work ? Rest(s, metric) : Value(s, metric)), true) { Usual = usual, Path = cause.Path };
    }

    private static Dictionary<string, (AppUsage App, double Value)> Average(List<Snapshot> readings, Metric metric)
    {
        var sums = new Dictionary<string, (AppUsage App, double Value)>();
        foreach (var app in readings.SelectMany(r => r.Apps))
            sums[app.Name] = (app, Value(app, metric) / readings.Count + (sums.TryGetValue(app.Name, out var s) ? s.Value : 0));
        return sums;
    }

    /// <summary>What an app uses, or not a number when that can't be read.</summary>
    public static double Value(AppUsage a, Metric metric) => metric switch
    {
        Metric.Cpu => a.Cpu, Metric.Gpu => a.Gpu, Metric.GpuMemory => a.GpuMemory, Metric.Memory => a.Memory,
        Metric.Download => a.Down ?? double.NaN, Metric.Upload => a.Up ?? double.NaN,
        Metric.Drives => a.OnDrives?.Values.Sum() ?? a.Files, _ => a.OnPicked ?? double.NaN
    };

    public static double Value(Snapshot s, Metric metric) => metric switch
    {
        Metric.Cpu => s.Cpu, Metric.Gpu => s.Gpu, Metric.GpuMemory => s.GpuMemoryUsed, Metric.Memory => s.MemoryUsed,
        Metric.Download => s.Network?.Down ?? 0, Metric.Upload => s.Network?.Up ?? 0, Metric.Drives => s.Drives.Sum(d => d.Rate), _ => s.Picked?.Rate ?? 0
    };

    /// <summary>All there is of it on this PC: 100 for CPU and GPU, and the installed bytes for memory.
    /// For the network and drives, an amount that counts as a lot.</summary>
    public static double Total(Snapshot s, Metric metric) => metric switch
    {
        Metric.Cpu or Metric.Gpu => 100, Metric.GpuMemory => s.GpuMemoryTotal, Metric.Memory => s.MemoryTotal,
        Metric.Download => 60e6 / 8, Metric.Upload => 12e6 / 8, _ => 60 * 1048576.0
    };

    /// <summary>Too little to matter: shown as 0% or 1%, or under 1% of the memory.</summary>
    public static bool IsIdle(Snapshot s, Metric metric, double value) =>
        !(value >= (metric is Metric.Cpu or Metric.Gpu ? 1.5 : metric is Metric.Download or Metric.Upload ? 0.05e6 / 8 : metric >= Metric.Drives ? 52429 : Total(s, metric) / 100));

    public static double Percent(Snapshot s, Metric metric) => metric switch
    {
        Metric.Cpu => s.Cpu,
        Metric.Gpu => s.Gpu,
        Metric.GpuMemory => s.GpuMemoryTotal > 0 ? 100.0 * s.GpuMemoryUsed / s.GpuMemoryTotal : 0,
        _ => 100.0 * s.MemoryUsed / Math.Max(1, s.MemoryTotal)
    };
}
