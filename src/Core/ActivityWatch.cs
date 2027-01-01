#nullable enable
namespace TaskManager.Core;

/// <summary>Decides when a busy drive, a lot of network traffic or a lost connection is worth mentioning.</summary>
public sealed class ActivityWatch
{
    // Starting values from the plan, to be tuned.
    public const double BusyLimit = 90, BusyEnd = 80, SlowMs = 50, Hold = 10, EndHold = 5;
    public const double DisconnectedAfter = 5, NoInternetAfter = 15, NoAnswerAfter = 20, QuietAfterWake = 30;
    // Download and upload, in bytes a second: the limit until normal use is known, and the least worth mentioning after that.
    private const double Mbps = 1e6 / 8;
    private static double UnknownLimit(Metric m) => m == Metric.Download ? 200 * Mbps : 20 * Mbps;
    private static double Enough(Metric m) => m == Metric.Download ? 50 * Mbps : 10 * Mbps;

    /// <summary>The name that the whole PC's network use is learned under.</summary>
    public const string Everything = "(the whole PC)";

    private sealed class State { public DateTime? Above, Below; public Spike? Current; public bool AlreadyHigh; public double Limit; }

    private readonly Dictionary<string, State> _states = new();
    private readonly LinkedList<Snapshot> _recent = new();
    private DateTime _started, _offSince, _limitedSince;
    private NetworkState _state;
    private DateTime _stateSince;

    /// <summary>The high end of what an app normally downloads or uploads, or null while that isn't known.</summary>
    public Func<string, Metric, double?>? NormalHigh { get; set; }
    public Func<bool> AirplaneMode { get; set; } = ActivityReader.AirplaneMode;

    /// <summary>Returns the reading with what was worked out from it, and every spike that started, grew or ended.</summary>
    public (Snapshot Reading, List<Spike> Changed) Add(Snapshot s)
    {
        var changed = new List<Spike>();
        if (_recent.Last != null && (s.Time - _recent.Last.Value.Time).TotalSeconds is > 30 or < 0)
        {
            changed.AddRange(_states.Values.Where(x => x.Current != null).Select(x => x.Current! with { Active = false, End = _recent.Last.Value.Time }));
            _states.Clear();
            _recent.Clear();
        }
        if (_recent.Count == 0) (_started, _offSince, _limitedSince, _state) = (s.Time, default, default, NetworkState.Working);
        bool first = _recent.Count == 0;
        _recent.AddLast(s);
        while ((s.Time - _recent.First!.Value.Time).TotalSeconds > NoAnswerAfter + 1) _recent.RemoveFirst();

        var drives = s.Drives.Select(d => d with { Likely = s.AppsMeasured ? null : Likely(d), Slow = Slow(d) }).ToList();
        s = s with { Drives = drives, Network = s.Network == null ? null : Judge(s, s.Network) };

        for (int i = 0; i < drives.Count; i++)
        {
            var d = drives[i];
            Follow("drive" + d.Disk, d.Busy, BusyLimit, BusyEnd, since =>
            {
                var app = s.AppsMeasured ? Heaviest(a => a.OnDrives?.GetValueOrDefault(d.Letters) ?? 0) : s.Apps.FirstOrDefault(a => a.Name == d.Likely);
                // Spikes are kept by start time, so two drives must not start at exactly the same one.
                return new Spike(since.AddTicks(d.Disk), Metric.Drive, app?.Name ?? "", app?.Group ?? AppGroup.Windows, 0, true) { Drive = d.Name, Guess = !s.AppsMeasured, Path = app?.Path };
            });
        }
        foreach (string gone in _states.Keys.Where(k => k.StartsWith("drive") && drives.All(d => "drive" + d.Disk != k)).ToList())
        {
            if (_states[gone].Current is { } spike) changed.Add(spike with { Active = false, End = s.Time });
            _states.Remove(gone);
        }

        foreach (var m in new[] { Metric.Download, Metric.Upload })
        {
            if (s.Network == null) break;
            double Rate(AppUsage a) => (m == Metric.Download ? a.Down : a.Up) ?? 0;
            var app = s.AppsMeasured ? Heaviest(Rate) : null;
            double total = SpikeDetector.Value(s, m), use = app == null ? total : Rate(s.Apps.FirstOrDefault(a => a.Name == app.Name && a.Group == app.Group) ?? app);
            double limit = NormalHigh?.Invoke(app?.Name ?? Everything, m) is { } high ? Math.Max(Enough(m), high * 2) : UnknownLimit(m);
            string key = m.ToString();
            if (_states.TryGetValue(key, out var running) && running.Current != null) (limit, use) = (running.Limit, total);
            Follow(key, use, limit, limit * 0.7, since => new Spike(since, m, app?.Name ?? "", app?.Group ?? AppGroup.Windows, 0, true) { Path = app?.Path });
        }
        return (s, changed);

        void Follow(string key, double value, double limit, double end, Func<DateTime, Spike> begin)
        {
            if (!_states.TryGetValue(key, out var x)) _states[key] = x = new State();
            if (first && value >= limit) x.AlreadyHigh = true;
            if (value < end) x.AlreadyHigh = false;
            if (x.AlreadyHigh) return;
            if (x.Current == null)
            {
                if (value < limit) { x.Above = null; return; }
                x.Above ??= s.Time;
                if ((s.Time - x.Above.Value).TotalSeconds < Hold) return;
                x.Current = begin(x.Above.Value) with { Peak = value };
                (x.Limit, x.Below) = (limit, null);
                changed.Add(x.Current);
                return;
            }
            if (value > x.Current.Peak) changed.Add(x.Current = x.Current with { Peak = value });
            if (value >= end) { x.Below = null; return; }
            x.Below ??= s.Time;
            if ((s.Time - x.Below.Value).TotalSeconds < EndHold) return;
            changed.Add(x.Current with { Active = false, End = x.Below });
            (x.Current, x.Above) = (null, null);
        }
    }

