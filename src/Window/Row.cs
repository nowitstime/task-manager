using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>A line in the list: a group's total, or one app.</summary>
internal sealed class Row
{
    public const string RestName = "Memory not tied to an app";

    public readonly Grid Root = new();
    public readonly TextBlock Name;
    public readonly Button? End;
    private readonly Look _look;
    private readonly Metric[] _columns;
    private readonly Brush[] _accents;
    private readonly (Border Cell, TextBlock Text)[] _cells;

    public Row(Look look, string name, bool group, Metric[] columns, bool canEnd = false, bool part = false)
    {
        _look = look;
        _columns = columns;
        _accents = columns.Select(m => new Brush(look.Accent(m))).ToArray();
        Root.MinHeight = part ? 27 : look.Calm ? group ? 40 : 32 : group ? 44 : 38;
        Root.BorderBrush = look.Line;
        // In the calmer style only groups are ruled off, so the apps inside read as one block.
        Root.BorderThickness = new Thickness(0, part || look.Calm && !group && name != RestName ? 0 : 1, 0, 0);
        AddColumns(Root);

        double size = part ? 13 : look.Calm && !group ? 14 : 15;
        Name = look.Label(name, size, group);
        bool app = !group && !part && name != RestName;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Name);
        var left = _left = new Grid { Padding = new Thickness(group ? 14 : part ? look.Calm ? 40 : 34 : look.Calm && name != RestName ? 16 : 34, 0, 10, 0), Background = group ? look.Header : part ? look.Raised : look.Card };
        if (app)
        {
            words.Children.Add(_stuck = look.Label("Not responding", 12, true, look.Calm ? look.AlertText : look.Text));
            _stuck.Margin = new Thickness(0, -3, 0, 5);
            _stuck.Visibility = Visibility.Collapsed;
            _arrow = look.Label("▾", 11, color: look.Quiet);
            (_arrow.Margin, _arrow.HorizontalAlignment, _arrow.Opacity) = (new Thickness(-13, 0, 0, 0), HorizontalAlignment.Left, 0);
            left.Children.Add(_arrow);
        }
        if (look.Calm && app)
        {
            _icon = new AppIcon(look);
            left.ColumnDefinitions.Add(new Division { Width = new GridLength(24) });
            _icon.Root.HorizontalAlignment = HorizontalAlignment.Left;
            left.Children.Add(_icon.Root);
            Name.TextWrapping = TextWrapping.WrapWholeWords;
            Name.MaxLines = 2;
            Name.Margin = new Thickness(0, 4, 0, 5);
            Grid.SetColumn(words, 1);
        }
        left.ColumnDefinitions.Add(new Division());
        left.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        left.Children.Add(words);
        if (canEnd)
        {
            End = new Button("End") { FontSize = 13, Padding = new Thickness(10, 2, 10, 3) };
            // In the calmer style the button covers the end of the name while it shows, so names get the full width.
            _endHolder = new Border { Child = End, Opacity = 0, Background = look.Calm ? look.Card : null, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(_endHolder, 1);
            left.Children.Add(_endHolder);
            End.GotFocus += () => Reveal();
            End.LostFocus += () => Reveal();
        }
        Root.Children.Add(left);

        _cells = columns.Select((m, i) =>
        {
            var text = look.Label("", size, group);
            text.HorizontalAlignment = HorizontalAlignment.Right;
            var cell = new Border { Padding = new Thickness(8, 0, 14, 0), Child = text };
            Grid.SetColumn(cell, i + 1);
            Root.Children.Add(cell);
            return (cell, text);
        }).ToArray();

        if (group || name == RestName) return;
        // The same outline as tiles and groups get under the pointer, so that the End button belongs to something.
        _outline = new Border { BorderBrush = look.Hover, BorderThickness = new Thickness(1), IsHitTestVisible = false, Opacity = 0 };
        Grid.SetColumnSpan(_outline, columns.Length + 1);
        Root.Children.Add(_outline);
        Root.Background = part ? look.Raised : look.Card; // without one, the gaps between the numbers wouldn't notice the pointer
        Root.PointerEntered += () => Over = true;
        Root.PointerExited += () => Over = false;
        if (part) return;

        // A button over the whole row, so that it opens with a click, Enter or a screen reader. End works inside it.
        Click = look.Flat(Root);
        Click.BorderThickness = new Thickness(0);
        Click.GotFocus += () => Reveal();
        Click.LostFocus += () => Reveal();
        Shell = new StackPanel();
        Shell.Children.Add(Click);
    }

    /// <summary>An app's row together with what shows below it when it is open.</summary>
    public readonly StackPanel? Shell;
    public readonly Button? Click;
    private readonly Grid _left;
    private readonly TextBlock? _arrow, _stuck;

