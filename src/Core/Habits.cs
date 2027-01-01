#nullable enable
namespace TaskManager.Core;

public enum NoticeKind { Unusual, Growing }

/// <summary>
/// Something about one app worth telling the person, for as long as it lasts. Value and Normal are percentages
/// for CPU and GPU and bytes for memory. For growing memory, Normal is what the app used when the climb began.
/// </summary>
public sealed record Notice(DateTime Start, NoticeKind Kind, Metric Metric, string App, AppGroup Group, double Value, double Normal);

/// <summary>How many minutes one app spent at each level of use on one day.</summary>
public sealed record HabitRow(int Day, string App, Metric Metric, ushort[] Minutes);

/// <summary>Learns how much each app normally uses, and notices when one goes far above that or keeps taking memory.</summary>
public sealed class Habits
{
    // Unusual: over twice the app's own high end for this many minutes in a row, and big enough to matter.
    public const int DaysToLearn = 3, MinutesToLearn = 120, KeepDays = 30, UnusualMinutes = 3;
    private const double Factor = 2, EndFactor = 1.5;
    // Growing: the lowest point of every ten minutes is above the one before, for an hour and a half.
    public const int BlockMinutes = 10, Blocks = 9;
    private const double MB = 1024.0 * 1024, GB = 1024 * MB;
    private const double GrownBytes = 200 * MB, GrownPart = 0.2;

    private const int Levels = 64;
    private static readonly Metric[] Learned = [.. Metrics.Main, Metric.Download, Metric.Upload];

    private sealed class Sum { public readonly double[] Use = new double[8]; public int Processes; public AppGroup Group; }
    private sealed class Climb { public readonly List<(double Memory, int Processes)> Minutes = []; }

    private readonly Dictionary<(string App, Metric Metric), SortedDictionary<int, ushort[]>> _days = new();
    private readonly HashSet<(int Day, string App, Metric Metric)> _changed = [];
    private readonly Dictionary<(string App, Metric Metric), (int Over, int Under)> _streaks = new();
    private readonly Dictionary<(string App, NoticeKind Kind, Metric Metric), Notice> _notices = new();
    private readonly Dictionary<string, Climb> _climbs = new();
    private Dictionary<string, Sum> _minute = new();
    private int _readings;
    private DateTime _minuteStart, _last;

    public List<Notice> Notices => _notices.Values.OrderByDescending(n => n.Start).ToList();

    public void Load(IEnumerable<HabitRow> rows)
    {
        foreach (var r in rows.Where(r => r.Minutes.Length == Levels)) Days(r.App, r.Metric)[r.Day] = r.Minutes;
    }

    /// <summary>What has changed since the last call, for saving.</summary>
    public List<HabitRow> TakeChanges()
    {
        var rows = _changed.Select(c => new HabitRow(c.Day, c.App, c.Metric, _days[(c.App, c.Metric)][c.Day])).ToList();
        _changed.Clear();
        return rows;
    }

    public void Add(Snapshot s)
    {
        // After sleep, or a change of the clock, the unfinished minute means nothing.
        if (_last == default || (s.Time - _last).TotalSeconds is > 30 or < 0)
        {
            if (_last != default && (s.Time - _last).TotalMinutes is > 5 or < 0) { _climbs.Clear(); _streaks.Clear(); _notices.Clear(); }
            Begin(s.Time);
        }
        _last = s.Time;
        foreach (var a in s.Apps)
        {
            if (!_minute.TryGetValue(a.Name, out var sum)) _minute[a.Name] = sum = new Sum();
            foreach (var m in Learned) sum.Use[(int)m] += SpikeDetector.Value(a, m);
            sum.Processes += a.Processes;
            sum.Group = a.Group;
        }
        _readings++;

        // A closed app has nothing left to warn about.
        var running = s.Apps.Select(a => a.Name).ToHashSet();
        foreach (var key in _notices.Keys.Where(k => !running.Contains(k.App)).ToList()) _notices.Remove(key);
        foreach (string gone in _climbs.Keys.Where(k => !running.Contains(k)).ToList()) _climbs.Remove(gone);
        foreach (var key in _streaks.Keys.Where(k => !running.Contains(k.App)).ToList()) _streaks.Remove(key);

        if ((s.Time - _minuteStart).TotalSeconds < 60) return;
        foreach (var (app, sum) in _minute.Where(x => running.Contains(x.Key))) Finish(s, app, sum);
        Begin(s.Time);
    }

    private void Begin(DateTime time)
    {
        _minute = new();
        _readings = 0;
        _minuteStart = time;
    }

    private void Finish(Snapshot s, string app, Sum sum)
    {
        int day = DateOnly.FromDateTime(s.Time).DayNumber;
        foreach (var m in Learned)
        {
            double use = sum.Use[(int)m] / _readings;
            if (double.IsNaN(use)) continue; // not measured
            if (m < Metric.Download) CheckUnusual(s, app, sum.Group, m, use);

            var days = Days(app, m);
            if (!days.TryGetValue(day, out var minutes)) days[day] = minutes = new ushort[Levels];
            int level = Level(m, use);
            if (minutes[level] < ushort.MaxValue) minutes[level]++;
            _changed.Add((day, app, m));
            while (days.Count > 0 && days.Keys.First() < day - KeepDays) days.Remove(days.Keys.First());
        }
        CheckGrowing(s, app, sum.Group, sum.Use[(int)Metric.Memory] / _readings, (double)sum.Processes / _readings);
    }

