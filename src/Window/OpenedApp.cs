using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>What shows below an app's row when it is open: what it is, where it runs from, and its parts.</summary>
internal sealed class OpenedApp
{
    public readonly StackPanel Root;

    private readonly IPageHost _host;
    private readonly Look _look;
    private readonly Metric[] _columns;
    private readonly Action _ready;
    private readonly StackPanel _parts = new();
    private readonly Dictionary<string, (Row Row, Focusable Shell)> _rows = new();
    private readonly Dictionary<ProcessRef, PartInfo> _known = new();
    private Dictionary<string, AppPart> _now = new();
    private List<string> _order = [];
    private ProcessRef? _heaviest;
    private Metric? _sort;
    private bool _loading, _headed;
    private (Snapshot S, AppUsage App, Metric Sort) _last;

    /// <param name="ready">Called once, when there is something to see.</param>
    public OpenedApp(IPageHost host, Metric[] columns, Action ready)
    {
        (_host, _look, _columns, _ready) = (host, host.Look, columns, ready);
        Root = new StackPanel { Background = _look.Raised, Padding = new Thickness(0, 0, 0, 7), Visibility = Visibility.Collapsed };
    }

    public void Show(Snapshot s, AppUsage app, Metric sort)
    {
        _last = (s, app, sort);
        var missing = app.Pids.Where(p => !_known.ContainsKey(p)).ToList();
        // Until a new part has been looked up, the lines stay as they were.
        if (missing.Count > 0) { if (!_loading) Load(missing); return; }
        if (!_headed) Head(s, app);

        var parts = AppParts.Of(app, _known, _heaviest);
        _heaviest = parts.FirstOrDefault(p => p.Key == "heaviest")?.Pids[0];
        _now = parts.ToDictionary(p => p.Key);
        if (parts.Count == 1) parts.Clear(); // it would only repeat the row above
        var byUse = parts.OrderByDescending(p => Known(SpikeDetector.Value(p.Use, sort))).ThenByDescending(p => p.Use.Memory).Select(p => p.Key).ToList();
        // Sorted when opened or when another tile is clicked. In between nothing moves.
        _order = _sort == sort ? _order.Where(byUse.Contains).Concat(byUse.Except(_order)).ToList() : byUse;
        _sort = sort;
        foreach (string gone in _rows.Keys.Except(_order).ToList()) { _parts.Children.Remove(_rows[gone].Shell); _rows.Remove(gone); }
        foreach (var (key, i) in _order.Select((k, i) => (k, i)))
        {
            var part = _now[key];
            if (!_rows.TryGetValue(key, out var line)) _rows[key] = line = Line(key);
            line.Row.ShowPart(part);
            line.Row.Show(s, m => SpikeDetector.Value(part.Use, m));
            line.Shell.SpokenName = $"{part.Name}, {part.Pids.Count}, {line.Row.Spoken}";
            if (i < _parts.Children.Count && _parts.Children[i] == line.Shell) continue;
            _parts.Children.Remove(line.Shell);
            _parts.Children.Insert(i, line.Shell);
        }
        if (Root.Visibility == Visibility.Visible) return;
        Root.Visibility = Visibility.Visible;
        _ready();
    }

    private static double Known(double v) => double.IsNaN(v) ? 0 : v;

    private async void Load(List<ProcessRef> missing)
    {
        _loading = true;
        Dictionary<ProcessRef, PartInfo> found = [];
        try { found = await Task.Run(() => AppParts.Read(missing)); }
        catch (InvalidOperationException) { } // the process list couldn't be read
        foreach (var pid in missing) _known[pid] = found.GetValueOrDefault(pid) ?? new(null, PartRole.Unknown, null);
        _loading = false;
        Show(_last.S, _last.App, _last.Sort);
    }

    private (Row, Focusable) Line(string key)
    {
        var row = new Row(_look, "", group: false, _columns, part: true);
        var shell = new Focusable { Child = row.Root };
        AppMenu.Attach(shell, _host, () => !_now.TryGetValue(key, out var part) ? (null, null, null)
            : (part.Path, _last.App.Group == AppGroup.Windows ? null : part.Pids.Count == 1 ? "End this one" : $"End these {part.Pids.Count}", () => _host.EndPart(_last.App, part)));
        return (row, shell);
    }

    private void Head(Snapshot s, AppUsage app)
    {
        _headed = true;
        var about = _look.Label(" ", 13); // keeps its place while the file's signature is checked
        about.TextWrapping = TextWrapping.Wrap;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        words.Children.Add(about);
        var where = _look.Label("", 12.5, color: _look.Quiet);
        where.TextWrapping = TextWrapping.Wrap;
        var grid = new Grid { Padding = new Thickness(_look.Calm ? 40 : 34, 1, 14, 9), ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new Division());
        grid.ColumnDefinitions.Add(new Division { Width = GridLength.Auto });
        grid.Children.Add(words);
        if (app.Path is { } path)
        {
            words.Children.Add(where);
            where.Text = Path.GetDirectoryName(path) ?? path;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (text, act) in new (string, Action)[] { ("Open folder", () => AppMenu.OpenFolder(path, _host)), ("Look it up online", () => AppMenu.LookUp(path, _host)) })
            {
                var b = new Button(text) { FontSize = 13, Padding = new Thickness(10, 3, 10, 4) };
                b.Click += () => act();
                buttons.Children.Add(b);
            }
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
        }
        Root.Children.Add(grid);
        Root.Children.Add(_parts);
        Describe(s, app, about, where);
    }

    private async void Describe(Snapshot s, AppUsage app, TextBlock about, TextBlock where)
    {
        var (description, company, maker) = app.Path is not { } path ? ("", "", null) : await Task.Run(() =>
        {
            var (d, c) = AboutApp.Read(path);
            return (d, c, Signature.Maker(path));
        });
        string text = AboutApp.Describe(app.Name, app.Path, description, company, maker);
        if (app.Group != AppGroup.Windows && app.Pids.Count > 0)
        {
            bool mystery = maker == null && description == "";
            if (mystery) where.Text = app.Path ?? "";
            var first = app.Pids.Where(p => _known[p].Path == app.Path).DefaultIfEmpty(app.Pids[0]).MinBy(p => p.Created)!;
            var parent = _known[first].Parent;
            string? by = parent == null ? null : s.Apps.FirstOrDefault(a => a.Pids.Contains(parent))?.Name;
            text += " " + AboutApp.Started(app.Name, by, mystery, DateTime.FromFileTime(first.Created), s.Time);
        }
        about.Text = text.Trim();
    }
}