    private List<Snapshot> Last(double seconds) => _recent.Where(r => (_recent.Last!.Value.Time - r.Time).TotalSeconds <= seconds).ToList();

    private AppUsage? Heaviest(Func<AppUsage, double> use) =>
        Last(Hold).SelectMany(r => r.Apps).GroupBy(a => (a.Group, a.Name)).Select(g => (App: g.Last(), Use: g.Sum(use)))
            .Where(x => x.Use > 0).OrderByDescending(x => x.Use).Select(x => x.App).FirstOrDefault();

    // What an app reads and writes is known only for all drives together. That points to one app
    // when this drive does most of the work and the app does most of the reading and writing.
    private string? Likely(DriveUse d)
    {
        var last = Last(Hold);
        double here = last.Sum(r => r.Drives.FirstOrDefault(x => x.Disk == d.Disk)?.Rate ?? 0), everywhere = last.Sum(r => r.Drives.Sum(x => x.Rate));
        if (here / last.Count < 1 << 20 || here < everywhere * 0.6) return null;
        var apps = last.SelectMany(r => r.Apps).GroupBy(a => a.Name).Select(g => (Name: g.Key, Use: g.Sum(a => a.Files))).OrderByDescending(x => x.Use).ToList();
        double all = apps.Sum(a => a.Use);
        return apps.Count > 0 && apps[0].Use >= all * 0.5 && apps[0].Use >= here * 0.3 ? apps[0].Name : null;
    }

    private bool Slow(DriveUse d)
    {
        var waits = Last(Hold).Select(r => r.Drives.FirstOrDefault(x => x.Disk == d.Disk)?.WaitMs ?? 0).ToList();
        return waits.Average() > SlowMs;
    }

    private NetworkUse Judge(Snapshot s, NetworkUse n)
    {
        bool off = n.Adapter == null && !AirplaneMode();
        if (!off) _offSince = default; else if (_offSince == default) _offSince = s.Time;
        if (!n.Limited || n.Adapter == null) _limitedSince = default; else if (_limitedSince == default) _limitedSince = s.Time;

        var state = NetworkState.Working;
        DateTime since = default;
        var window = Last(NoAnswerAfter);
        var sending = window.Where(r => r.Network?.Sent > 0).ToList();
        if (off && (s.Time - _offSince).TotalSeconds >= DisconnectedAfter) (state, since) = (NetworkState.Disconnected, _offSince);
        else if (off) (state, since) = (_state == NetworkState.Disconnected ? _state : NetworkState.Working, _offSince);
        else if (n.Adapter == null || (s.Time - _started).TotalSeconds < QuietAfterWake) { }
        // Windows is sometimes wrong about this, so data that still arrives counts for more.
        else if (_limitedSince != default && (s.Time - _limitedSince).TotalSeconds >= NoInternetAfter
            && Last(NoInternetAfter).Average(r => r.Network?.Down ?? 0) < 0.1 * Mbps) (state, since) = (NetworkState.NoInternet, _limitedSince);
        else if (window.All(r => r.Network?.Adapter != null) && (s.Time - window[0].Time).TotalSeconds >= NoAnswerAfter - 1.5
            && window.Sum(r => r.Network!.Received) < 1000 && window.Sum(r => r.Network!.Sent) > 2000 && sending.Count * 2 >= window.Count)
            (state, since) = (NetworkState.NoAnswer, window[0].Time);

        if (state != _state) (_state, _stateSince) = (state, since);
        return n with { State = _state, Since = _stateSince };
    }
}