    private static double WorthMentioning(Snapshot s, Metric m) => m switch
    {
        Metric.Cpu => 15, Metric.Gpu => 25, Metric.GpuMemory => Math.Max(1.5 * GB, s.GpuMemoryTotal * 0.08), _ => Math.Max(1.5 * GB, s.MemoryTotal * 0.05)
    };

    private void CheckUnusual(Snapshot s, string app, AppGroup group, Metric m, double use)
    {
        var key = (app, NoticeKind.Unusual, m);
        var (over, under) = _streaks.GetValueOrDefault((app, m));
        bool active = _notices.ContainsKey(key);
        if (!active && use < WorthMentioning(s, m)) { _streaks.Remove((app, m)); return; }
        if (Normal(app, m) is not { } normal) return;

        over = use > normal.High * Factor && use >= WorthMentioning(s, m) ? over + 1 : 0;
        under = use < normal.High * EndFactor || use < WorthMentioning(s, m) * 0.8 ? under + 1 : 0;
        _streaks[(app, m)] = (over, under);
        if (active && under >= 2) _notices.Remove(key);
        else if (active) _notices[key] = _notices[key] with { Value = use };
        else if (over >= UnusualMinutes) _notices[key] = new Notice(s.Time.AddMinutes(-over), NoticeKind.Unusual, m, app, group, use, normal.Typical);
    }

    private void CheckGrowing(Snapshot s, string app, AppGroup group, double memory, double processes)
    {
        if (app == "Memory compression") return; // it grows whenever Windows tidies up
        if (!_climbs.TryGetValue(app, out var climb)) _climbs[app] = climb = new Climb();
        var minutes = climb.Minutes;
        minutes.Add((memory, (int)Math.Round(processes)));
        if (minutes.Count > BlockMinutes * Blocks) minutes.RemoveAt(0);
        if (minutes.Count < BlockMinutes * Blocks) return;

        var key = (app, NoticeKind.Growing, Metric.Memory);
        var lows = minutes.Chunk(BlockMinutes).Select(c => c.Min(x => x.Memory)).ToArray();
        if (_notices.TryGetValue(key, out var notice))
        {
            // Over once it has given a good part back, or stopped climbing for half an hour.
            bool over = memory < notice.Normal + (notice.Value - notice.Normal) * 0.6 || lows[^1] <= lows[^4] * 1.01;
            if (over) _notices.Remove(key);
            else _notices[key] = notice with { Value = Math.Max(notice.Value, memory) };
            return;
        }
        bool climbing = true;
        for (int i = 1; i < lows.Length; i++) climbing &= lows[i] > lows[i - 1] + 2 * MB;
        double grown = lows[^1] - lows[0];
        // Opening more tabs or projects adds processes. A leak grows inside the ones already there.
        bool sameSize = minutes[^1].Processes <= Math.Max(minutes[0].Processes * 1.25, minutes[0].Processes + 1);
        if (climbing && sameSize && grown >= Math.Max(GrownBytes, lows[0] * GrownPart))
            _notices[key] = new Notice(s.Time.AddMinutes(-minutes.Count), NoticeKind.Growing, Metric.Memory, app, group, memory, minutes[0].Memory);
    }

    /// <summary>The app's typical use and the high end of its normal range, or null until it is known well enough.</summary>
    public (double Typical, double High)? Normal(string app, Metric m)
    {
        if (!_days.TryGetValue((app, m), out var days) || days.Count < DaysToLearn) return null;
        var total = new long[Levels];
        foreach (var day in days.Values) for (int i = 0; i < Levels; i++) total[i] += day[i];
        long all = total.Sum();
        if (all < MinutesToLearn) return null;
        return (Quantile(m, total, all * 0.5), Quantile(m, total, all * 0.95));
    }

    /// <summary>True for an app that is often this busy, such as a game, so it isn't reported as a spike every time.</summary>
    public bool IsUsual(string app, Metric m, double use) => Normal(app, m) is { } n && use <= n.High * 1.2;

    private SortedDictionary<int, ushort[]> Days(string app, Metric m)
    {
        if (!_days.TryGetValue((app, m), out var days)) _days[(app, m)] = days = new();
        return days;
    }

    // Four levels for each doubling, starting at 0.1%, 1 MB or 4 KB a second, so a level is never more than a fifth wide.
    private static double Unit(Metric m) => m is Metric.Cpu or Metric.Gpu ? 0.1 : m < Metric.Download ? MB : 4000;
    private static int Level(Metric m, double use) => use <= Unit(m) ? 0 : Math.Min(Levels - 1, 1 + (int)(4 * Math.Log2(use / Unit(m))));

    private static double Quantile(Metric m, long[] minutes, double count)
    {
        long sum = 0;
        for (int i = 0; i < Levels; i++)
            if ((sum += minutes[i]) >= count) return i == 0 ? 0 : Unit(m) * Math.Pow(2, (i - 0.5) / 4);
        return 0;
    }
}
