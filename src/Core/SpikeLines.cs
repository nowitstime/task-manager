#nullable enable
using System.Globalization;

namespace TaskManager.Core;

/// <summary>A stretch of time the monitor was running.</summary>
public sealed record Session(DateTime Start, DateTime End)
{
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(1);

    /// <summary>Makes the newest session last until now, or begins one after a gap such as sleep. True if it began one.</summary>
    public static bool Extend(List<Session> sessions, DateTime now)
    {
        if (sessions.Count > 0 && now >= sessions[^1].End && now - sessions[^1].End <= Gap)
        {
            sessions[^1] = sessions[^1] with { End = now };
            return false;
        }
        sessions.Add(new Session(now, now));
        return true;
    }
}

/// <summary>What makes two spikes the same line: the app, the reading, and whether it got in the way of a full-screen app.</summary>
public sealed record SpikeKey(string App, Metric Metric, string? Drive, bool Rival)
{
    public static SpikeKey Of(Spike x) => new(x.App, x.Metric, x.Drive, x.FullScreen != null);
}

/// <summary>Every spike of one app and reading, newest first.</summary>
public sealed record SpikeLine(SpikeKey Key, List<Spike> Spikes)
{
    public Spike Last => Spikes[0];
}

/// <summary>Sorts spikes into the lines of the "Last 24 hours" list, and says in words what a week of them shows.</summary>
public static class SpikeLines
{
    public const int Days = 7;
    // A regular time: on this many days, and on most of those the monitor saw, starting within this long of each other.
    private const int LeastDays = 4, LeastSeen = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(90);

    /// <summary>One line for each app and reading of the last 24 hours, latest first. What is still going on has its own
    /// warning, so it isn't counted here. A fast download is normal, and so is the upload that comes with it.</summary>
    public static List<SpikeLine> LastDay(IReadOnlyCollection<Spike> spikes, DateTime now)
    {
        var downloads = spikes.Where(x => x.Metric == Metric.Download).ToList();
        bool Replies(Spike x) => x.Metric == Metric.Upload && downloads.Any(d => d.Start <= (x.End ?? x.Start) && x.Start <= (d.End ?? d.Start));
        return spikes.Where(x => !x.Active && x.Metric != Metric.Download && (x.End ?? x.Start) > now.AddDays(-1) && x.Start <= now && !Replies(x))
            .GroupBy(SpikeKey.Of).Select(g => new SpikeLine(g.Key, g.OrderByDescending(x => x.Start).ToList()))
            .OrderByDescending(l => l.Last.Start).ToList();
    }

    /// <summary>The same line over the seven days of the graph, with what is happening now.</summary>
    public static SpikeLine Week(IEnumerable<Spike> spikes, SpikeKey key, DateTime now) =>
        new(key, spikes.Where(x => SpikeKey.Of(x) == key && (x.End ?? x.Start) >= FirstDay(now)).OrderByDescending(x => x.Start).ToList());

    public static DateTime FirstDay(DateTime now) => now.Date.AddDays(1 - Days);

    /// <summary>The part of a stretch of time that falls on one day, in hours since midnight.</summary>
    public static (double From, double To)? OnDay(DateTime day, DateTime start, DateTime end)
    {
        if (end < day || start >= day.AddDays(1)) return null;
        return (Math.Max(0, (start - day).TotalHours), Math.Min(24, (end - day).TotalHours));
    }

    public static string Length(TimeSpan t) =>
        t.TotalSeconds < 59.5 ? $"{Math.Max(1, t.TotalSeconds):0} sec" : t.TotalMinutes < 59.5 ? $"{t.TotalMinutes:0} min"
        : Math.Round(t.TotalMinutes) is var m && m % 60 == 0 ? $"{m / 60:0} hr" : $"{Math.Floor(m / 60):0} hr {m % 60:0} min";

    /// <summary>When and for how long, for the list: "Up to 23 min, last at 4:20 AM".</summary>
    public static string When(SpikeLine line, DateTime now)
    {
        string at = (line.Last.Start.Date == now.Date ? "" : "yesterday at ") + line.Last.Start.ToString("h:mm tt");
        var lengths = Lengths(line);
        if (line.Spikes.Count == 1) return lengths.Count == 0 ? char.ToUpper(at[0]) + at[1..] : $"{Short(lengths[0])}, {(at.StartsWith('y') ? "" : "at ")}{at}";
        string last = "last " + (at.StartsWith('y') ? "" : "at ") + at;
        return lengths.Count == 0 ? "L" + last[1..] : $"Up to {Short(lengths[^1])}, {last}";
    }

    // The list is narrow, so hours are written as "10.7 hr" there.
    private static string Short(TimeSpan t) => t.TotalMinutes < 59.5 ? Length(t) : $"{t.TotalHours:0.#} hr";

    // Shortest first. Not known for spikes saved before their ends were kept.
    private static List<TimeSpan> Lengths(SpikeLine line) => line.Spikes.Where(x => x.End != null).Select(x => x.End!.Value - x.Start).Order().ToList();

