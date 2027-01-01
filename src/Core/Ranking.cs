#nullable enable
namespace TaskManager.Core;

/// <summary>
/// Decides the order apps are shown in, so that it stays put. Each app keeps the value it was last ranked
/// by until its recent average has been clearly different for a while. Small wobbles never move anything.
/// </summary>
public sealed class Ranking
{
    public const double Hold = 5, FastHold = 2, NewAppDelay = 5;
    private const double GB = 1024.0 * 1024 * 1024;
    private static readonly Metric[] All = Enum.GetValues<Metric>();

    private sealed class Track
    {
        public DateTime FirstSeen;
        public bool Settled;
        public readonly double[] Average = new double[8], Ranked = new double[8];
        public readonly DateTime?[] ChangedSince = new DateTime?[8];
    }

    private readonly Dictionary<string, Track> _apps = new();
    private readonly Dictionary<Metric, List<string>> _top = All.ToDictionary(m => m, _ => new List<string>());
    private bool _started;

    // Differences smaller than this are never worth moving a row for.
    private static double Floor(Metric m) => m is Metric.Cpu or Metric.Gpu ? 1 : m < Metric.Download ? 0.05 * GB : m < Metric.Drives ? 0.1e6 / 8 : 0.1 * 1048576;
    // Differences this big should show quickly.
    private static double Big(Metric m) => m is Metric.Cpu or Metric.Gpu ? 10 : m < Metric.Download ? 1 * GB : m < Metric.Drives ? 10e6 / 8 : 20 * 1048576;

    public void Add(Snapshot s)
    {
        var now = s.Apps.GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.ToList());
        foreach (string gone in _apps.Keys.Where(k => !now.ContainsKey(k)).ToList()) _apps.Remove(gone);
        foreach (var (name, parts) in now)
        {
            bool known = _apps.TryGetValue(name, out var t);
            if (!known) _apps[name] = t = new Track { FirstSeen = s.Time, Settled = !_started };
            // Helpers that live for a second or two would only flash by, unless they are working hard.
            t!.Settled |= (s.Time - t.FirstSeen).TotalSeconds >= NewAppDelay || parts.Sum(a => a.Cpu) >= 10;
            foreach (var m in All)
            {
                int i = (int)m;
                double value = parts.Sum(a => SpikeDetector.Value(a, m));
                if (double.IsNaN(value)) value = 0;
                t.Average[i] = known ? t.Average[i] * 0.82 + value * 0.18 : value; // about ten seconds
                if (!known) { t.Ranked[i] = value; continue; }

                double difference = Math.Abs(t.Average[i] - t.Ranked[i]);
                if (difference < Math.Max(Floor(m), t.Ranked[i] * 0.25)) { t.ChangedSince[i] = null; continue; }
                t.ChangedSince[i] ??= s.Time;
                if ((s.Time - t.ChangedSince[i]!.Value).TotalSeconds < (difference >= Big(m) ? FastHold : Hold)) continue;
                t.Ranked[i] = t.Average[i];
                t.ChangedSince[i] = null;
            }
        }
        _started = true;

        foreach (var m in All)
        {
            var before = _top[m];
            _top[m] = _apps.Where(a => a.Value.Settled)
                .OrderByDescending(a => Rank(a.Key, m))
                .ThenBy(a => before.IndexOf(a.Key) is >= 0 and var place ? place : int.MaxValue) // ties go to whoever is already shown
                .ThenByDescending(a => Rank(a.Key, m >= Metric.Download ? Metric.Drives : Metric.Memory))
                .ThenBy(a => a.Key).Take(3).Select(a => a.Key).ToList();
        }
    }

    /// <summary>Starts over for one column, after the window has picked another drive.</summary>
    public void Restart(Metric m, Snapshot s)
    {
        foreach (var (name, t) in _apps)
        {
            double value = s.Apps.Where(a => a.Name == name).Sum(a => SpikeDetector.Value(a, m));
            t.Average[(int)m] = t.Ranked[(int)m] = double.IsNaN(value) ? 0 : value;
            t.ChangedSince[(int)m] = null;
        }
    }

    /// <summary>False for an app that only just appeared.</summary>
    public bool IsSettled(string app) => _apps.TryGetValue(app, out var t) && t.Settled;

    public double Rank(string app, Metric m) =>
        _apps.TryGetValue(app, out var t) && t.Ranked[(int)m] >= Floor(m) ? t.Ranked[(int)m] : 0;

    /// <summary>The three apps to name in a tile. Always three, if that many are running.</summary>
    public IReadOnlyList<string> Top(Metric m) => _top[m];
}
