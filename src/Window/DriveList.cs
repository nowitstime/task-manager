using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>The Drives column: every drive with how busy it is. Clicking one shows it in the column beside this.</summary>
internal sealed class DriveList
{
    public readonly Grid Root;
    private readonly Look _look;
    private readonly Action<int> _pick;
    private readonly TextBlock _title;
    private readonly Border _marker;
    private readonly Brush _accent;
    private readonly StackPanel _list = new() { Spacing = 1 };
    private List<Line> _lines = [];

    private sealed record Line(int Disk, Button Button, Border Back, TextBlock Name, TextBlock Kind, TextBlock Busy, TextBlock Free, Division Used, Division Rest, Border Bar);

    public DriveList(Look look, Action sort, Action<int> pick)
    {
        (_look, _pick) = (look, pick);
        _accent = new Brush(look.Accent(Metric.Drives));
        _title = look.Label(Look.Name(Metric.Drives), 15, true, _accent);
        var head = look.Flat(_title);
        head.Padding = new Thickness(8, 0, 8, 0);
        head.Click += () => sort();
        head.SpokenName = "Sort by all drives together";
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(head);
        stack.Children.Add(_list);
        _marker = new Border { Height = look.Calm ? 2 : 3, Background = _accent, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-6, 0, -6, -10) };
        Root = new Grid
        {
            Padding = new Thickness(6, 13, 6, 10), Background = look.Calm ? look.Card : look.Tint(Metric.Drives, 0.09),
            BorderBrush = look.Line, BorderThickness = new Thickness(look.Calm ? 1 : 0, 0, 0, 0)
        };
        Root.Children.Add(new ScrollViewer { Child = stack, Thumb = look.Quiet });
        Root.Children.Add(_marker);
    }

    public bool Selected
    {
        set
        {
            _title.Text = Look.Name(Metric.Drives) + (value ? " ▾" : "");
            _marker.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void Show(Snapshot s)
    {
        if (!_lines.Select(l => l.Disk).SequenceEqual(s.Drives.Select(d => d.Disk)))
        {
            _lines = s.Drives.Select(Add).ToList();
            _list.Children.Clear();
            foreach (var l in _lines) _list.Children.Add(l.Button);
        }
        foreach (var (line, d) in _lines.Zip(s.Drives))
        {
            bool idle = d.Busy < 3, full = d.Busy >= ActivityWatch.BusyLimit;
            line.Name.Text = d.Name;
            line.Kind.Text = d.Kind;
            line.Busy.Text = $"{d.Busy:0}%";
            line.Free.Text = d.Letters == "" ? "No drive letter" : $"{Size(d.Free)} free";
            line.Name.Foreground = idle ? _look.Quiet : _look.Text;
            line.Busy.Foreground = full ? _look.AlertText : idle ? _look.Quiet : _look.Text;
            line.Bar.Background = full ? _look.Calm ? _look.AlertText : _look.AlertLine : _accent;
            line.Used.Width = new GridLength(d.Busy, GridUnitType.Star);
            line.Rest.Width = new GridLength(100 - d.Busy, GridUnitType.Star);
            line.Back.Background = d.Disk == s.Picked?.Disk ? _look.Tint(Metric.Drives, 0.13) : null;
            line.Button.SpokenName = $"{d.Name}, {d.Kind}, {d.Busy:0}% busy, {line.Free.Text}";
        }
    }

    private static string Size(long bytes) => bytes >= 1L << 40 ? $"{bytes / (double)(1L << 40):0.0} TB" : $"{bytes >> 30} GB";

    private Line Add(DriveUse d)
    {
        TextBlock name = _look.Label("", 13), kind = _look.Label("", 12, color: _look.Quiet), busy = _look.Label("", 13, true), free = _look.Label("", 12, color: _look.Quiet);
        var words = new Grid { ColumnSpacing = 5 };
        words.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        words.ColumnDefinitions.Add(new Division());
        words.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        foreach (var (t, i) in new[] { name, kind, busy }.Select((t, i) => (t, i))) { Grid.SetColumn(t, i); words.Children.Add(t); }
        Division used = new(), rest = new();
        var bar = new Grid { Height = 4, CornerRadius = 2, Background = _look.Track, Margin = new Thickness(0, 4, 0, 3) };
        bar.ColumnDefinitions.Add(used);
        bar.ColumnDefinitions.Add(rest);
        var filled = new Border { CornerRadius = 2 };
        bar.Children.Add(filled);
        var stack = new StackPanel();
        foreach (var e in new Element[] { words, bar, free }) stack.Children.Add(e);
        var back = new Border { CornerRadius = 6, Padding = new Thickness(7, 5, 7, 5), Child = stack };
        var button = _look.Flat(back);
        button.CornerRadius = 6;
        button.Click += () => _pick(d.Disk);
        return new Line(d.Disk, button, back, name, kind, busy, free, used, rest, filled);
    }
}
