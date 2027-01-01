using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>One of the tiles: total, graph, and the three heaviest apps.</summary>
internal sealed class Tile
{
    public readonly Button Root;
    private readonly Look _look;
    private readonly Metric _metric;
    private readonly Grid _surface = new() { Padding = new Thickness(13, 13, 13, 10) };
    private readonly Border _marker;
    private readonly TextBlock _title, _value, _side;
    private readonly Canvas _chart = new() { Height = 40, Margin = new Thickness(0, 10, 0, 6) };
    private readonly Brush _accent;
    private readonly Polyline _line;
    private readonly Polyline _fill;
    private readonly (TextBlock Name, TextBlock Value, Division Used, Division Free, StackPanel Panel, Border Bar, AppIcon? Icon)[] _top;
    private List<(DateTime Time, double Percent)> _points = [];
    private List<double>? _second;
    private readonly Polyline _secondLine;
    // A line under the number. Every tile keeps room for it, so the graphs stay level and nothing moves.
    private readonly TextBlock _detail;
    // Only on the network and drives page: what stands in for the apps when they aren't known.
    private readonly TextBlock? _note;
    private string _name;
    private bool _selected;

    public Tile(Look look, Metric metric)
    {
        _look = look;
        _metric = metric;
        _name = Look.Name(metric);
        var accent = _accent = new Brush(look.Accent(metric));
        var stack = new StackPanel();
        _title = look.Label(_name, 15, true, accent);
        stack.Children.Add(_title);

        var numbers = new Grid();
        _value = look.Label("–", look.Calm ? 29 : 27, true);
        _side = look.Label("", 14, color: look.Calm ? look.Quiet : look.Text);
        _side.HorizontalAlignment = HorizontalAlignment.Right;
        _side.VerticalAlignment = VerticalAlignment.Bottom;
        _side.Margin = new Thickness(0, 0, 0, 5);
        numbers.Children.Add(_value);
        numbers.Children.Add(_side);
        stack.Children.Add(numbers);
        _detail = look.Label(" ", 13, color: look.Quiet);
        _detail.Margin = new Thickness(0, -3, 0, 4);
        stack.Children.Add(_detail);

        _fill = new Polyline { Closed = true, Fill = accent, Opacity = look.Calm ? 0.125 : 0.18 };
        _line = new Polyline { Stroke = accent, StrokeThickness = 1.75 };
        _chart.Children.Add(_fill);
        _chart.Children.Add(_line);
        _secondLine = new Polyline { Stroke = accent, StrokeThickness = 1.5, Dashed = true, Opacity = 0.75 };
        _chart.Children.Add(_secondLine);
        _chart.SizeChanged += () => { FitNames(); Draw(); };
        stack.Children.Add(_chart);
        if (look.Calm)
        {
            _chart.Margin = new Thickness(0, 2, 0, 0);
            var axis = new Grid { BorderBrush = look.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 3, 0, 0), Margin = new Thickness(0, 0, 0, 3) };
            var now = look.Label("Now", 12, color: look.Quiet);
            now.HorizontalAlignment = HorizontalAlignment.Right;
            axis.Children.Add(look.Label("2 min ago", 12, color: look.Quiet));
            axis.Children.Add(now);
            stack.Children.Add(axis);
        }

