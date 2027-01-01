namespace TaskManager.Window.Ui;

/// <summary>Something that floats over the window until it is closed: a panel, a menu or a question.</summary>
internal sealed class Popup
{
    internal readonly Layer Layer;
    internal readonly bool Menu, Dialog;
    internal Focusable? Return;
    internal bool Keyboard;
    private readonly Host _host;
    private readonly Border _frame;
    private readonly Point _at;
    private readonly bool _above;
    private Action? _closed;

    private Popup(Host host, Element content, Brush back, Brush edge, Brush thumb, Point at, bool above, bool menu, bool dialog, Action? closed)
    {
        (_host, _at, _above, Menu, Dialog, _closed) = (host, at, above, menu, dialog, closed);
        _frame = new Border
        {
            Background = back, BorderBrush = edge, BorderThickness = new(1), CornerRadius = 7, Padding = new(1), Child = new ScrollViewer { Child = content, Thumb = thumb },
            HorizontalAlignment = dialog ? HorizontalAlignment.Center : HorizontalAlignment.Stretch, VerticalAlignment = dialog ? VerticalAlignment.Center : VerticalAlignment.Stretch
        };
        Layer = new Layer { Window = host, Child = _frame, Background = dialog ? new Brush(Color.FromArgb(0x70, 0, 0, 0)) : null };
        host.Add(this);
    }

    public static Popup Panel(Host host, Element content, Brush back, Brush edge, Brush thumb, Point at, Action? closed = null) => new(host, content, back, edge, thumb, at, false, false, false, closed);

    internal void Place(Size room)
    {
        if (Dialog) { Layer.Measure(room); Layer.Arrange(new(0, 0, room.Width, room.Height)); return; }
        var s = Layer.Measure(new(Math.Max(0, room.Width - 16), Math.Max(0, room.Height - 16)));
        Layer.Arrange(new(Math.Clamp(_at.X, 8, Math.Max(8, room.Width - s.Width - 8)), Math.Clamp(_above ? _at.Y - s.Height : _at.Y, 8, Math.Max(8, room.Height - s.Height - 8)), s.Width, s.Height));
    }

    internal bool Covers(Point p) => _frame.Bounds.Contains(p);

    public void Close()
    {
        _host.Remove(this);
        var closed = _closed;
        _closed = null;
        closed?.Invoke();
    }

    /// <summary>One line of a menu. Without an action it is a line between groups.</summary>
    public sealed record Item(string Text, Action? Act, bool? Chosen = null);

    public static void ShowMenu(Host host, Look look, IEnumerable<Item> items, Point at, bool above, bool keyboard, Action? closed = null)
    {
        Popup? menu = null;
        var list = new StackPanel { Padding = new(3), MinWidth = 150 };
        foreach (var item in items)
        {
            if (item.Act == null) { list.Children.Add(new Border { Height = 1, Background = look.Line, Margin = new(0, 4, 0, 4) }); continue; }
            var text = look.Label(item.Text, 14);
            var line = new Border { Padding = new(item.Chosen == null ? 10 : 28, 6, 14, 7), Child = text };
            var both = new Grid();
            both.Children.Add(line);
            if (item.Chosen == true) both.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = look.Text, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) });
            var button = new Button(both) { CornerRadius = 4, SpokenName = item.Text + (item.Chosen == true ? ", chosen" : "") };
            button.PointerEntered += () => button.Background = look.Raised;
            button.PointerExited += () => button.Background = null;
            // The menu goes first, because what it does may rebuild the window.
            button.Click += () => { menu!.Close(); item.Act(); };
            list.Children.Add(button);
        }
        menu = new Popup(host, list, look.Page, look.Hover, look.Quiet, at, above, true, false, closed) { Keyboard = keyboard };
        if (keyboard) host.SetFocus(list.Children.OfType<Button>().First(), FocusState.Keyboard);
    }

    /// <summary>A question with one way to go on and one way back. True if the person went on.</summary>
    public static Task<bool> Ask(Host host, Look look, string title, string text, string go)
    {
        var answer = new TaskCompletionSource<bool>();
        var stack = new StackPanel { Width = 400, Padding = new(22, 18, 22, 20) };
        var head = look.Label(title, 19, true);
        var words = look.Label(text, 14);
        (head.TextWrapping, words.TextWrapping, words.Margin) = (TextWrapping.WrapWholeWords, TextWrapping.WrapWholeWords, new(0, 8, 0, 20));
        var buttons = new Grid { ColumnSpacing = 8 };
        for (int i = 0; i < 2; i++) buttons.ColumnDefinitions.Add(new());
        Button yes = new(go) { HorizontalAlignment = HorizontalAlignment.Stretch }, no = new("Cancel") { HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(no, 1);
        buttons.Children.Add(yes);
        buttons.Children.Add(no);
        foreach (var e in new Element[] { head, words, buttons }) stack.Children.Add(e);
        var popup = new Popup(host, stack, look.Page, look.Hover, look.Quiet, default, false, false, true, () => answer.TrySetResult(false));
        yes.Click += () => { answer.TrySetResult(true); popup.Close(); };
        no.Click += popup.Close;
        // Enter on its own is the safe answer.
        host.SetFocus(no, FocusState.Keyboard);
        return answer.Task;
    }
}
