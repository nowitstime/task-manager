using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>One line of the list of the last 24 hours, and the panel it opens: a sentence, then a week with one row for each day.</summary>
internal sealed class SpikePanel
{
    private const double Labels = 50, Track = 360, RowHeight = 18, RowStep = 24, LeastWidth = 4, Reach = 8;

    public readonly StackPanel Root;
    private readonly Look _look;
    private readonly SpikeLine _week;
    private readonly DateTime _now;
    private readonly List<(Spike Spike, int Row, double From, double To)> _marks = [];
    private readonly List<Border> _rings = [];
    private readonly Canvas _graph = new() { Width = Labels + Track, Height = RowStep * SpikeLines.Days - (RowStep - RowHeight), Background = new Brush(Color.Transparent) };
    private readonly Focusable _focus;
    private readonly TextBlock _when, _length, _reading;
    private Spike? _picked;

    public SpikePanel(Look look, SpikeLine week, List<Session> running, DateTime now, Action markNormal, Action close)
    {
        (_look, _week, _now) = (look, week, now);
        Root = new StackPanel { Width = Labels + Track + 32, Padding = new Thickness(16, 13, 16, 16), Background = look.Page };
        Root.Children.Add(look.Label(Name(week), 16, true));
        var (main, more) = SpikeLines.Summary(week, running, now);
        foreach (var (text, color) in new[] { (main, look.Text), (more, look.Quiet) })
        {
            if (text == "") continue;
            var t = look.Label(text, 13, color: color);
            (t.TextWrapping, t.Margin) = (TextWrapping.WrapWholeWords, new Thickness(0, 3, 0, 0));
            Root.Children.Add(t);
        }

        Draw(running);
        _focus = new Focusable { Child = _graph, FocusReach = 6, Margin = new Thickness(0, 14, 0, 0) };
        _focus.KeyDown = key =>
        {
            int step = key == Key.Left ? 1 : key == Key.Right ? -1 : 0;
            if (step == 0 || _picked == null) return false;
            Pick(week.Spikes[Math.Clamp(week.Spikes.IndexOf(_picked) + step, 0, week.Spikes.Count - 1)]);
            return true;
        };
        _graph.PointerMoved += PickAt;
        _graph.PointerPressed += PickAt;
        Root.Children.Add(_focus);

        var hours = new Canvas { Width = Labels + Track, Height = 18, Margin = new Thickness(0, 3, 0, 0) };
        foreach (var (text, i) in new[] { "Midnight", "6 AM", "Noon", "6 PM", "Midnight" }.Select((t, i) => (t, i)))
        {
            var t = look.Label(text, 12, color: look.Quiet);
            double wide = t.NaturalWidth();
            Canvas.SetLeft(t, Labels + (i == 0 ? 0 : i == 4 ? Track - wide : Track * i / 4 - wide / 2));
            hours.Children.Add(t);
        }
        Root.Children.Add(hours);

        Root.Children.Add(new Border { Height = 1, Background = look.Line, Margin = new Thickness(0, 9, 0, 9) });
        var details = new Grid { ColumnSpacing = 12 };
        details.ColumnDefinitions.Add(new Division());
        details.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        details.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        (_when, _length, _reading) = (look.Label("", 13, true), look.Label("", 13, color: look.Quiet), look.Label("", 13));
        foreach (var (t, i) in new[] { _when, _length, _reading }.Select((t, i) => (t, i)))
        {
            Grid.SetColumn(t, i);
            details.Children.Add(t);
        }
        Root.Children.Add(details);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        var normal = new Button("This is normal, stop listing it") { FontSize = 13 };
        normal.Click += () => markNormal();
        var shut = new Button("Close") { FontSize = 13 };
        shut.Click += () => close();
        buttons.Children.Add(normal);
        buttons.Children.Add(shut);
        Root.Children.Add(buttons);

        if (week.Spikes.Count > 0) Pick(week.Last);
    }

    private void Draw(List<Session> running)
    {
        var first = SpikeLines.FirstDay(_now);
        var began = running.Count == 0 ? _now : running.Min(r => r.Start);
        var accent = new Brush(_look.Accent(_week.Key.Metric));
        for (int row = 0; row < SpikeLines.Days; row++)
        {
            var day = first.AddDays(row);
            double top = row * RowStep;
            var name = _look.Label(day == _now.Date ? "Today" : day.ToString("ddd"), 12, color: day == _now.Date ? _look.Text : _look.Quiet);
            Add(name, 0, top + 1);
            // Shaded only while the monitor was running, so an empty stretch never looks like a quiet one.
            foreach (var r in running)
                if (SpikeLines.OnDay(day, r.Start, r.End) is var (from, to) && to > from)
                    Add(new Rectangle { Width = Math.Max(1, (to - from) / 24 * Track), Height = RowHeight, Fill = _look.Track }, Labels + from / 24 * Track, top);
            for (int i = 1; i < 4; i++)
                Add(new Rectangle { Width = 1, Height = RowHeight, Fill = _look.Quiet, Opacity = 0.35 }, Labels + Track * i / 4, top);
            if (row == 0 && began >= day.AddDays(1)) Add(_look.Label("No history yet", 12, color: _look.Quiet), Labels, top + 1);
            foreach (var x in _week.Spikes)
            {
                if (SpikeLines.OnDay(day, x.Start, x.Active ? _now : x.End ?? x.Start) is not var (from, to)) continue;
                double wide = Math.Max(LeastWidth, (to - from) / 24 * Track), left = Math.Min(Labels + from / 24 * Track, Labels + Track - wide);
                _marks.Add((x, row, left, left + wide));
                Add(new Rectangle { Width = wide, Height = RowHeight, Radius = 1.5, Fill = accent }, left, top);
            }
        }

        void Add(Element e, double left, double top)
        {
            Canvas.SetLeft(e, left);
            Canvas.SetTop(e, top);
            _graph.Children.Add(e);
        }
    }

