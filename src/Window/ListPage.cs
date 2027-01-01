using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>What a page remembers when its looks change.</summary>
internal sealed class PageState(Metric sort)
{
    public Metric Sort = sort;
    public readonly HashSet<AppGroup> Open = [AppGroup.YourApps];

    /// <summary>The one app whose row is open.</summary>
    public (AppGroup Group, string Name)? Expanded;
}

/// <summary>What the pages need from the window.</summary>
internal interface IPageHost
{
    Host Window { get; }
    Look Look { get; }
    Ranking Ranking { get; }
    Snapshot? Last { get; }
    string Query { get; }
    void EndApp((AppGroup Group, string Name) key);
    void EndPart(AppUsage app, AppPart part);
    void ShowEnding((AppGroup, string) app, Row row);

    /// <summary>Shows a short message at the bottom of the window for a few seconds.</summary>
    void Say(string text);

    /// <summary>While a right-click menu is open, the rows hold still.</summary>
    bool MenuOpen { get; set; }
}

/// <summary>One page: the status corner and four tiles, above a list of apps in groups with the same four columns.</summary>
internal sealed class ListPage
{
    private static readonly (AppGroup Group, string Title)[] Groups =
        [(AppGroup.YourApps, "Your apps"), (AppGroup.Background, "Background apps"), (AppGroup.Windows, "Windows")];

    public readonly Grid Root;
    private readonly IPageHost _host;
    private readonly Look _look;
    private readonly Metric[] _columns;
    private readonly PageState _state;
    private readonly Grid _top = new();
    private readonly Dictionary<Metric, Tile> _tiles = new();
    private readonly DriveList? _drives;
    private readonly Dictionary<AppGroup, Row> _groupRows = new();
    private readonly Dictionary<AppGroup, Button> _groupButtons = new();
    private readonly Dictionary<(AppGroup, string), Row> _appRows = new();
    private readonly Dictionary<AppGroup, List<string>> _order = new();
    private readonly Row? _rest;
    private readonly StackPanel _rows;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _nothing;
    private DateTime _sorted;
    private OpenedApp? _opened;
    private (AppGroup, string)? _openedKey;
    private bool _pointerOnRows;
    private double _chartHeight = 56;