    /// <summary>What a week of one line shows, in two short sentences. A regular time is only named when the spikes bear it out.</summary>
    public static (string Main, string More) Summary(SpikeLine week, IReadOnlyList<Session> running, DateTime now)
    {
        string what = What(week.Key);
        int count = week.Spikes.Count;
        string lasting = Lasting(Lengths(week));
        var pattern = Pattern(week.Spikes, running, now);
        if (pattern is { } p)
        {
            var clock = now.Date.AddMinutes(p.Minute);
            string days = p.Minute is < 5 * 60 or >= 21 * 60 ? "nights" : "days";
            string of = p.Seen == Days ? $"on {p.Matched} of the last {Days} {days}" : $"on {p.Matched} of the {p.Seen} {days} recorded";
            return ($"{what} {of}, around {clock:h:mm tt}.", $"{Times(count)} in all{(lasting == "" ? "" : ", " + lasting)}.");
        }

        var first = running.Count == 0 ? now : running.Min(r => r.Start);
        string since = first.Date < FirstDay(now) || (first.Date == FirstDay(now) && first.Hour < 1) ? $"in the last {Days} days" : first.Date == now.Date ? "today"
            : first.Date == now.Date.AddDays(-1) ? "since yesterday" : "since " + first.ToString("dddd", CultureInfo.InvariantCulture);
        string more = lasting == "" ? "" : char.ToUpper(lasting[0]) + lasting[1..] + ". ";
        return ($"{what} {Times(count).ToLowerInvariant()} {since}.",
            more + (Enumerable.Range(0, Days).Count(d => Ran(running, now.Date.AddDays(-d), now.Date.AddDays(1 - d))) < LeastSeen
                ? "A pattern can show after about a week." : count > 2 ? "No regular time so far." : "").Trim());
    }

    private static string Times(int n) => n == 1 ? "Once" : n == 2 ? "Twice" : $"{n} times";

    private static string What(SpikeKey key) => key.Rival ? $"Used a lot of the {(key.Metric == Metric.Cpu ? "CPU" : "GPU")} beside a full-screen app" : key.Metric switch
    {
        Metric.Cpu => "The CPU was very busy", Metric.Gpu => "The GPU was very busy", Metric.GpuMemory => "GPU memory was nearly full",
        Metric.Memory => "Memory was nearly full", Metric.Upload => "Upload was unusually high", Metric.Download => "Download was unusually high",
        _ => $"{key.Drive} was very busy"
    };

    private static string Lasting(List<TimeSpan> lengths)
    {
        if (lengths.Count == 0) return "";
        // The middle half, so that one odd one out doesn't hide what is usual.
        TimeSpan low = lengths[lengths.Count / 4], high = lengths[(lengths.Count * 3 - 1) / 4];
        if (lengths.Count >= 4 && high < low * 1.6) return "usually for " + Range(low, high);
        return "for " + Range(lengths[0], lengths[^1]);
    }

    // "21 to 23 min", or "52 sec to 3 min".
    private static string Range(TimeSpan low, TimeSpan high)
    {
        string a = Length(low), b = Length(high);
        return a == b ? a : a.Count(c => c == ' ') == 1 && b.Count(c => c == ' ') == 1 && a.Split(' ')[1] == b.Split(' ')[1] ? $"{a.Split(' ')[0]} to {b}" : $"{a} to {b}";
    }

    private static bool Ran(IEnumerable<Session> running, DateTime from, DateTime to) => running.Any(r => r.Start < to && r.End > from);

    // The hour and a half that has spikes on the most days. It must hold at least half of all the spikes,
    // or an app that spikes at all hours would seem to have a regular time.
    private static (int Minute, int Matched, int Seen)? Pattern(List<Spike> spikes, IReadOnlyList<Session> running, DateTime now)
    {
        (int, int, int)? best = null;
        int most = 0;
        foreach (var anchor in spikes)
        {
            var inside = new List<(int Day, TimeSpan After)>();
            foreach (var x in spikes)
            {
                int day = (int)Math.Floor((x.Start - anchor.Start).TotalDays);
                var after = x.Start - anchor.Start - TimeSpan.FromDays(day);
                if (after <= Window) inside.Add((day, after));
            }
            int days = inside.Select(x => x.Day).Distinct().Count();
            if (days < LeastDays || days <= most || inside.Count * 2 < spikes.Count) continue;
            // The days the monitor was running then, up to now.
            var latest = anchor.Start;
            while (latest.AddDays(1) <= now) latest = latest.AddDays(1);
            int seen = Enumerable.Range(0, Days).Count(d => Ran(running, latest.AddDays(-d), latest.AddDays(-d) + Window));
            if (seen < LeastSeen || days * 2 <= seen || days > seen) continue;
            most = days;
            double minute = anchor.Start.TimeOfDay.TotalMinutes + inside.Average(x => x.After.TotalMinutes);
            best = ((int)(Math.Round(minute / 15) * 15) % 1440, days, seen);
        }
        return best;
    }
}
