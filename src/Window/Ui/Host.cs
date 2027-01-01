using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;
using Gdi = System.Drawing;

namespace TaskManager.Window.Ui;

/// <summary>The window: lays out and draws the tree, and hands the mouse and the keyboard to it.</summary>
internal partial class Host : Forms.Form
{
    private const int StripHeight = 200;

    public readonly Layer Root = new();
    private readonly List<Popup> _popups = [];
    private readonly List<Action> _late = [];
    private Painter? _painter;
    private bool _awake, _flushing;

    public Host()
    {
        Root.Window = this;
        AutoScaleMode = Forms.AutoScaleMode.None;
        SetStyle(Forms.ControlStyles.Opaque | Forms.ControlStyles.UserPaint | Forms.ControlStyles.AllPaintingInWmPaint | Forms.ControlStyles.Selectable, true);
        _tipDelay.Tick += (_, _) => { _tipDelay.Stop(); ShowTip(); };
        _glide.Tick += (_, _) => Glide();
    }

    /// <summary>What is inside the frame, in units.</summary>
    public Size Room => new(ClientSize.Width / Px.Scale, ClientSize.Height / Px.Scale);
    public bool Hidden => !Visible || WindowState == Forms.FormWindowState.Minimized;

    /// <summary>Runs something just before the next drawing, when everything else has been changed.</summary>
    public void Late(Action act) { _late.Add(act); Wake(); }

    internal void Wake()
    {
        if (_awake || _flushing || !IsHandleCreated || IsDisposed) return;
        _awake = true;
        BeginInvoke(Flush);
    }

    private IEnumerable<Layer> Layers => _popups.Select(p => p.Layer).Prepend(Root).Concat(_tip == null ? [] : [_tip]);

    /// <summary>Puts everything in its place now, without drawing it.</summary>
    public void UpdateLayout()
    {
        // Something that is told its new size may change something else.
        for (int i = 0; i < 4; i++)
        {
            foreach (var popup in _popups) popup.Place(Room);
            Root.Measure(Room);
            Root.Arrange(new(0, 0, Room.Width, Room.Height));
            if (_tip != null) PlaceTip();
            if (!Layers.Any(l => l.Unmeasured || l.Unarranged)) return;
        }
    }

    private void Settle()
    {
        for (int i = 0; i < 4 && _late.Count > 0; i++)
        {
            var now = _late.ToList();
            _late.Clear();
            foreach (var act in now) act();
        }
        UpdateLayout();
    }

    private void Flush()
    {
        _awake = false;
        if (Hidden || IsDisposed) return;
        _flushing = true;
        try
        {
            Settle();
            // The rows may have moved under a pointer that is resting.
            if (_pointer is { } p && Forms.Control.MouseButtons == Forms.MouseButtons.None) { Hover(p); UpdateLayout(); }
            var changed = Changed();
            if (changed.Count == 0) return;
            IntPtr dc = GetDC(Handle);
            try { foreach (var area in changed) PaintTo(dc, area); }
            finally { ReleaseDC(Handle, dc); }
        }
        finally { _flushing = false; }
        if (_late.Count > 0 || Layers.Any(l => l.Unmeasured)) Wake();
    }

    private readonly List<Px> _lost = [];
    /// <summary>An element has been taken out, so what it covered has to be drawn again.</summary>
    internal void Lost(Element e)
    {
        e.Gone(_lost);
        if (e.Contains(_focused)) SetFocus(null, FocusState.Unfocused);
        if (e.Contains(_hover)) { _hover = null; HideTip(); }
        if (e.Contains(_pressed)) _pressed = null;
        Wake();
    }

    private List<Px> Changed()
    {
        var all = new Px(0, 0, ClientSize.Width, ClientSize.Height);
        var list = new List<Px>(_lost);
        _lost.Clear();
        foreach (var layer in Layers) layer.Changes(true, all, list);
        var focus = FocusFrame() ?? default;
        if (focus != _focusDrawn) { list.Add(_focusDrawn); list.Add(focus); _focusDrawn = focus; }
        // Together where that is hardly more to draw.
        var joined = new List<Px>();
        foreach (var next in list.Select(r => r.Meet(all)).Where(r => !r.Empty))
        {
            var r = next;
            for (int i = 0; i < joined.Count; i++)
            {
                var both = r.Join(joined[i]);
                if ((long)both.Width * both.Height > ((long)r.Width * r.Height + (long)joined[i].Width * joined[i].Height) * 5 / 4) continue;
                r = both;
                joined.RemoveAt(i);
                i = -1;
            }
            joined.Add(r);
        }
        return joined;
    }