    /// <summary>What to show below the row, or null when it is closed.</summary>
    public Element? Below
    {
        set
        {
            var now = Shell!.Children.Count > 1 ? Shell.Children[1] : null;
            if (now == value) return;
            if (now != null) Shell.Children.RemoveAt(1);
            if (value != null) Shell.Children.Add(value);
            bool open = value != null;
            var back = open ? _look.Raised : _look.Card;
            (Root.Background, _left.Background) = (back, back);
            if (_endHolder != null && _look.Calm) _endHolder.Background = back;
            Shell.BorderBrush = _look.Line;
            Shell.BorderThickness = new Thickness(0, open ? 1 : 0, 0, 0);
            _open = open;
            Reveal();
        }
    }
    private bool _open;

    /// <summary>Rules an open app off from the row below it.</summary>
    public bool LineBelow { set => Shell!.BorderThickness = new Thickness(0, _open ? 1 : 0, 0, _open && value ? 1 : 0); }

    /// <summary>The pointer is on this row.</summary>
    public bool Over { set { _over = value; Reveal(); } }
    private bool _over;
    private readonly Border? _outline;

    private void Reveal()
    {
        bool focused = End != null && End.FocusState != FocusState.Unfocused || Click?.FocusState == FocusState.Keyboard;
        if (_outline != null) _outline.Opacity = _over || focused ? 1 : 0;
        if (_arrow != null) (_arrow.Text, _arrow.Opacity) = (_open ? "▾" : "▸", _open || _over || focused ? 1 : 0);
        if (_endHolder != null) _endHolder.Opacity = _over || focused || KeepEnd ? 1 : 0;
    }

    /// <summary>Keeps the button in view after it has been used.</summary>
    public bool KeepEnd { get => _keepEnd; set { if (_keepEnd == value) return; _keepEnd = value; Reveal(); } }
    private bool _keepEnd;

    /// <summary>The icon and, in small gray figures, how many processes the app has when there are several.</summary>
    public void ShowApp(AppUsage app)
    {
        if (app.Processes != _processes)
        {
            _processes = app.Processes;
            Name.ToolTip = $"{app.Name}, {app.Processes} {(app.Processes == 1 ? "process" : "processes")}";
            if (_look.Calm)
            {
                Name.Inlines.Clear();
                Name.Inlines.Add(new Run(app.Name));
                if (app.Processes > 1) Name.Inlines.Add(new Run($"\u00A0({app.Processes})") { FontSize = 12, Foreground = _look.Quiet });
            }
        }
        _icon?.Show(app.Path);
        if (_stuck != null) _stuck.Visibility = app.StuckSince != null ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowPart(AppPart part)
    {
        if (part.Pids.Count == _processes && part.Name == _partName) return;
        _partName = part.Name;
        _processes = part.Pids.Count;
        Name.Inlines.Clear();
        Name.Inlines.Add(new Run(part.Name));
        if (_processes > 1) Name.Inlines.Add(new Run($"\u00A0 {_processes}") { Foreground = _look.Quiet });
        Name.ToolTip = part.Path;
    }

    private int _processes;
    private string? _partName;
    private readonly AppIcon? _icon;
    private readonly Border? _endHolder;

    public static void AddColumns(Grid grid)
    {
        grid.ColumnDefinitions.Add(new Division { Width = new GridLength(1.27, GridUnitType.Star) });
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new Division());
    }

    public void Show(Snapshot s, Func<Metric, double> value)
    {
        foreach (var (m, i) in _columns.Select((m, i) => (m, i)))
        {
            double v = value(m);
            _cells[i].Text.Text = m is Metric.Gpu or Metric.GpuMemory && s.GpuName == null ? "–" : Look.Format(m, v);
            if (_look.Calm)
            {
                // Only the number changes: gray when nearly idle, the tile's color at a quarter of the PC or more.
                double total = SpikeDetector.Total(s, m);
                _cells[i].Text.Foreground = SpikeDetector.IsIdle(s, m, v) ? _look.Quiet : total > 0 && v >= total / 4 ? _accents[i] : _look.Text;
                continue;
            }
            // Full strength at a third of the CPU, half the GPU, or a third of the memory.
            double full = m switch { Metric.Cpu => 33, Metric.Gpu => 50, Metric.GpuMemory => s.GpuMemoryTotal / 3.0, Metric.Memory => s.MemoryTotal / 3.0, _ => SpikeDetector.Total(s, m) };
            double heat = full > 0 && v > 0 ? Math.Clamp(v / full, 0, 1) : 0;
            _cells[i].Cell.Background = _look.Tint(m, Math.Round(heat * 0.30, 2));
        }
    }

    /// <summary>The numbers in words, for screen readers: "6% CPU, 3.4 GB memory".</summary>
    public string Spoken => string.Join(", ", _columns.Select((m, i) => $"{_cells[i].Text.Text} {Look.Name(m)}"));

    public void ShowMemoryOnly(double bytes)
    {
        // The other three columns are empty, so the name may run across them.
        Grid.SetColumnSpan(_left, 4);
        foreach (var c in _cells) c.Cell.Background = null;
        _cells[3].Text.Text = Look.Format(Metric.Memory, bytes);
    }
}
