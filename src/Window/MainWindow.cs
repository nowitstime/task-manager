using System.Diagnostics;
using TaskManager.Core;

namespace TaskManager.Window;

internal sealed class MainWindow : Host, IPageHost
{
    public const string WindowTitle = "Better Task Manager";

    private readonly MonitorClient _monitor;
    private readonly Grid _root = new();
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 1000 };

    private LookChoice _choice = LookChoice.Load(Environment.GetCommandLineArgs());
    private Look _look = null!;
    private ListPage[] _pages = [];
    private readonly PageState[] _states = [new(Metric.Memory), new(Metric.Drives)];
    private int _page = Picture.Asked?.Page ?? 0;
    private DateTime _saidUntil;
    private StackPanel _corner = null!;
    private TextBlock _note = null!;
    private int? _drive; // the picked one, by number

    public Host Window => this;
    public Look Look => _look;
    public Ranking Ranking => _ranking;
    public Snapshot? Last => _last;
    public string Query => _query;
    public bool MenuOpen { get; set; }

    private Snapshot? _last;
    private DateTime _lastArrived;
    private List<HistoryPoint> _history = [];
    private readonly Ranking _ranking = new();
    private readonly Dictionary<(AppGroup, string), Ending> _ending = new();

    private sealed class Ending
    {
        public required List<ProcessRef> Pids;
        public DateTime Asked;
        public bool Force;
        public string Text = "Closing…";
    }

    public MainWindow()
    {
        Text = WindowTitle;
        Icon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        Root.Child = _root;
        MakeTip = text =>
        {
            var words = _look.Label(text, 12.5);
            words.TextWrapping = TextWrapping.Wrap;
            return new Border { Child = words, Background = _look.Page, BorderBrush = _look.Hover, BorderThickness = new(1), CornerRadius = 4, Padding = new(9, 5, 9, 6) };
        };
        CreateHandle();
        SizeToScreen();
        Build();
        Resized += () => _pages[_page].FitCharts();
        ThemeChanged += () => { if (_choice.Theme == Shade.SameAsWindows && _look.Dark != WindowsIsDark) { Build(); ShowAll(); } };

        _monitor = new MonitorClient(
            reading => OnWindow(() => Receive(reading)),
            trouble => OnWindow(() => _note.Text = trouble));
        if (Picture.Asked is { } picture) TakePicture(picture);
        else _monitor.Start();
        _clock.Tick += (_, _) => Tick();
        _clock.Start();
    }

    // Readings arrive on another thread, and one may still be on its way when the window closes.
    private void OnWindow(Action act)
    {
        try { BeginInvoke(act); }
        catch (InvalidOperationException) { }
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        if (_monitor == null || Picture.Asked != null) return;
        if (WindowState == System.Windows.Forms.FormWindowState.Minimized) _monitor.Stop(); else _monitor.Start();
        if (_maximizeSign != null) _maximizeSign.Text = Sign;
    }

    protected override void OnFormClosed(System.Windows.Forms.FormClosedEventArgs e)
    {
        _clock.Stop();
        _monitor.Stop();
        base.OnFormClosed(e);
    }

    // Everything happens in a window that is never shown, so taking a picture disturbs nobody.
    private async void TakePicture(Picture picture)
    {
        if (picture.Reading is { } s) Receive(s);
        else _monitor.Start();
        await Task.Delay(picture.Reading == null ? 3000 : 1000);
        if (picture.Expand is { } name && _last?.Apps.FirstOrDefault(a => a.Name == name) is { } opened)
        {
            _states[_page].Open.Add(opened.Group);
            _states[_page].Expanded = (opened.Group, name);
            ShowAll();
            await Task.Delay(2500);
        }
        Element? shown = null;
        if (picture.Open is { } app && _week.FirstOrDefault(x => x.App == app) is { } spike) shown = ShowPanel(SpikeKey.Of(spike)).Root;
        try { SavePicture(picture.File, shown); }
        finally { Close(); System.Windows.Forms.Application.Exit(); }
    }

    private void SizeToScreen()
    {
        double scale = Px.Scale;
        // The frame around the inside: Windows keeps the sides and the bottom, which are invisible.
        void Fit(int width, int height)
        {
            Size = new(width, height);
            Size = new(width + Size.Width - ClientSize.Width, height + Size.Height - ClientSize.Height);
        }
        if (Picture.Asked is { } picture) { Fit((int)(picture.Width * scale), (int)(picture.Height * scale)); return; }
        MinimumSize = new((int)(820 * scale), (int)(540 * scale));
        StartPosition = System.Windows.Forms.FormStartPosition.Manual;
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        Size = new(Math.Min((int)(1180 * scale), area.Width * 95 / 100), Math.Min((int)(720 * scale), area.Height * 95 / 100));
        Location = new(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
    }

    // Layout

    private void Build()
    {
        bool dark = _choice.Theme is Shade.Dark or Shade.Black || _choice.Theme == Shade.SameAsWindows && WindowsIsDark;
        bool calm = _choice.Style == Style.Calmer;
        _look = new Look(_choice.Theme == Shade.Black ? Shade.Black : dark ? Shade.Dark : Shade.Light, calm);
        _look.Apply();
        _cornerShown = "";
        _open?.Close();
        DarkFrame(dark);
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.Background = _look.Page;
        _root.Padding = new Thickness(0, 0, 0, 8);
        _root.RowDefinitions.Add(new Division { Height = new GridLength(40) });
        _root.RowDefinitions.Add(new Division());
        _root.RowDefinitions.Add(new Division { Height = GridLength.Auto });
        _root.Children.Add(Header());

        _corner = new StackPanel { Padding = new Thickness(14, 13, 14, 8) };
        _pages = new[] { Metrics.Main, Metrics.Activity }.Select((columns, i) => new ListPage(this, columns, _states[i], PickDrive)).ToArray();
        foreach (var page in _pages)
        {
            Grid.SetRow(page.Root, 1);
            _root.Children.Add(page.Root);
        }

        _note = _look.Label("Connecting to the monitor…", 13, color: _look.Quiet);
        var foot = new Grid { Margin = new Thickness(14, 8, 14, 0), ColumnSpacing = 10 };
        foot.ColumnDefinitions.Add(new Division());
        foot.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        foot.Children.Add(_note);
        _search = SearchBox();
        Grid.SetColumn(_search, 1);
        foot.Children.Add(_search);
        var pick = LookButton();
        Grid.SetColumn(pick, 2);
        foot.Children.Add(pick);
        Grid.SetRow(foot, 2);
        _root.Children.Add(foot);
        ShowPage(_page);
    }

    // The two pages and their tabs, in the title bar

    private readonly List<(Button Button, TextBlock Text, Border Line, Ellipse Dot)> _tabs = [];

    private Grid Header()
    {
        var header = new Grid();
        for (int i = 0; i < 3; i++) header.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new Division());
        var name = _look.Label("Task Manager", 13, color: _look.Quiet);
        name.Margin = new Thickness(14, 0, 14, 0);
        header.Children.Add(name);
        _tabs.Clear();
        foreach (var (title, i) in new[] { "CPU, GPU and memory", "Network and drives" }.Select((t, i) => (t, i)))
        {
            var text = _look.Label(title, 14);
            var dot = new Ellipse { Width = 8, Height = 8, Fill = _look.Calm ? _look.AlertText : _look.AlertLine, Visibility = Visibility.Collapsed };
            var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(13, 0, 13, 0) };
            words.Children.Add(text);
            words.Children.Add(dot);
            var line = new Border { Height = 2, Background = _look.Text, VerticalAlignment = VerticalAlignment.Bottom };
            var both = new Grid { Background = _look.Page };
            both.Children.Add(words);
            both.Children.Add(line);
            var tab = _look.Flat(both);
            tab.Click += () => ShowPage(i);
            Grid.SetColumn(tab, i + 1);
            header.Children.Add(tab);
            _tabs.Add((tab, text, line, dot));
        }
        // The empty part moves the window, like any title bar.
        name.MovesWindow = true;
        var drag = new Border { Background = _look.Page, MovesWindow = true };
        Grid.SetColumn(drag, 3);
        header.Children.Add(drag);
        var signs = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock Add(string text, string spoken, Action act, uint over)
        {
            var sign = new TextBlock { Symbol = true, Text = text, FontSize = 10, Foreground = _look.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var button = new Button(new Border { Width = 46, Child = sign }) { SpokenName = spoken, IsTabStop = false };
            var lit = over == 0 ? _look.Line : new Brush(Color.FromArgb(255, (byte)(over >> 16), (byte)(over >> 8), (byte)over));
            button.PointerEntered += () => { button.Background = lit; if (over != 0) sign.Foreground = new Brush(Color.FromArgb(255, 255, 255, 255)); };
            button.PointerExited += () => { button.Background = null; sign.Foreground = _look.Text; };
            button.Click += act;
            signs.Children.Add(button);
            if (spoken == "Maximize") Maximize = button;
            return sign;
        }
        Add("\uE921", "Minimize", () => WindowState = System.Windows.Forms.FormWindowState.Minimized, 0);
        _maximizeSign = Add(Sign, "Maximize", () => WindowState = WindowState == System.Windows.Forms.FormWindowState.Maximized ? System.Windows.Forms.FormWindowState.Normal : System.Windows.Forms.FormWindowState.Maximized, 0);
        Add("\uE8BB", "Close", Close, 0xC42B1C);
        header.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        Grid.SetColumn(signs, 4);
        header.Children.Add(signs);
        return header;
    }

    private TextBlock? _maximizeSign;
    private string Sign => WindowState == System.Windows.Forms.FormWindowState.Maximized ? "\uE923" : "\uE922";

    private void ShowPage(int page)
    {
        _page = page;
        for (int i = 0; i < _pages.Length; i++)
        {
            bool on = i == page;
            _pages[i].Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            _tabs[i].Text.Foreground = on ? _look.Text : _look.Quiet;
            _tabs[i].Text.Bold = on;
            _tabs[i].Line.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        _pages[page].Take(_corner);
        _cornerShown = "";
        _note.Text = _last == null ? _note.Text : Hint;
        ShowAll();
        _pages[page].FitCharts();
    }

    private void PickDrive(int disk)
    {
        if (_drive == disk || _last == null) return;
        _drive = disk;
        _last = WithPicked(_last);
        _ranking.Restart(Metric.Drive, _last);
        ShowAll();
    }

    // Until one is picked, the drive Windows is on.
    private Snapshot WithPicked(Snapshot s)
    {
        string home = Path.GetPathRoot(Environment.SystemDirectory)![..1];
        var picked = s.Drives.FirstOrDefault(d => d.Disk == _drive) ?? s.Drives.FirstOrDefault(d => d.Letters.Contains(home)) ?? s.Drives.FirstOrDefault();
        foreach (var a in s.Apps) a.OnPicked = a.OnDrives == null ? null : picked == null ? 0 : a.OnDrives.GetValueOrDefault(picked.Letters);
        return s with { Picked = picked };
    }

    // Search: only matching apps, from every group

    private string _query = Picture.Asked?.Search ?? "";
    private TextEntry _search = null!;

    private TextEntry SearchBox()
    {
        var box = new TextEntry
        {
            Text = _query, Placeholder = "Find an app", Width = 190, FontSize = 13, Padding = new Thickness(9, 4, 6, 5), Foreground = _look.Text, Quiet = _look.Quiet,
            Background = _look.Field, BorderBrush = _look.Line, BorderThickness = new(1), CornerRadius = 4, VerticalAlignment = VerticalAlignment.Center,
            SpokenName = "Find an app", ToolTip = "Or just start typing. Esc clears it."
        };
        box.Show();
        box.TextChanged += () =>
        {
            if (box.Text.Trim() == _query) return;
            _query = box.Text.Trim();
            foreach (var page in _pages) page.Arrange(resort: true);
            _pages[_page].FitCharts();
        };
        box.KeyDown = key =>
        {
            if (key != Key.Escape) return false;
            box.Text = "";
            SetFocus(null, FocusState.Unfocused);
            return true;
        };
        return box;
    }

    // Typing anywhere in the window starts a search.
    protected override void Typed(char c)
    {
        _search.Text += c;
        SetFocus(_search, FocusState.Pointer);
    }

    protected override bool Shortcut(char c)
    {
        if (c != 'F') return false;
        SetFocus(_search, FocusState.Pointer);
        SelectTyped();
        return true;
    }

    private Button LookButton()
    {
        var button = new Button("Theme") { FontSize = 13, Padding = new Thickness(10, 3, 10, 4) };
        button.Click += () =>
        {
            var items = new List<Popup.Item>();
            foreach (var (theme, text) in new[] { (Shade.SameAsWindows, "Same as Windows"), (Shade.Light, "Light"), (Shade.Dark, "Dark"), (Shade.Black, "Black (OLED)") })
                items.Add(new(text, () => Pick(_choice with { Theme = theme }), _choice.Theme == theme));
            items.Add(new("", null));
            foreach (var (style, text) in new[] { (Style.Calmer, "Calmer style"), (Style.Original, "Original style") })
                items.Add(new(text, () => Pick(_choice with { Style = style }), _choice.Style == style));
            Popup.ShowMenu(this, _look, items, new(button.Bounds.X, button.Bounds.Y - 4), above: true, keyboard: button.FocusState == FocusState.Keyboard);
        };
        return button;
    }

    private void Pick(LookChoice choice)
    {
        if (choice == _choice) return;
        _choice = choice;
        _choice.Save();
        string note = _note.Text;
        Build();
        _note.Text = _last == null ? note : Hint;
        ShowAll();
    }

    private string Hint => _look.Calm ? _page == 1 ? "Click a drive to see more about it." + (_last?.AppsMeasured == true ? "" : " Drive speeds for apps include data Windows had in memory.")
        : "Click a tile to sort by it. Click an app to see its parts."
        : "Stronger color means heavier use. Click a tile or a group to see every app.";

    // Readings

    private void Receive(Snapshot s)
    {
        if (s.History != null) _history = s.History;
        else _history.Add(HistoryPoint.Of(s));
        _history.RemoveAll(h => (s.Time - h.Time).TotalSeconds is > 120 or < 0);

        // A drive that has just become too busy is the one to look at.
        if (s.Spikes.FirstOrDefault(x => x.Active && x.Metric == Metric.Drive && !_seen.Contains(x.Start)) is { } busy
            && s.Drives.FirstOrDefault(d => d.Name == busy.Drive) is { } drive)
        {
            _seen.Add(busy.Start);
            _drive = drive.Disk;
            _ranking.Restart(Metric.Drive, WithPicked(s));
        }
        Remember(s);
        s = WithPicked(s);
        _ranking.Add(s);
        bool first = _last == null;
        _last = s;
        _lastArrived = DateTime.Now;
        if (DateTime.Now >= _saidUntil) _note.Text = Hint;
        ShowAll();
        if (first) _pages[_page].FitCharts();
        Tidy.Up();
    }

    private readonly HashSet<DateTime> _seen = [];

    private void ShowAll()
    {
        if (_last is not { } s) return;
        _pages[_page].Show(s, _history);
        ShowCorner(s);
    }

    // Top left: what is wrong now, then what spiked earlier

    private string _cornerShown = "";
    private readonly List<(Button End, (AppGroup, string) App)> _cornerEnds = [];

    // What the corner says about one thing that is wrong now.
    private sealed record Problem(string App, AppGroup Group, string Title, string Detail, string Id)
    {
        /// <summary>It is explained on the network and drives page, not solved by ending the app.</summary>
        public bool Activity { get; init; }
    }

    private static IEnumerable<Problem> Problems(Snapshot s)
    {
        if (s.Network is { State: not NetworkState.Working } n0)
        {
            var (title, detail) = n0.State switch
            {
                NetworkState.Disconnected => ("Network is disconnected", $"Since {n0.Since:h:mm tt}. No cable or Wi-Fi connection."),
                NetworkState.NoInternet => ("No internet", $"Since {n0.Since:h:mm tt}. Connected to your network, but not beyond it."),
                _ => ("Nothing is coming back", $"Apps have been sending since {n0.Since:h:mm tt} without an answer.")
            };
            yield return new("", AppGroup.Windows, title, detail, $"network{n0.Since.Ticks}") { Activity = true };
        }
        foreach (var a in s.Apps.Where(a => a.StuckSince != null))
        {
            int minutes = (int)(s.Time - a.StuckSince!.Value).TotalMinutes;
            yield return new(a.Name, a.Group, $"{a.Name} is not responding", minutes < 1 ? "For less than a minute" : minutes < 60 ? $"For {minutes} min" : $"Since {a.StuckSince:h:mm tt}", $"stuck{a.StuckSince.Value.Ticks}");
        }
        foreach (var x in s.Spikes.Where(x => x.Active && x.Metric >= Metric.Download))
        {
            string who = x.App == "" ? "" : x.Guess ? $"Probably {x.App}. " : $"Mostly {x.App}. ";
            yield return x.Metric == Metric.Drive
                ? new(x.App, x.Group, $"{x.Drive} is busy", (who + (s.Drives.Any(d => d.Name == x.Drive && d.Slow) ? "Other apps are waiting." : "")).Trim(), $"spike{x.Start.Ticks}") { Activity = true }
                : new(x.App, x.Group, $"{Look.Name(x.Metric)} is high", who + $"Up to {Look.Format(x.Metric, x.Peak)}.", $"spike{x.Start.Ticks}") { Activity = true };
        }
        foreach (var x in s.Spikes.Where(x => x.Active && !x.Usual && x.Metric < Metric.Download))
            yield return new(x.App, x.Group, x.App, Look.Hit(x), $"spike{x.Start.Ticks}");
        foreach (var n in s.Notices)
        {
            // A spike already says it.
            if (n.Kind == NoticeKind.Unusual && s.Spikes.Any(x => x.Active && !x.Usual && x.App == n.App && x.Metric == n.Metric)) continue;
            string value = Look.Format(n.Metric, n.Value) + (n.Metric is Metric.Cpu or Metric.GpuMemory or Metric.Gpu ? $" {Look.Name(n.Metric)}" : "");
            yield return n.Kind == NoticeKind.Unusual
                ? new(n.App, n.Group, $"{n.App}: {value}", $"Normally near {Look.Format(n.Metric, n.Normal)}", $"unusual{n.Start.Ticks}")
                : new(n.App, n.Group, $"{n.App} keeps growing", $"Memory {Look.Format(Metric.Memory, n.Normal)} to {Look.Format(Metric.Memory, n.Value)} since {n.Start:h:mm tt}", $"growing{n.Start.Ticks}");
        }
    }

    private void ShowCorner(Snapshot s)
    {
        var all = Problems(s).ToList();
        var now = all.Take(2).ToList();
        var earlier = SpikeLines.LastDay(_week, s.Time).Where(l => !_normal.Keys.Contains(l.Key)).ToList();
        bool Running(Problem p) => !p.Activity && p.Group != AppGroup.Windows && s.Apps.Any(a => a.Name == p.App && a.Group == p.Group);
        string state = string.Join("|", earlier.Select(l => $"{l.Key}{l.Spikes.Count}{l.Last.Start.Ticks}{l.Last.End?.Ticks}")) + "#" + _normal.Keys.Count + "#" + string.Join("|", now.Select(p => p + "" + Running(p))) +
            all.Count + s.Time.Date;
        if (state != _cornerShown)
        {
            _cornerShown = state;
            _corner.Children.Clear();
            _cornerEnds.Clear();
            foreach (var p in now) _corner.Children.Add(Alert(p, Running(p)));
            if (all.Count > now.Count) _corner.Children.Add(_look.Label($"and {all.Count - now.Count} more", 13, color: _look.Quiet));
            if (now.Count == 0)
            {
                var fine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                fine.Children.Add(new TextBlock { Symbol = true, Text = "\uE73E", FontSize = 15, Foreground = _look.Good, VerticalAlignment = VerticalAlignment.Center });
                fine.Children.Add(_look.Label("Everything is normal", 16, true));
                _corner.Children.Add(fine);
            }
            var heading = _look.Label("Last 24 hours", 14, true, _look.Quiet);
            heading.Margin = new Thickness(0, 13, 0, 1);
            _corner.Children.Add(heading);
            if (earlier.Count == 0) _corner.Children.Add(_look.Label("Nothing out of the ordinary", 13, color: _look.Quiet));
            int room = Math.Max(1, 3 - now.Count);
            foreach (var line in earlier.Take(room)) _corner.Children.Add(SpikeButton(line, s));
            if (earlier.Count > room) _corner.Children.Add(Link($"{earlier.Count - room} more", from => ShowList(from, earlier.Skip(room).Select(l => SpikeButton(l, s)))));
            if (_normal.Keys.Count > 0) _corner.Children.Add(Link($"{_normal.Keys.Count} marked as normal", ShowNormal));
        }
        _tabs[1].Dot.Visibility = all.Any(p => p.Activity) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (button, key) in _cornerEnds) ShowEndText(button, key);
    }

    private Border Alert(Problem p, bool canEnd)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var who = _look.Label(p.Title, 15, true, _look.AlertText);
        var what = _look.Label(p.Detail, 13, color: _look.Calm ? _look.Quiet : _look.Text);
        foreach (var t in new[] { who, what }) (t.TextWrapping, t.MaxLines) = (TextWrapping.WrapWholeWords, 3);
        words.Children.Add(who);
        if (p.Detail != "") words.Children.Add(what);
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new Division());
        grid.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        grid.Children.Add(words);
        if (canEnd)
        {
            var key = (p.Group, p.App);
            var end = new Button("End") { FontSize = 14, BorderBrush = _look.AlertLine, VerticalAlignment = VerticalAlignment.Center };
            end.SpokenName = $"End {p.App}";
            end.Click += () => EndApp(key);
            _cornerEnds.Add((end, key));
            Grid.SetColumn(end, 1);
            grid.Children.Add(end);
        }
        if (p.Activity && _page == 0)
        {
            var show = new Button("Show") { FontSize = 14, BorderBrush = _look.AlertLine, VerticalAlignment = VerticalAlignment.Center };
            show.SpokenName = "Show this on the network and drives page";
            show.Click += () => ShowPage(1);
            Grid.SetColumn(show, 1);
            grid.Children.Add(show);
        }
        return new Border
        {
            Background = _look.AlertBack, BorderBrush = _look.AlertLine, BorderThickness = new Thickness(_look.Calm ? 1 : 0),
            CornerRadius = 6, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), Child = grid
        };
    }

    // The last 24 hours: each line opens a week of itself

    private readonly NormalList _normal = new();
    private List<Spike> _week = [];
    private List<Session> _running = [];
    private Popup? _open;

    // The first message after connecting has the whole week. After that only what changed is new.
    private void Remember(Snapshot s)
    {
        if (s.Week != null) (_week, _running) = (s.Week, s.Running ?? []);
        else if (_running.Count > 0) Session.Extend(_running, s.Time);
        var latest = s.Spikes.Select(x => (x.Metric, x.Start)).ToHashSet();
        var from = SpikeLines.FirstDay(s.Time);
        _week = [.. s.Spikes, .. _week.Where(x => !latest.Contains((x.Metric, x.Start)) && (x.End ?? x.Start) >= from)];
    }

    private Button SpikeButton(SpikeLine line, Snapshot s)
    {
        var button = SpikePanel.Line(_look, line, s.Apps.FirstOrDefault(a => a.Name == line.Key.App)?.Path, s.Time);
        button.Click += () => ShowPanel(line.Key, button);
        return button;
    }

    private SpikePanel ShowPanel(SpikeKey key, Button? from = null)
    {
        var now = _last!.Time;
        var panel = new SpikePanel(_look, SpikeLines.Week(_week, key, now), _running, now,
            markNormal: () => { _normal.Set(key, true); _open?.Close(); ShowAll(); }, close: () => _open?.Close());
        Show(panel.Root, from);
        return panel;
    }

    private void ShowNormal(Button from)
    {
        var list = new StackPanel { Width = 330, Padding = new Thickness(16, 13, 16, 14), Spacing = 8, Background = _look.Page };
        list.Children.Add(_look.Label("Marked as normal", 16, true));
        foreach (var key in _normal.Keys.ToList())
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new Division());
            row.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
            var words = new StackPanel();
            words.Children.Add(_look.Label(key.App == "" ? "Unknown app" : key.App, 14));
            words.Children.Add(_look.Label((key.Drive ?? Look.Name(key.Metric)) + (key.Rival ? ", beside a full-screen app" : ""), 13, color: _look.Quiet));
            row.Children.Add(words);
            var again = new Button("List it again") { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            again.SpokenName = $"List {key.App} again";
            again.Click += () =>
            {
                _normal.Set(key, false);
                list.Children.Remove(row);
                if (_normal.Keys.Count == 0) _open?.Close();
                ShowAll();
            };
            Grid.SetColumn(again, 1);
            row.Children.Add(again);
            list.Children.Add(row);
        }
        Show(list, from);
    }

    private void ShowList(Button from, IEnumerable<Button> lines)
    {
        var list = new StackPanel { Width = 290, Padding = new Thickness(16, 10, 16, 12), Background = _look.Page };
        foreach (var line in lines) list.Children.Add(line);
        Show(list, from);
    }

    // Just below what was clicked.
    private void Show(Element content, Button? from)
    {
        _open?.Close();
        var corner = _corner.Bounds;
        double below = from != null && _corner.Children.Contains(from) ? from.Bounds.Bottom : corner.Y + 100;
        _open = Popup.Panel(this, content, _look.Page, _look.Hover, _look.Quiet, new(corner.X + 8, below + 2), () => _open = null);
    }

    private Button Link(string text, Action<Button> click)
    {
        var words = _look.Label(text, 13, color: _look.Quiet);
        words.Margin = new Thickness(7, 2, 7, 3);
        var link = _look.Flat(words);
        link.Margin = new Thickness(-8, 1, -8, 0);
        link.Click += () => click(link);
        return link;
    }

    // Ending apps: ask nicely first, offer force after five seconds

    // For tests: with "--only-end name" nothing else can be ended, whatever gets clicked.
    private static readonly string? OnlyEnd = Environment.GetCommandLineArgs() is var args && Array.IndexOf(args, "--only-end") is >= 0 and int i ? args.ElementAtOrDefault(i + 1) ?? "" : null;

    private bool MayEnd(string app)
    {
        if (OnlyEnd == null || OnlyEnd == app) return true;
        Say($"This is a test, so {app} was not ended.");
        return false;
    }

    public void EndApp((AppGroup Group, string Name) key)
    {
        if (!MayEnd(key.Name)) return;
        var app = _last?.Apps.FirstOrDefault(a => a.Group == key.Group && a.Name == key.Name);
        if (app == null || key.Group == AppGroup.Windows) return;
        if (_ending.TryGetValue(key, out var ending) && ending.Force) { _ = Force(key, app.Pids); return; }
        if (ending != null) return;
        bool asked = AppEnder.AskToClose(app.Pids);
        // With no window to ask, the only way is force, and that takes a second click.
        _ending[key] = new Ending { Pids = app.Pids, Asked = DateTime.Now, Force = !asked, Text = asked ? "Closing…" : "Force end" };
        ShowAll();
    }

    private async Task Force((AppGroup, string Name) key, List<ProcessRef> pids)
    {
        var ending = _ending[key];
        ending.Pids = pids;
        ending.Force = false;
        ending.Text = "Ending…";
        ending.Asked = DateTime.Now;
        ShowAll();
        var result = await Task.Run(() => AppEnder.Force(pids));
        if (result == EndResult.NeedsPermission) result = await Task.Run(() => ForceAsAdministrator(pids.Where(AppEnder.IsRunning).ToList()));
        if (result != EndResult.Ended)
        {
            _ending.Remove(key);
            Say(NotEnded(key.Name, result));
        }
        ShowAll();
    }

    private static string NotEnded(string name, EndResult result) => result == EndResult.Protected
        ? $"{name} is protected by Windows, so it can't be ended." : $"{name} is still running. Ending it needs administrator permission.";

    public void Say(string text)
    {
        _note.Text = text;
        _saidUntil = DateTime.Now.AddSeconds(8);
    }

    // One part at once. Several, or one that takes the rest or unsaved work with it, only after a question.
    public async void EndPart(AppUsage app, AppPart part)
    {
        if (app.Group == AppGroup.Windows || !MayEnd(app.Name)) return;
        var pids = part.Pids.ToList();
        bool whole = part.Role == PartRole.Main, window = OpenWindows.Pids().Overlaps(pids.Select(p => p.Pid));
        if (pids.Count > 1 || whole || window || part.IsWindowContents)
        {
            string title = pids.Count > 1 ? $"End these {pids.Count} parts of {app.Name}?" : $"End {(whole ? app.Name : part.Name)}?";
            string text = part.IsWindowContents ? $"What {app.Name} shows will go blank until you restart it. Unsaved work may be lost."
                : part.Role is PartRole.Page or PartRole.Extension && !whole ? "Pages stop until you reload them, and anything typed into them is lost."
                : whole ? $"This is the main part, so all of {app.Name} closes. Unsaved work will be lost." : "Unsaved work in them will be lost. Whatever uses them may stop working.";
            MenuOpen = true;
            try { if (!await Popup.Ask(this, _look, title, text, pids.Count > 1 ? $"End {pids.Count}" : "End")) return; }
            finally { MenuOpen = false; }
        }
        var result = await Task.Run(() => AppEnder.Force(pids));
        if (result == EndResult.NeedsPermission) result = await Task.Run(() => ForceAsAdministrator(pids.Where(AppEnder.IsRunning).ToList()));
        string name = part.Name.StartsWith("The ") ? app.Name : part.Name;
        Say(result != EndResult.Ended ? NotEnded(name, result) : part.Role == PartRole.Page && !part.IsWindowContents ? "Ended. Reload the page in the browser to bring it back." : $"Ended {name}.");
    }

    private static EndResult ForceAsAdministrator(List<ProcessRef> pids)
    {
        if (pids.Count == 0) return EndResult.Ended;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--end " + string.Join(' ', pids.Select(x => $"{x.Pid}:{x.Created}")))
            { UseShellExecute = true, Verb = "runas" });
            p!.WaitForExit();
            return p.ExitCode == 0 ? EndResult.Ended : EndResult.Protected;
        }
        catch (System.ComponentModel.Win32Exception) { return EndResult.NeedsPermission; } // the person said no
    }

    private void Tick()
    {
        foreach (var (key, e) in _ending.ToList())
        {
            double seconds = (DateTime.Now - e.Asked).TotalSeconds;
            if (!e.Pids.Any(AppEnder.IsRunning)) _ending.Remove(key);
            else if (!e.Force && seconds >= 5) { e.Force = true; e.Text = "Force end"; }
            else if (e.Force && seconds >= 30) _ending.Remove(key); // changed their mind
        }
        if (_last != null && (DateTime.Now - _lastArrived).TotalSeconds > 6) _note.Text = "Waiting for new readings…";
        _pages[_page].ShowEnding();
        foreach (var (button, key) in _cornerEnds) ShowEndText(button, key);
    }

    public void ShowEnding((AppGroup, string) key, Row row)
    {
        if (row.End == null) return;
        row.KeepEnd = _ending.ContainsKey(key) || _last?.Apps.Any(a => a.StuckSince != null && a.Group == key.Item1 && a.Name == key.Item2) == true;
        ShowEndText(row.End, key);
        row.End.SpokenName = $"{row.End.Text} {key.Item2}";
    }

    private void ShowEndText(Button button, (AppGroup, string) key)
    {
        _ending.TryGetValue(key, out var e);
        button.Text = e?.Text ?? "End";
        button.IsEnabled = e == null || e.Force;
        button.ToolTip = e is { Force: true } ? "Ends it at once. Unsaved work will be lost." : null;
    }
}