    private void PaintTo(IntPtr dc, Px area) => Strips(area, (painter, strip) => painter.Show(dc, strip));

    private void Strips(Px area, Action<Painter, Px> done)
    {
        if (_painter == null || _painter.Width < area.Width) { _painter?.Dispose(); _painter = new Painter(Math.Max(area.Width, ClientSize.Width), StripHeight); }
        for (int top = area.Top; top < area.Bottom; top += StripHeight)
        {
            var strip = area with { Top = top, Bottom = Math.Min(area.Bottom, top + StripHeight) };
            _painter.Begin(strip);
            foreach (var layer in Layers)
            {
                layer.Paint(_painter);
                if (!_focusDrawn.Empty && layer.Contains(_focused)) _painter.Frame(_focusDrawn, default, Button.Colors.Text.Color, new Thickness(1.5), 3);
            }
            done(_painter, strip);
        }
    }

    protected override void OnPaint(Forms.PaintEventArgs e)
    {
        if (!_flushing) { _flushing = true; try { Settle(); } finally { _flushing = false; } }
        var clip = e.ClipRectangle;
        if (clip.Width <= 0 || clip.Height <= 0) return;
        IntPtr dc = e.Graphics.GetHdc();
        try { PaintTo(dc, new(clip.Left, clip.Top, clip.Right, clip.Bottom)); }
        finally { e.Graphics.ReleaseHdc(dc); }
    }

    /// <summary>A picture of the window, or of one element in it. Works without showing the window.</summary>
    public void SavePicture(string file, Element? only)
    {
        _flushing = true;
        Settle();
        Settle();
        Changed();
        var area = only == null ? new Px(0, 0, ClientSize.Width, ClientSize.Height) : Px.Of(only.Bounds);
        int stride = area.Right * 4;
        var pixels = new byte[stride * area.Bottom];
        Strips(area, (painter, strip) => painter.CopyTo(pixels, stride, strip));
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var all = new Gdi.Bitmap(area.Right, area.Bottom, stride, Gdi.Imaging.PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
            using var part = all.Clone(new Gdi.Rectangle(area.Left, area.Top, area.Width, area.Height), Gdi.Imaging.PixelFormat.Format24bppRgb);
            part.Save(file, Gdi.Imaging.ImageFormat.Png);
        }
        finally { pin.Free(); _flushing = false; }
    }