        var apps = new StackPanel();
        _top = Enumerable.Range(0, 3).Select(_ =>
        {
            var name = look.Label("", 13);
            var value = look.Label("", 13, true);
            var words = new Grid { ColumnSpacing = 6 };
            AppIcon? icon = null;
            if (look.Calm)
            {
                icon = new AppIcon(look);
                words.Children.Add(icon.Root);
                words.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
                (name.TextWrapping, name.MaxLines) = (TextWrapping.WrapWholeWords, 2);
            }
            words.ColumnDefinitions.Add(new Division());
            words.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
            if (look.Calm) Grid.SetColumn(name, 1);
            Grid.SetColumn(value, look.Calm ? 2 : 1);
            words.Children.Add(name);
            words.Children.Add(value);

            var used = new Division();
            var rest = new Division();
            var bar = new Grid { Height = look.Calm ? 4 : 6, CornerRadius = 2, Background = look.Track, Margin = new Thickness(0, 4, 0, 0) };
            bar.ColumnDefinitions.Add(used);
            bar.ColumnDefinitions.Add(rest);
            var filled = new Border { Background = accent, CornerRadius = 2 };
            bar.Children.Add(filled);
            var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 3) };
            panel.Children.Add(words);
            panel.Children.Add(bar);
            apps.Children.Add(panel);
            return (name, value, used, rest, panel, filled, icon);
        }).ToArray();

        var holder = new Grid();
        holder.Children.Add(apps);
        if (metric >= Metric.Download)
        {
            _note = look.Label("", 13, color: look.Quiet);
            (_note.TextWrapping, _note.VerticalAlignment, _note.Margin) = (TextWrapping.WrapWholeWords, VerticalAlignment.Top, new Thickness(0, 6, 0, 0));
            holder.Children.Add(_note);
        }
        stack.Children.Add(holder);
        _surface.Children.Add(stack);
        _marker = new Border { Height = look.Calm ? 2 : 3, Background = accent, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-13, 0, -13, -10) };
        _surface.Children.Add(_marker);
        if (look.Calm)
        {
            _surface.BorderBrush = look.Line;
            _surface.BorderThickness = new Thickness(1, 0, 0, 0);
        }
        Root = look.Flat(_surface);
        Selected = false;
    }

    public bool Selected
    {
        set
        {
            _selected = value;
            _surface.Background = _look.Calm ? _look.Card : _look.Tint(_metric, value ? 0.17 : 0.09);
            _title.Text = _name + (value && _look.Calm ? " ▾" : "");
            _marker.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // Room above the calmer graph for the names of the apps behind its spikes. Always there, so nothing moves.
    private double LabelRoom => _look.Calm ? 16 : 0;
    private readonly List<Element> _labels = [];
    private List<Spike> _spikes = [];

    private static double ValueWidth(TextBlock value)
    {
        return value.NaturalWidth();
    }

    private void FitNames()
    {
        if (!_look.Calm || _chart.ActualWidth <= 0) return;
        // In a narrow window the name matters more than the icon.
        bool icons = _chart.ActualWidth >= 130;
        foreach (var row in _top)
        {
            row.Icon!.Root.Visibility = icons ? Visibility.Visible : Visibility.Collapsed;
            row.Name.Margin = new Thickness(icons ? 0 : -6, 0, 0, 0);
            Fit(row.Name, _chart.ActualWidth - (icons ? 28 : 6) - ValueWidth(row.Value));
        }
    }

    // A long name gets smaller letters first, and a second line only if that isn't enough.
    private static void Fit(TextBlock name, double room)
    {
        if (room <= 0) return;
        double size = 13;
        while (size > 11 && name.NaturalWidth(size) > room) size--;
        name.FontSize = size;
        name.TextWrapping = TextWrapping.WrapWholeWords;
    }

    // Names each spike above the point where it began, newest first. One that would overlap is left out.
    private void DrawLabels(DateTime end, double width, List<Point> line)
    {
        foreach (var old in _labels) _chart.Children.Remove(old);
        _labels.Clear();
        double free = width;
        foreach (var spike in _spikes)
        {
            double at = width * (1 - (end - spike.Start).TotalSeconds / 120);
            if (at < line[0].X && !spike.Active) continue; // it began before the graph does
            at = Math.Clamp(at, line[0].X, width);
            var text = _look.Label(Look.Short(spike.App), 11, color: spike.Active ? _look.AlertText : _look.Quiet);
            text.MaxWidth = width;
            double wide = Math.Min(width, ValueWidth(text)), left = Math.Min(at, width - wide);
            if (spike.App == "" || left + wide > free) continue;
            free = left - 8;
            Canvas.SetLeft(text, left);
            var tick = new Tick { Height = Math.Max(0, line.MinBy(p => Math.Abs(p.X - at)).Y - LabelRoom), Width = 1, Stroke = _look.Quiet };
            (tick.Left, tick.Top) = (at, LabelRoom);
            foreach (Element e in new Element[] { text, tick }) { _labels.Add(e); _chart.Children.Add(e); }
        }
    }

    public double ChartHeight
    {
        set { value += LabelRoom; if (Math.Abs(_chart.Height - value) >= 1) { _chart.Height = value; Draw(); } }
    }

    /// <param name="top">The heaviest apps, already in the order to show. They stay listed even at 0%.</param>
    public void Show(Snapshot s, IReadOnlyList<AppUsage> top, List<(DateTime, double)> points, List<double>? video = null)
    {
        string value = Look.Format(_metric, SpikeDetector.Value(s, _metric));
        const double GB = 1024.0 * 1024 * 1024;
        string side = _metric switch
        {
            Metric.Cpu => s.CpuTemperature is { } c ? $"{c:0} °C" : "",
            Metric.Gpu => s.GpuTemperature is { } t ? $"{t:0} °C" : "",
            Metric.GpuMemory => $"of {s.GpuMemoryTotal / GB:0}",
            Metric.Memory => $"of {s.MemoryTotal / GB:0}",
            _ => ""
        };
        if (_note != null) (value, side) = ShowActivity(s);
        // Named for as long as the graph still shows some, so that it doesn't come and go.
        _second = video?.Any(v => v >= 1) == true ? video : null;
        if (_metric == Metric.Gpu)
        {
            _detail.Text = _second == null ? " " : $"Video {s.GpuVideo:0}%";
            _detail.ToolTip = _second == null ? null : "The dashed line. A separate part of the GPU that plays and records video. It doesn't slow down games or other apps.";
        }
        if (_metric == Metric.Cpu) (_side.FontSize, _side.Foreground) = (14, _look.Calm ? _look.Quiet : _look.Text);
        if (_metric == Metric.Cpu && side == "")
        {
            side = "temp not\navailable";
            _side.FontSize = 11;
            _side.TextAlignment = TextAlignment.Right;
            _side.Foreground = _look.Quiet;
            _side.ToolTip = "Reading CPU temperature needs a small helper that isn't installed yet";
        }
        if (_metric is Metric.Gpu or Metric.GpuMemory && s.GpuName == null) (value, side) = ("–", "not available");
        _value.Text = value;
        _side.Text = side;

        // Calmer: a bar is the app's share of the whole PC. Original: bars compare the three apps,
        // but 1% of the CPU shouldn't fill one.
        double most = _metric >= Metric.Download ? Most(s) : _look.Calm ? SpikeDetector.Total(s, _metric) : top.Count == 0 ? 0 : top.Max(a => SpikeDetector.Value(a, _metric));
        if (!_look.Calm && _metric is (Metric.Cpu or Metric.Gpu)) most = Math.Max(most, 10);
        for (int i = 0; i < _top.Length; i++)
        {
            var row = _top[i];
            double use = i < top.Count ? SpikeDetector.Value(top[i], _metric) : 0;
            bool shown = i < top.Count && _note?.Text is null or "";
            row.Panel.Opacity = shown ? 1 : 0;
            if (!shown) continue;
            row.Name.Text = _look.Calm ? Look.Short(top[i].Name) : top[i].Name;
            row.Value.Text = Look.Format(_metric, use);
            if (_look.Calm)
            {
                row.Icon!.Show(top[i].Path);
                row.Name.ToolTip = top[i].Name;
            }
            double part = most > 0 ? Math.Min(1, use / most) : 0;
            if (_look.Calm)
            {
                var app = top[i];
                bool spiking = s.Spikes.Any(x => x.Active && x.Metric == _metric && x.App == app.Name && x.Group == app.Group && (_metric != Metric.Drive || x.Drive == s.Picked?.Name));
                spiking |= s.Notices.Any(x => x.Metric == _metric && x.App == app.Name && x.Group == app.Group);
                bool idle = SpikeDetector.IsIdle(s, _metric, use);
                row.Name.Foreground = idle ? _look.Quiet : _look.Text;
                row.Value.Foreground = spiking ? _look.AlertText : idle ? _look.Quiet : _look.Text;
                row.Bar.Background = spiking ? _look.AlertText : _accent;
                row.Used.MinWidth = part > 0.001 ? 2 : 0;
            }
            row.Used.Width = new GridLength(part, GridUnitType.Star);
            row.Free.Width = new GridLength(1 - part, GridUnitType.Star);
        }
        FitNames();
        Root.SpokenName = $"{_name} {value} {side.Replace('\n', ' ')} {_detail.Text.Trim()}. Sort by {_name}";
        _spikes = s.Spikes.Where(x => x.Metric == _metric && (_metric != Metric.Drive || x.Drive == s.Picked?.Name)).OrderByDescending(x => x.Start).ToList();
        _points = points;
        Draw();
    }

    // The numbers of the network and drives page. Returns the big one and what stands beside it.
    private (string, string) ShowActivity(Snapshot s)
    {
        bool alert;
        string value, side;
        string? note = null;
        if (_metric == Metric.Drive)
        {
            var d = s.Picked;
            _name = d?.Name ?? "Drive";
            Selected = _selected;
            alert = d?.Busy >= ActivityWatch.BusyLimit;
            (value, side) = (d == null ? "–" : $"{d.Busy:0}%", "busy");
            _detail.Text = d == null ? " " : Look.Format(_metric, d.Rate) + (d.Busy >= 50 || d.Slow ? $", {d.WaitMs:0} ms wait" : "");
            if (!s.AppsMeasured) note = d?.Likely is { } app ? $"Probably {app}" : d?.Rate >= 1 << 20 ? "Seeing which app it is needs the helper" : "Hardly in use";
        }
        else
        {
            var n = s.Network;
            alert = n is { State: not NetworkState.Working };
            string text = n == null ? "–" : Look.Format(_metric, SpikeDetector.Value(s, _metric));
            (value, side) = (text.Replace(" Mbps", ""), "Mbps");
            _detail.Text = n?.State switch
            {
                null => "No network adapter", NetworkState.Disconnected => "Disconnected", NetworkState.NoInternet => "No internet",
                NetworkState.NoAnswer => "Nothing is coming back", _ => _metric == Metric.Download ? n!.Adapter ?? "Not connected" : n!.Limited || n.Adapter == null ? " " : "Internet is working"
            };
            if (!s.AppsMeasured) note = "Seeing which app it is needs the helper";
        }
        _note!.Text = note ?? "";
        _note.ToolTip = note == null ? null : "The helper is optional and isn't running. Windows only lets it see which app uses each drive or the network.";
        Fit(_detail, _chart.ActualWidth);
        _detail.TextWrapping = TextWrapping.NoWrap;
        _detail.Foreground = alert && _metric != Metric.Drive ? _look.AlertText : _look.Quiet;
        _value.Foreground = alert ? _look.AlertText : _look.Text;
        return (value, side);
    }

    // A full bar: at least 20 Mbps down or 5 up, or everything the drive could do at this rate.
    private double Most(Snapshot s) => _metric switch
    {
        Metric.Download => Math.Max(20e6 / 8, s.Network?.Down ?? 0), Metric.Upload => Math.Max(5e6 / 8, s.Network?.Up ?? 0),
        _ => s.Picked is { Busy: >= 1 } d ? d.Rate * 100 / d.Busy : 1 << 20
    };

    // The last two minutes, on a fixed 0 to 100% scale. The network's scale grows with its highest point.
    private void Draw()
    {
        double width = _chart.ActualWidth, height = _chart.Height;
        if (width <= 0 || _points.Count == 0) return;
        DateTime end = _points[^1].Time;
        double top = _metric is Metric.Download or Metric.Upload ? Math.Max(_points.Max(p => p.Percent) * 1.1, _metric == Metric.Download ? 20e6 / 8 : 5e6 / 8) : 100;
        var line = new List<Point>();
        Point At(DateTime time, double percent) =>
            new(width * (1 - (end - time).TotalSeconds / 120), LabelRoom + (height - LabelRoom - 1) * (1 - Math.Clamp(percent / top, 0, 1)));
        foreach (var (time, percent) in _points) line.Add(At(time, percent));
        var second = new List<Point>();
        if (_second != null) foreach (var (point, percent) in _points.Zip(_second)) second.Add(At(point.Time, percent));
        _secondLine.Points = second;
        var fill = new List<Point>();
        foreach (var p in line) fill.Add(p);
        fill.Add(new Point(line[^1].X, height));
        fill.Add(new Point(line[0].X, height));
        _line.Points = line;
        _fill.Points = fill;
        if (_look.Calm) DrawLabels(end, width, line);
    }
}