    /// <param name="pickDrive">Called with the number of the drive that was clicked.</param>
    public ListPage(IPageHost host, Metric[] columns, PageState state, Action<int> pickDrive)
    {
        (_host, _look, _columns, _state) = (host, host.Look, columns, state);
        // From edge to edge, and always down to the footer: tiles, the list, then the memory line.
        Root = new Grid
        {
            Background = _look.Card, BorderBrush = _look.Line,
            BorderThickness = new Thickness(0, 1, 0, 1)
        };
        Root.RowDefinitions.Add(new Division { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new Division());
        Root.RowDefinitions.Add(new Division { Height = GridLength.Auto });

        Row.AddColumns(_top);
        for (int i = 0; i < columns.Length; i++)
        {
            var metric = columns[i];
            Element tile;
            if (metric == Metric.Drives)
            {
                _drives = new DriveList(_look, () => SortBy(metric), disk => { pickDrive(disk); SortBy(Metric.Drive); });
                tile = _drives.Root;
            }
            else
            {
                _tiles[metric] = new Tile(_look, metric);
                _tiles[metric].Root.Click += () => SortBy(metric);
                if (_look.Calm) _tiles[metric].ChartHeight = _chartHeight;
                tile = _tiles[metric].Root;
            }
            Grid.SetColumn(tile, i + 1);
            _top.Children.Add(tile);
        }
        MarkSort();
        Root.Children.Add(_top);

        _rows = new StackPanel { Background = _look.Card, VerticalAlignment = VerticalAlignment.Top };
        _rows.PointerEntered += () => _pointerOnRows = true;
        _rows.PointerExited += () => _pointerOnRows = false;
        foreach (var (group, _) in Groups)
        {
            _groupRows[group] = new Row(_look, "", group: true, columns);
            var b = _groupButtons[group] = _look.Flat(_groupRows[group].Root);
            b.Click += () => { if (_host.Query != "") return; if (!_state.Open.Remove(group)) _state.Open.Add(group); Arrange(resort: true); FitCharts(); };
        }
        _scroll = new ScrollViewer { Child = _rows, Thumb = _look.Quiet };
        Grid.SetRow(_scroll, 1);
        Root.Children.Add(_scroll);
        if (columns.Contains(Metric.Memory))
        {
            _rest = new Row(_look, Row.RestName, group: false, columns);
            _rest.Name.Margin = new Thickness(-19, 0, 0, 0);
            _rest.Root.ToolTip = "Memory Windows and drivers use, and memory shared between apps";
            Grid.SetRow(_rest.Root, 2);
            Root.Children.Add(_rest.Root);
        }
        _nothing = _look.Label("", 14, color: _look.Quiet);
        _nothing.Margin = new Thickness(16, 14, 16, 14);
        Arrange(resort: true);
    }

    /// <summary>Moves the status corner, which both pages show, to this one.</summary>
    public void Take(StackPanel corner)
    {
        (corner.Parent as Panel)?.Children.Remove(corner);
        _top.Children.Add(corner);
    }

    public void SortBy(Metric metric)
    {
        _state.Sort = metric;
        MarkSort();
        _state.Open.Add(AppGroup.YourApps);
        Arrange(resort: true);
        FitCharts();
    }

    private void Toggle((AppGroup, string) key)
    {
        _state.Expanded = _state.Expanded == key ? null : key;
        Arrange(resort: false);
        if (_state.Expanded == null) FitCharts(always: false);
    }

    // An open app keeps the graphs and the rows where they are.
    private bool Holding => _openedKey is { } key && _appRows.ContainsKey(key);

    private void MarkSort()
    {
        foreach (var (m, tile) in _tiles) tile.Selected = m == _state.Sort;
        if (_drives != null) _drives.Selected = _state.Sort == Metric.Drives;
    }

    // The graphs grow into any room the list leaves empty, less one row to spare. Resizing and opening or closing
    // a group always refit them. When apps come and go they only move if the list no longer fits or is far too short.
    public void FitCharts(bool always = true) => _host.Window.Late(() =>
    {
        double window = _host.Window.Room.Height;
        if (!_look.Calm || window <= 0 || Root.Visibility != Visibility.Visible || _host.Query != "" || !always && Holding) return;
        _host.Window.UpdateLayout();
        double least = Math.Clamp(56 + (window - 710) * 0.2, 40, 80);
        double empty = _host.Last == null ? 0 : _scroll.ActualHeight - _rows.ActualHeight;
        if (!always && empty is >= 0 and < 110) return;
        double height = Math.Floor(Math.Clamp(_chartHeight + empty - 32, least, Math.Max(least, window * 0.45)));
        if (Math.Abs(height - _chartHeight) < 1) return;
        _chartHeight = height;
        foreach (var tile in _tiles.Values) tile.ChartHeight = height;
    });

    public void Show(Snapshot s, List<HistoryPoint> history)
    {
        foreach (var (metric, tile) in _tiles)
        {
            var top = _host.Ranking.Top(metric).Select(name => s.Apps.Where(a => a.Name == name).MaxBy(a => SpikeDetector.Value(a, metric)))
                .OfType<AppUsage>().ToList();
            tile.Show(s, top, history.Select(h => (h.Time, metric switch
            {
                Metric.Cpu => h.Cpu, Metric.Gpu => h.Gpu, Metric.GpuMemory => h.GpuMemory, Metric.Memory => h.Memory,
                Metric.Download => h.Down, Metric.Upload => h.Up, _ => s.Picked == null ? 0 : h.Drives?.GetValueOrDefault(s.Picked.Disk) ?? 0
            })).ToList(), metric == Metric.Gpu ? history.Select(h => h.Video).ToList() : null);
        }
        _drives?.Show(s);
        foreach (var (group, row) in _groupRows)
        {
            var apps = s.Apps.Where(a => a.Group == group).ToList();
            row.Show(s, m => m is Metric.Cpu or Metric.Gpu
                ? Math.Min(100, apps.Sum(a => SpikeDetector.Value(a, m))) : apps.Sum(a => SpikeDetector.Value(a, m)));
        }
        _rest?.ShowMemoryOnly(s.MemoryNotTiedToApps);
        Arrange(resort: !_pointerOnRows && !_host.MenuOpen && !Holding && (DateTime.Now - _sorted).TotalSeconds >= 3);
    }

    private IEnumerable<string> InOrder(IEnumerable<string> names)
    {
        var ranking = _host.Ranking;
        var next = _columns.Contains(Metric.Drives) ? Metric.Drives : Metric.Memory;
        return names.OrderByDescending(n => ranking.Rank(n, _state.Sort)).ThenByDescending(n => ranking.Rank(n, next)).ThenBy(n => n);
    }

    private bool Matches(AppUsage app) => _host.Query == "" || app.Name.Contains(_host.Query, StringComparison.CurrentCultureIgnoreCase)
        || Path.GetFileNameWithoutExtension(app.Path ?? "").Contains(_host.Query, StringComparison.OrdinalIgnoreCase);

    // Puts the rows in order. Existing rows are reused, and nothing moves while the pointer is on the list.
    public void Arrange(bool resort)
    {
        var wanted = new List<Element>();
        bool searching = _host.Query != "";
        foreach (var (group, title) in Groups)
        {
            bool open = searching || _state.Open.Contains(group);
            _groupRows[group].Name.Text = (open ? "▾  " : "▸  ") + title;
            _groupButtons[group].SpokenName = title + ", " + _groupRows[group].Spoken + (open ? ", open" : ", closed");
            if (!searching) wanted.Add(_groupButtons[group]);
            if (!open || _host.Last is not { } s) continue;

            var apps = s.Apps.Where(a => a.Group == group && _host.Ranking.IsSettled(a.Name) && Matches(a)).ToDictionary(a => a.Name);
            if (searching && apps.Count > 0) wanted.Add(_groupButtons[group]);
            if (resort || !_order.TryGetValue(group, out var order))
                order = InOrder(apps.Keys).ToList();
            else
                order = order.Where(apps.ContainsKey).Concat(InOrder(apps.Keys.Except(order))).ToList();
            _order[group] = order;
            foreach (string name in order)
            {
                var app = apps[name];
                var key = (group, name);
                if (!_appRows.TryGetValue(key, out var row))
                {
                    _appRows[key] = row = new Row(_look, name, group: false, _columns, canEnd: group != AppGroup.Windows);
                    if (Picture.Asked?.Hover == name) row.Over = true;
                    if (row.End != null) row.End.Click += () => _host.EndApp(key);
                    row.Click!.Click += () => Toggle(key);
                    AppMenu.Attach(row.Click, _host, () => (_host.Last?.Apps.FirstOrDefault(a => a.Group == key.group && a.Name == key.name)?.Path,
                        key.group == AppGroup.Windows ? null : $"End {key.name}", () => _host.EndApp(key)));
                }
                row.ShowApp(app);
                row.Show(s, m => SpikeDetector.Value(app, m));
                _host.ShowEnding(key, row);
                bool expanded = _state.Expanded == key;
                row.Click!.SpokenName = name + ", " + row.Spoken + (app.StuckSince != null ? ", not responding" : "") + (expanded ? ", open" : ", closed");
                if (expanded && _openedKey != key)
                {
                    _openedKey = key;
                    var shell = row.Shell!;
                    // Scrolls only as far as needed. Something taller than the list starts at its top.
                    _opened = new OpenedApp(_host, _columns, () =>
                    {
                        _host.Window.UpdateLayout();
                        _scroll.BringIntoView(shell);
                    });
                }
                row.Below = expanded ? _opened!.Root : null;
                if (expanded) _opened!.Show(s, app, _state.Sort);
                wanted.Add(row.Shell!);
            }
        }
        if (searching && wanted.Count == 0 && _host.Last != null)
        {
            _nothing.Text = $"Nothing running matches \u201C{_host.Query}\u201D.";
            wanted.Add(_nothing);
        }
        if (resort) _sorted = DateTime.Now;
        // A group below an open app has a line of its own already.
        if (_openedKey is { } shown && _appRows.TryGetValue(shown, out var openRow))
            openRow.LineBelow = wanted.IndexOf(openRow.Shell!) is var at && at >= 0 && at + 1 < wanted.Count && !_groupButtons.Values.Contains(wanted[at + 1]);
        if (_state.Expanded is { } gone && _host.Last is { } last && !last.Apps.Any(a => a.Group == gone.Group && a.Name == gone.Name)) _state.Expanded = null;
        if (_state.Expanded != _openedKey) (_opened, _openedKey) = (null, null);

        foreach (var key in _appRows.Keys.Where(k => !wanted.Contains(_appRows[k].Shell!)).ToList())
        {
            _appRows[key].Below = null; // so that it can go into a new row later
            _appRows.Remove(key);
        }
        if (_rows.Children.SequenceEqual(wanted)) return;
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < _rows.Children.Count && _rows.Children[i] == wanted[i]) continue;
            _rows.Children.Remove(wanted[i]);
            _rows.Children.Insert(i, wanted[i]);
        }
        while (_rows.Children.Count > wanted.Count) _rows.Children.RemoveAt(_rows.Children.Count - 1);
        FitCharts(always: false);
    }

    public void ShowEnding()
    {
        foreach (var (key, row) in _appRows) _host.ShowEnding(key, row);
    }
}