    public event Action? Resized;

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        if (!IsHandleCreated || WindowState == Forms.FormWindowState.Minimized) return;
        Root.Remeasure();
        Resized?.Invoke();
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Px.Scale = DeviceDpi / 96.0;
        Rescaled();
    }

    protected override void OnDpiChanged(Forms.DpiChangedEventArgs e)
    {
        Px.Scale = e.DeviceDpiNew / 96.0;
        foreach (var layer in Layers) layer.Forget();
        Rescaled();
        base.OnDpiChanged(e);
        Invalidate();
    }

    protected virtual void Rescaled() { }

    // The mouse

    private Point? _pointer;
    private Element? _hover;
    private Button? _pressed;
    private (ScrollViewer List, double From)? _bar;

    private Point Units(Gdi.Point p) => new(p.X / Px.Scale, p.Y / Px.Scale);

    private Element? HitTest(Point p) => _popups.Count > 0 ? _popups[^1].Layer.At(p) : Root.At(p);

    private static IEnumerable<Element> Chain(Element? e) { for (; e != null; e = e.Parent) yield return e; }

    private void Hover(Point? p)
    {
        var now = p == null ? null : HitTest(p.Value);
        if (now != _hover)
        {
            var (before, after) = (Chain(_hover).ToList(), Chain(now).ToList());
            _hover = now;
            foreach (var e in before.Except(after)) { if (e is Button b) b.Over = false; if (e is ScrollViewer s && _bar == null) s.ShowBar = false; e.Exit(); }
            foreach (var e in after.Except(before)) { if (e is Button b) b.Over = true; if (e is ScrollViewer s) s.ShowBar = true; e.Enter(); }
            // Only the innermost button lights up.
            var inner = after.OfType<Button>().FirstOrDefault();
            foreach (var b in after.OfType<Button>()) b.Over = b == inner || b.HoverBorder != null;
            HideTip();
            if (after.Any(e => e.ToolTip != null)) _tipDelay.Start();
        }
    }

    protected override void OnMouseMove(Forms.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = Units(e.Location);
        if (_bar is { } bar) { bar.List.DragBar(p.Y - bar.From); _bar = (bar.List, p.Y); return; }
        if (_pointer == p) return;
        _pointer = p;
        Hover(p);
        foreach (var x in Chain(_hover)) x.Move(p);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _pointer = null;
        Hover(null);
    }

    protected override void OnMouseDown(Forms.MouseEventArgs e)
    {
        base.OnMouseDown(e);
        HideTip();
        var p = Units(e.Location);
        _pointer = p;
        if (_popups.Count > 0 && !_popups[^1].Covers(p)) { if (!_popups[^1].Dialog) _popups[^1].Close(); return; }
        Hover(p);
        if (e.Button != Forms.MouseButtons.Left) return;
        if (Chain(_hover).OfType<ScrollViewer>().FirstOrDefault() is { } list && list.OnBar(p)) { _bar = (list, p.Y); return; }
        foreach (var x in Chain(_hover)) x.Press(p);
        var on = Chain(_hover).OfType<Focusable>().FirstOrDefault(f => f.IsEnabled);
        SetFocus(on, FocusState.Pointer);
        _pressed = Chain(_hover).OfType<Button>().FirstOrDefault();
        if (_pressed != null) _pressed.Down = true;
    }

    protected override void OnMouseUp(Forms.MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var p = Units(e.Location);
        if (_bar != null) { _bar = null; Hover(p); return; }
        if (e.Button == Forms.MouseButtons.Right)
        {
            if (_popups.Count == 0) Chain(_hover).FirstOrDefault(x => x.HasMenu)?.AskMenu(p);
            return;
        }
        var pressed = _pressed;
        _pressed = null;
        if (pressed == null) return;
        pressed.Down = false;
        if (Chain(HitTest(p)).OfType<Button>().FirstOrDefault() == pressed) pressed.Push();
    }

    // Scrolling: a short glide, like the rest of Windows

    private readonly Forms.Timer _glide = new() { Interval = 10 };
    private ScrollViewer? _gliding;
    private double _goal;

    protected override void OnMouseWheel(Forms.MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        HideTip();
        var list = Chain(HitTest(Units(e.Location))).OfType<ScrollViewer>().FirstOrDefault(s => s.Longest > 0);
        if (list == null) return;
        int lines = Forms.SystemInformation.MouseWheelScrollLines;
        ScrollBy(list, -e.Delta / 120.0 * (lines < 0 ? list.ViewportHeight * 0.9 : lines * 32));
    }

    private void ScrollBy(ScrollViewer list, double by)
    {
        if (_gliding != list) _goal = list.Offset;
        _gliding = list;
        _goal = Math.Clamp(_goal + by, 0, list.Longest);
        _glide.Start();
        Glide();
    }

    private void Glide()
    {
        if (_gliding is not { } list) { _glide.Stop(); return; }
        double left = Math.Clamp(_goal, 0, list.Longest) - list.Offset;
        list.ScrollTo(Math.Abs(left) < 1.5 ? _goal : list.Offset + left * 0.35);
        if (Math.Abs(left) < 1.5) { _gliding = null; _glide.Stop(); }
    }

    // The keyboard

    private Focusable? _focused;
    private Px _focusDrawn;
    internal Focusable? FocusedElement => _focused;

    private Px? FocusFrame()
    {
        if (_focused is not { FocusState: FocusState.Keyboard, Shown: true } f || f is TextEntry) return null;
        double by = f.FocusReach;
        var r = Px.Of(new Rect(f.Bounds.X - by, f.Bounds.Y - by, f.ActualWidth + 2 * by, f.ActualHeight + 2 * by));
        foreach (var list in Chain(f).OfType<ScrollViewer>()) r = r.Meet(Px.Of(list.Bounds));
        return r;
    }

    public void SetFocus(Focusable? on, FocusState how)
    {
        if (on is not { IsTabStop: true }) on = null;
        var before = _focused;
        _focused = on;
        if (before != on)
        {
            before?.Focused(FocusState.Unfocused);
            if (before is TextEntry) StopTyping();
        }
        if (on == null) { Wake(); return; }
        on.Focused(how);
        if (on is TextEntry entry) StartTyping(entry);
        if (how == FocusState.Keyboard) foreach (var list in Chain(on).OfType<ScrollViewer>()) { UpdateLayout(); if (on.ActualHeight <= list.ViewportHeight) list.BringIntoView(on); }
        SayFocus(on);
        Wake();
    }

    private List<Focusable> TabStops() => (_popups.Count > 0 ? _popups[^1].Layer : Root).All.OfType<Focusable>().Where(f => f.IsTabStop && f.IsEnabled && f.Shown).ToList();

    private void Step(int by)
    {
        var stops = TabStops();
        if (stops.Count == 0) return;
        int at = _focused == null ? -1 : stops.IndexOf(_focused);
        SetFocus(stops[at < 0 ? by > 0 ? 0 : stops.Count - 1 : (at + by + stops.Count) % stops.Count], FocusState.Keyboard);
    }

    /// <summary>A letter or digit typed while no text has the focus.</summary>
    protected virtual void Typed(char c) { }
    /// <summary>Ctrl and a letter.</summary>
    protected virtual bool Shortcut(char c) => false;

    protected override bool ProcessCmdKey(ref Forms.Message m, Forms.Keys keys)
    {
        bool typing = _focused is TextEntry;
        var code = keys & Forms.Keys.KeyCode;
        if ((keys & Forms.Keys.Control) != 0 && (keys & Forms.Keys.Alt) == 0 && code is >= Forms.Keys.A and <= Forms.Keys.Z && _popups.Count == 0 && Shortcut((char)code)) return true;
        if (code == Forms.Keys.Tab && (keys & Forms.Keys.Control) == 0) { Step((keys & Forms.Keys.Shift) != 0 ? -1 : 1); return true; }
        if (code == Forms.Keys.Escape)
        {
            if (_popups.Count > 0) { _popups[^1].Close(); return true; }
            return _focused?.KeyDown?.Invoke(Key.Escape) == true;
        }
        if (typing || (keys & (Forms.Keys.Control | Forms.Keys.Alt)) != 0) return base.ProcessCmdKey(ref m, keys);
        if (code == Forms.Keys.Apps || keys == (Forms.Keys.Shift | Forms.Keys.F10))
        {
            if (_popups.Count == 0) Chain(_focused).FirstOrDefault(x => x.HasMenu)?.AskMenu(null);
            return true;
        }
        if (code is Forms.Keys.Enter or Forms.Keys.Space)
        {
            if (_focused is not Button b) return base.ProcessCmdKey(ref m, keys);
            // Once for each press, not for as long as the key is held.
            if (((long)m.LParam >> 30 & 1) == 0) b.Push();
            return true;
        }
        var key = code switch { Forms.Keys.Left => Key.Left, Forms.Keys.Right => Key.Right, Forms.Keys.Up => Key.Up, Forms.Keys.Down => Key.Down, _ => Key.Other };
        if (key != Key.Other && _focused?.KeyDown?.Invoke(key) == true) return true;
        if (_popups is [.., { Menu: true }] && key is Key.Up or Key.Down) { Step(key == Key.Up ? -1 : 1); return true; }
        var page = _popups.Count > 0 ? _popups[^1].Layer : Root;
        var list = Chain(_focused).OfType<ScrollViewer>().FirstOrDefault(s => s.Longest > 0) ?? page.All.OfType<ScrollViewer>().LastOrDefault(s => s.Shown && s.Longest > 0);
        double by = code switch
        {
            Forms.Keys.Down => 48, Forms.Keys.Up => -48, Forms.Keys.PageDown => (list?.ViewportHeight ?? 0) * 0.9, Forms.Keys.PageUp => (list?.ViewportHeight ?? 0) * -0.9,
            Forms.Keys.Home => -1e6, Forms.Keys.End => 1e6, _ => 0
        };
        if (by != 0 && list != null) { ScrollBy(list, by); return true; }
        return base.ProcessCmdKey(ref m, keys);
    }

    protected override void OnKeyPress(Forms.KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (_popups.Count > 0 || _focused is TextEntry || !char.IsLetterOrDigit(e.KeyChar)) return;
        Typed(e.KeyChar);
        e.Handled = true;
    }

    // Typing: Windows' own text box, there only while it is in use

    private Forms.TextBox? _box;
    private TextEntry? _entry;

    private void StartTyping(TextEntry entry)
    {
        if (_entry == entry) return;
        UpdateLayout();
        _entry = entry;
        _box ??= MakeBox();
        var inside = Px.Of(entry.Inside);
        _box.Font = new Gdi.Font(Gdi.FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI", Px.Of(entry.FontSize), Gdi.GraphicsUnit.Pixel);
        _box.BackColor = Gdi.Color.FromArgb(entry.Background!.Color.R, entry.Background.Color.G, entry.Background.Color.B);
        _box.ForeColor = Gdi.Color.FromArgb(entry.Foreground.Color.R, entry.Foreground.Color.G, entry.Foreground.Color.B);
        _box.PlaceholderText = entry.Placeholder;
        _box.AccessibleName = entry.SpokenName;
        _box.Text = entry.Text;
        _box.SetBounds(inside.Left, inside.Top + (inside.Height - _box.PreferredHeight) / 2, inside.Width, _box.PreferredHeight);
        _box.Visible = true;
        _box.Focus();
        _box.Select(_box.TextLength, 0);
    }

    private Forms.TextBox MakeBox()
    {
        var box = new Forms.TextBox { BorderStyle = Forms.BorderStyle.None, Visible = false, TabStop = false };
        box.TextChanged += (_, _) => _entry?.Change(box.Text);
        Controls.Add(box);
        return box;
    }

    public void SelectTyped() => _box?.SelectAll();

    private void StopTyping()
    {
        if (_entry == null || _box == null) return;
        bool had = _box.Focused;
        _entry = null;
        _box.Visible = false;
        ActiveControl = null;
        if (had) Focus();
    }

    // The text a pointer that rests gets to see

    private readonly Forms.Timer _tipDelay = new() { Interval = 700 };
    private Layer? _tip;
    private Point _tipAt;
    protected Func<string, Element>? MakeTip;

    private void ShowTip()
    {
        if (_pointer is not { } p || Chain(_hover).FirstOrDefault(e => e.ToolTip != null)?.ToolTip is not { } text || MakeTip == null) return;
        _tip = new Layer { Window = this, IsHitTestVisible = false, Child = MakeTip(text) };
        _tipAt = p;
        Wake();
    }

    private void PlaceTip()
    {
        var s = _tip!.Measure(new(Math.Min(360, Room.Width - 16), Room.Height));
        double y = _tipAt.Y + 22 + s.Height > Room.Height ? _tipAt.Y - 8 - s.Height : _tipAt.Y + 22;
        _tip.Arrange(new(Math.Clamp(_tipAt.X, 8, Math.Max(8, Room.Width - s.Width - 8)), Math.Max(0, y), s.Width, s.Height));
    }

    private void HideTip()
    {
        _tipDelay.Stop();
        if (_tip == null) return;
        _tip.Gone(_lost);
        _tip = null;
        Wake();
    }

    // Things that float over the window

    internal void Add(Popup popup) { HideTip(); _popups.Add(popup); popup.Return = _focused; SetFocus(null, FocusState.Unfocused); Wake(); }

    internal void Remove(Popup popup)
    {
        if (!_popups.Contains(popup)) return;
        Lost(popup.Layer);
        _popups.Remove(popup);
        if (popup.Return is { Shown: true } back && back is not TextEntry) SetFocus(back, back.FocusState == FocusState.Unfocused ? popup.Keyboard ? FocusState.Keyboard : FocusState.Pointer : back.FocusState);
        if (_pointer is { } p) Hover(p);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        HideTip();
        if (_popups is [.., { Menu: true } menu]) menu.Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _painter?.Dispose(); _painter = null; _tipDelay.Dispose(); _glide.Dispose(); }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}

/// <summary>A place to type. It shows its text itself, and lends its place to a text box while it has the focus.</summary>
internal sealed class TextEntry : Focusable
{
    private readonly TextBlock _words = new() { VerticalAlignment = VerticalAlignment.Center };
    private string _text = "";
    public required string Placeholder;
    public required Brush Foreground, Quiet;
    public event Action? TextChanged;
    public double FontSize { get => _words.FontSize; set => _words.FontSize = value; }
    internal Rect Inside => Bounds.Less(Inset);

    public TextEntry() => Child = _words;

    public string Text { get => _text; set { if (_text == value) return; _text = value; Show(); TextChanged?.Invoke(); } }
    internal void Change(string text) => Text = text;

    public void Show()
    {
        _words.Text = _text == "" ? Placeholder : _text;
        _words.Foreground = _text == "" ? Quiet : Foreground;
    }
}