    // The nearest mark in the row under the pointer. Marks are thin, so close by is good enough.
    private void PickAt(Point p)
    {
        var near = _marks.Where(m => m.Row == (int)(p.Y / RowStep)).Select(m => (m.Spike, Away: Math.Max(0, Math.Max(m.From - p.X, p.X - m.To)))).Where(m => m.Away <= Reach).ToList();
        if (near.Count > 0) Pick(near.MinBy(m => m.Away).Spike);
    }

    private void Pick(Spike x)
    {
        if (_picked == x) return;
        _picked = x;
        foreach (var ring in _rings) _graph.Children.Remove(ring);
        _rings.Clear();
        foreach (var m in _marks.Where(m => m.Spike == x))
        {
            var ring = new Border { Width = m.To - m.From + 6, Height = RowHeight + 4, BorderThickness = new Thickness(1), BorderBrush = _look.Text, CornerRadius = 3, IsHitTestVisible = false };
            Canvas.SetLeft(ring, m.From - 3);
            Canvas.SetTop(ring, m.Row * RowStep - 2);
            _graph.Children.Add(ring);
            _rings.Add(ring);
        }
        string day = x.Start.Date == _now.Date ? "Today" : x.Start.Date == _now.Date.AddDays(-1) ? "Yesterday" : x.Start.ToString("dddd");
        _when.Text = $"{day}, {x.Start:h:mm tt}";
        _length.Text = x.Active ? "still going" : x.End == null ? "length not saved" : SpikeLines.Length(x.End.Value - x.Start);
        _reading.Text = Reading(x);
        _focus.SpokenName = $"The last week. {_when.Text}, {_length.Text}, {_reading.Text}. Left and right go through the times.";
        _focus.Host?.SayChanged(_focus);
    }

    // The whole PC's reading, except beside a full-screen app, where only the app's own use was judged.
    private static string Reading(Spike x)
    {
        if (x.FullScreen != null) return $"{x.Peak:0}% used beside {x.FullScreen}";
        if (x.Metric is Metric.GpuMemory or Metric.Memory) return $"{x.Peak / (1024.0 * 1024 * 1024):0.0} GB in use";
        return x.Metric == Metric.Drive ? $"{x.Peak:0}% busy" : x.Metric < Metric.Download ? $"{x.Peak:0}% in use" : Look.Format(x.Metric, x.Peak);
    }

    private static string Name(SpikeLine line) => line.Key.App == "" ? "Unknown app" : line.Spikes.All(x => x.Guess) ? "Probably " + line.Key.App : line.Key.App;

    /// <summary>The line in the corner. A button, because it opens the panel.</summary>
    public static Button Line(Look look, SpikeLine line, string? path, DateTime now)
    {
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new Division());
        top.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        top.Children.Add(Icon(look, line, path));
        var name = look.Label(Name(line), 14, true);
        Grid.SetColumn(name, 1);
        top.Children.Add(name);
        if (line.Spikes.Count > 1)
        {
            var count = new Border
            {
                Child = look.Label($"{line.Spikes.Count}×", 12, true), BorderBrush = look.Hover, BorderThickness = new Thickness(1),
                CornerRadius = 9, Padding = new Thickness(7, 0, 7, 1), VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(count, 2);
            top.Children.Add(count);
        }
        var what = look.Label("", 13);
        var accent = new Brush(look.Accent(line.Key.Metric));
        what.Inlines.Add(new Run(line.Key.Drive ?? Look.Name(line.Key.Metric)) { Foreground = accent });
        bool full = line.Key.Metric is Metric.GpuMemory or Metric.Memory;
        string state = line.Key.Rival ? $"used beside {line.Last.FullScreen}" : full ? "nearly full" : line.Key.Metric is Metric.Upload or Metric.Download ? "unusually high"
            : line.Spikes.Max(x => x.Peak) >= 99.5 ? "maxed out" : "very busy";
        what.Inlines.Add(new Run(" " + state));
        string when = SpikeLines.When(line, now);
        var words = new StackPanel { Padding = new Thickness(7, 4, 7, 5), Background = new Brush(Color.Transparent) };
        words.Children.Add(top);
        words.Children.Add(what);
        var time = look.Label(when, 13, color: look.Quiet);
        time.TextWrapping = TextWrapping.WrapWholeWords;
        words.Children.Add(time);
        var button = look.Flat(words);
        button.Margin = new Thickness(-8, 1, -8, 0);
        button.SpokenName = $"{Name(line)}, {line.Key.Drive ?? Look.Name(line.Key.Metric)} {state}, {(line.Spikes.Count > 1 ? line.Spikes.Count + " times, " : "")}{when}";
        return button;
    }

    // The app's own icon, or its first letter when the program file isn't known.
    private static Element Icon(Look look, SpikeLine line, string? path)
    {
        path ??= line.Spikes.FirstOrDefault(x => x.Path != null)?.Path;
        if (path != null && File.Exists(path))
        {
            var icon = new AppIcon(look);
            icon.Show(path);
            return icon.Root;
        }
        var letter = look.Label(line.Key.App == "" ? "?" : line.Key.App[..1].ToUpper(), 11, true, look.Page);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border { Width = 16, Height = 16, CornerRadius = 3, Background = look.Quiet, Child = letter, VerticalAlignment = VerticalAlignment.Center };
    }
}
