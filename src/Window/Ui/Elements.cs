using System.Collections.ObjectModel;

namespace TaskManager.Window.Ui;

/// <summary>Anything that takes up room in the window.</summary>
internal abstract class Element
{
    public Element? Parent { get; internal set; }

    private Thickness _margin;
    private double _width = double.NaN, _height = double.NaN, _minWidth, _minHeight, _maxWidth = double.PositiveInfinity, _maxHeight = double.PositiveInfinity, _opacity = 1;
    private HorizontalAlignment _across;
    private VerticalAlignment _down;
    private Visibility _visibility;

    protected void Set<T>(ref T field, T value, bool layout)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        if (layout) Remeasure(); else Redraw();
    }

    public Thickness Margin { get => _margin; set => Set(ref _margin, value, true); }
    public double Width { get => _width; set => Set(ref _width, value, true); }
    public double Height { get => _height; set => Set(ref _height, value, true); }
    public double MinWidth { get => _minWidth; set => Set(ref _minWidth, value, true); }
    public double MinHeight { get => _minHeight; set => Set(ref _minHeight, value, true); }
    public double MaxWidth { get => _maxWidth; set => Set(ref _maxWidth, value, true); }
    public double MaxHeight { get => _maxHeight; set => Set(ref _maxHeight, value, true); }
    public HorizontalAlignment HorizontalAlignment { get => _across; set => Set(ref _across, value, true); }
    public VerticalAlignment VerticalAlignment { get => _down; set => Set(ref _down, value, true); }
    public Visibility Visibility { get => _visibility; set => Set(ref _visibility, value, true); }
    /// <summary>Only whole branches are hidden with 0. In between it only counts for shapes.</summary>
    public double Opacity { get => _opacity; set { if (_opacity == value) return; _opacity = value; RedrawAll(); } }
    public bool IsHitTestVisible = true;
    /// <summary>The empty part of the title bar, which moves the window.</summary>
    public bool MovesWindow;

    // Where it goes in a grid or a canvas
    internal int Column, Row, ColumnSpan = 1;
    internal double Left, Top;

    /// <summary>Shown after the pointer has rested on it for a moment.</summary>
    public string? ToolTip;
    /// <summary>What a screen reader says.</summary>
    public string? SpokenName;

    public event Action? PointerEntered, PointerExited;
    public event Action<Point>? PointerMoved, PointerPressed;
    /// <summary>Right-click, or the Menu key. The point is null for the key.</summary>
    public event Action<Point?>? ContextRequested;
    internal void Enter() => PointerEntered?.Invoke();
    internal void Exit() => PointerExited?.Invoke();
    internal void Move(Point p) => PointerMoved?.Invoke(new(p.X - Bounds.X, p.Y - Bounds.Y));
    internal void Press(Point p) => PointerPressed?.Invoke(new(p.X - Bounds.X, p.Y - Bounds.Y));
    internal bool HasMenu => ContextRequested != null;
    internal void AskMenu(Point? p) => ContextRequested?.Invoke(p);

    // Layout

    /// <summary>In the window, not in the parent.</summary>
    public Rect Bounds { get; private set; }
    public Size DesiredSize { get; private set; }
    public double ActualWidth => Bounds.Width;
    public double ActualHeight => Bounds.Height;
    public event Action? SizeChanged;

    internal bool Unmeasured = true, Unarranged = true, Undrawn = true;
    private Size _offered;
    private Rect _slot;

    public virtual IEnumerable<Element> Below => [];
    public Host? Host => this is Layer { Window: { } h } ? h : Parent?.Host;
    public bool Shown => Visibility == Visibility.Visible && Opacity > 0 && (this is Layer { Window: not null } || Parent?.Shown == true);

    internal void Remeasure()
    {
        Undrawn = true;
        for (var e = this; e != null && !(e.Unmeasured && e.Unarranged && e != this); e = e.Parent)
        {
            (e.Unmeasured, e.Unarranged) = (true, true);
            if (e is Layer { Window: { } host }) host.Wake();
        }
    }

    internal void Redraw() { Undrawn = true; Host?.Wake(); }
    internal void RedrawAll() { MarkUndrawn(); Host?.Wake(); }
    private void MarkUndrawn() { Undrawn = true; foreach (var e in Below) e.MarkUndrawn(); }
    /// <summary>For when the scale changes: everything has to be measured again.</summary>
    internal void Forget() { (Unmeasured, Unarranged, Undrawn) = (true, true, true); foreach (var e in Below) e.Forget(); }

    public Size Measure(Size room)
    {
        if (!Unmeasured && room == _offered) return DesiredSize;
        (_offered, Unmeasured, Unarranged) = (room, false, true);
        if (_visibility == Visibility.Collapsed) return DesiredSize = default;
        double wide = double.IsNaN(_width) ? Math.Max(0, Math.Min(_maxWidth, room.Width - _margin.Wide)) : _width;
        double high = double.IsNaN(_height) ? Math.Max(0, Math.Min(_maxHeight, room.Height - _margin.High)) : _height;
        var own = MeasureOwn(new(wide, high));
        double w = double.IsNaN(_width) ? Math.Clamp(own.Width, _minWidth, Math.Max(_minWidth, _maxWidth)) : _width;
        double h = double.IsNaN(_height) ? Math.Clamp(own.Height, _minHeight, Math.Max(_minHeight, _maxHeight)) : _height;
        return DesiredSize = new(Math.Max(0, w + _margin.Wide), Math.Max(0, h + _margin.High));
    }

    public void Arrange(Rect slot)
    {
        if (!Unarranged && slot == _slot) return;
        (_slot, Unarranged) = (slot, false);
        if (_visibility == Visibility.Collapsed) return;
        var room = new Rect(slot.X + _margin.Left, slot.Y + _margin.Top, Math.Max(0, slot.Width - _margin.Wide), Math.Max(0, slot.Height - _margin.High));
        double w = !double.IsNaN(_width) ? _width : _across == HorizontalAlignment.Stretch ? Math.Clamp(room.Width, _minWidth, Math.Max(_minWidth, _maxWidth)) : Math.Min(room.Width, DesiredSize.Width - _margin.Wide);
        double h = !double.IsNaN(_height) ? _height : _down == VerticalAlignment.Stretch ? Math.Clamp(room.Height, _minHeight, Math.Max(_minHeight, _maxHeight)) : Math.Min(room.Height, DesiredSize.Height - _margin.High);
        double x = room.X + _across switch { HorizontalAlignment.Right => room.Width - w, HorizontalAlignment.Center => (room.Width - w) / 2, HorizontalAlignment.Stretch when w < room.Width => (room.Width - w) / 2, _ => 0 };
        double y = room.Y + _down switch { VerticalAlignment.Bottom => room.Height - h, VerticalAlignment.Center => (room.Height - h) / 2, VerticalAlignment.Stretch when h < room.Height => (room.Height - h) / 2, _ => 0 };
        var before = Bounds;
        Bounds = new(x, y, w, h);
        ArrangeOwn(Bounds);
        if (Math.Abs(before.Width - w) > 0.01 || Math.Abs(before.Height - h) > 0.01) SizeChanged?.Invoke();
    }

    protected virtual Size MeasureOwn(Size room) => default;
    protected virtual void ArrangeOwn(Rect r) { }

    // Drawing

    /// <summary>Whether it draws anything itself, apart from what is in it.</summary>
    protected virtual bool Draws => false;
    protected virtual Px DrawnArea => Px.Of(Bounds);
    protected virtual void Draw(Painter p) { }
    protected virtual void DrawAfter(Painter p) { }
    private Px _drawn;

    /// <summary>Collects what has changed since it was last on screen.</summary>
    internal virtual void Changes(bool shown, Px clip, List<Px> into)
    {
        shown = shown && _visibility == Visibility.Visible && _opacity > 0;
        var area = shown && Draws ? DrawnArea.Meet(clip) : default;
        if (area.Empty) area = default;
        if (area != _drawn || Undrawn && !area.Empty) { Add(into, _drawn); Add(into, area); }
        (_drawn, Undrawn) = (area, false);
        foreach (var e in Below) e.Changes(shown, clip, into);
    }

    /// <summary>What it and everything in it covers on screen now, for when it goes away.</summary>
    internal void Gone(List<Px> into)
    {
        Add(into, _drawn);
        _drawn = default;
        foreach (var e in Below) e.Gone(into);
    }

    protected static void Add(List<Px> list, Px area) { if (!area.Empty) list.Add(area); }

    internal virtual void Paint(Painter p)
    {
        if (_visibility == Visibility.Collapsed || _opacity <= 0) return;
        bool draw = Draws && DrawnArea.Touches(p.Clip);
        if (draw) Draw(p);
        foreach (var e in Below) e.Paint(p);
        if (draw) DrawAfter(p);
    }

    // The pointer

    protected virtual bool Solid => PointerEntered != null || PointerMoved != null || ToolTip != null || HasMenu || MovesWindow;

    /// <summary>The topmost element at a point.</summary>
    internal virtual Element? At(Point p)
    {
        if (_visibility == Visibility.Collapsed || !IsHitTestVisible) return null;
        foreach (var e in Below.Reverse()) if (e.At(p) is { } hit) return hit;
        return Solid && Bounds.Contains(p) ? this : null;
    }

    public bool Contains(Element? e) { for (; e != null; e = e.Parent) if (e == this) return true; return false; }
    public IEnumerable<Element> All => Below.SelectMany(e => e.All).Prepend(this);
}

/// <summary>What is in a panel. Adding an element takes it away from where it was.</summary>
internal sealed class Children(Element owner) : Collection<Element>
{
    protected override void InsertItem(int index, Element item)
    {
        if (item.Parent is Panel old) old.Children.Remove(item);
        item.Parent = owner;
        base.InsertItem(Math.Min(index, Count), item);
        item.RedrawAll();
        owner.Remeasure();
    }

    protected override void RemoveItem(int index)
    {
        var item = this[index];
        base.RemoveItem(index);
        Drop(item);
        owner.Remeasure();
    }

    protected override void ClearItems()
    {
        var all = this.ToList();
        base.ClearItems();
        foreach (var e in all) Drop(e);
        owner.Remeasure();
    }

    private void Drop(Element e) { owner.Host?.Lost(e); e.Parent = null; }
}

/// <summary>A background with an outline, around whatever a kind of element puts in it.</summary>
internal abstract class Framed : Element
{
    private Brush? _background, _borderBrush;
    private Thickness _borderThickness, _padding;
    private double _corner;
    public Brush? Background { get => _background; set => Set(ref _background, value, false); }
    public Brush? BorderBrush { get => _borderBrush; set => Set(ref _borderBrush, value, false); }
    public Thickness BorderThickness { get => _borderThickness; set => Set(ref _borderThickness, value, true); }
    public Thickness Padding { get => _padding; set => Set(ref _padding, value, true); }
    public double CornerRadius { get => _corner; set => Set(ref _corner, value, false); }

    protected Thickness Inset => new(_padding.Left + _borderThickness.Left, _padding.Top + _borderThickness.Top, _padding.Right + _borderThickness.Right, _padding.Bottom + _borderThickness.Bottom);
    protected virtual Brush? Back => _background;
    protected virtual Brush? Edge => _borderBrush;
    protected override bool Draws => Back is { Color.A: > 0 } || Edge is { Color.A: > 0 } && _borderThickness != default;
    protected override bool Solid => _background != null || base.Solid;

    protected override void Draw(Painter p) => p.Frame(Px.Of(Bounds), Back?.Color ?? default, Edge?.Color ?? default, _borderThickness, _corner);

    protected override Size MeasureOwn(Size room)
    {
        var inside = MeasureInside(new(Math.Max(0, room.Width - Inset.Wide), Math.Max(0, room.Height - Inset.High)));
        return new(inside.Width + Inset.Wide, inside.Height + Inset.High);
    }
    protected override void ArrangeOwn(Rect r) => ArrangeInside(r.Less(Inset));
    protected abstract Size MeasureInside(Size room);
    protected abstract void ArrangeInside(Rect r);
}

internal abstract class Panel : Framed
{
    public readonly Children Children;
    protected Panel() => Children = new(this);
    public override IEnumerable<Element> Below => Children;
}

internal sealed class StackPanel : Panel
{
    private Orientation _orientation;
    private double _spacing;
    public Orientation Orientation { get => _orientation; set => Set(ref _orientation, value, true); }
    public double Spacing { get => _spacing; set => Set(ref _spacing, value, true); }

    protected override Size MeasureInside(Size room)
    {
        bool down = _orientation == Orientation.Vertical;
        double along = 0, across = 0;
        int shown = 0;
        foreach (var e in Children)
        {
            var s = e.Measure(down ? new(room.Width, double.PositiveInfinity) : new(double.PositiveInfinity, room.Height));
            if (e.Visibility == Visibility.Collapsed) continue;
            shown++;
            along += down ? s.Height : s.Width;
            across = Math.Max(across, down ? s.Width : s.Height);
        }
        along += Math.Max(0, shown - 1) * _spacing;
        return down ? new(across, along) : new(along, across);
    }

    protected override void ArrangeInside(Rect r)
    {
        double at = _orientation == Orientation.Vertical ? r.Y : r.X;
        foreach (var e in Children)
        {
            if (e.Visibility == Visibility.Collapsed) continue;
            if (_orientation == Orientation.Vertical) { e.Arrange(new(r.X, at, r.Width, e.DesiredSize.Height)); at += e.DesiredSize.Height + _spacing; }
            else { e.Arrange(new(at, r.Y, e.DesiredSize.Width, r.Height)); at += e.DesiredSize.Width + _spacing; }
        }
    }
}

/// <summary>Columns and rows. Only columns can be spanned.</summary>
internal sealed class Grid : Panel
{
    public readonly Tracks ColumnDefinitions, RowDefinitions;
    private double _spacing;
    public double ColumnSpacing { get => _spacing; set => Set(ref _spacing, value, true); }
    public Grid() => (ColumnDefinitions, RowDefinitions) = (new(this), new(this));

    internal sealed class Tracks(Grid owner) : Collection<Division>
    {
        protected override void InsertItem(int index, Division item) { item.Owner = owner; base.InsertItem(index, item); owner.Remeasure(); }
        protected override void ClearItems() { base.ClearItems(); owner.Remeasure(); }
    }

    public static void SetColumn(Element e, int column) { e.Column = column; e.Remeasure(); }
    public static void SetRow(Element e, int row) { e.Row = row; e.Remeasure(); }
    public static void SetColumnSpan(Element e, int span) { if (e.ColumnSpan == span) return; e.ColumnSpan = span; e.Remeasure(); }

    private static readonly Division[] One = [new()];
    private double[] _columns = [], _rows = [];

    private static double[] Share(IReadOnlyList<Division> tracks, double[] auto, double room, double spacing)
    {
        room -= spacing * (tracks.Count - 1);
        var sizes = new double[tracks.Count];
        double stars = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            if (tracks[i].Width.Unit == GridUnitType.Star) { stars += tracks[i].Width.Value; continue; }
            sizes[i] = Math.Max(tracks[i].MinWidth, tracks[i].Width.Unit == GridUnitType.Pixel ? tracks[i].Width.Value : auto[i]);
            room -= sizes[i];
        }
        // A share smaller than its least size gets that, and the others divide the rest.
        var open = Enumerable.Range(0, sizes.Length).Where(i => tracks[i].Width.Unit == GridUnitType.Star).ToList();
        if (double.IsInfinity(room)) { foreach (int i in open) sizes[i] = Math.Max(auto[i], tracks[i].MinWidth); return sizes; }
        for (bool again = true; again;)
        {
            again = false;
            foreach (int i in open)
            {
                sizes[i] = stars > 0 ? Math.Max(0, room) * tracks[i].Width.Value / stars : 0;
                if (sizes[i] >= tracks[i].MinWidth) continue;
                sizes[i] = tracks[i].MinWidth;
                room -= sizes[i];
                stars -= tracks[i].Width.Value;
                open.Remove(i);
                again = true;
                break;
            }
        }
        return sizes;
    }

    private static double Span(double[] sizes, int from, int count, double spacing)
    {
        double sum = 0;
        for (int i = from; i < Math.Min(from + count, sizes.Length); i++) sum += sizes[i] + (i > from ? spacing : 0);
        return sum;
    }

    protected override Size MeasureInside(Size room)
    {
        IReadOnlyList<Division> columns = ColumnDefinitions.Count > 0 ? ColumnDefinitions : One, rows = RowDefinitions.Count > 0 ? RowDefinitions : One;
        var auto = new double[columns.Count];
        bool endless = double.IsInfinity(room.Width);
        foreach (var e in Children)
        {
            int c = Math.Min(e.Column, columns.Count - 1);
            if (e.ColumnSpan > 1 || columns[c].Width.Unit == GridUnitType.Pixel || columns[c].Width.Unit == GridUnitType.Star && !endless) continue;
            auto[c] = Math.Max(auto[c], e.Measure(new(room.Width, room.Height)).Width);
        }
        _columns = Share(columns, auto, room.Width, _spacing);

        var high = new double[rows.Count];
        void Fit(Element e, double most)
        {
            int c = Math.Min(e.Column, columns.Count - 1), r = Math.Min(e.Row, rows.Count - 1);
            high[r] = Math.Max(high[r], e.Measure(new(Span(_columns, c, e.ColumnSpan, _spacing), most)).Height);
        }
        foreach (var e in Children) if (rows[Math.Min(e.Row, rows.Count - 1)].Height.Unit != GridUnitType.Star) Fit(e, double.PositiveInfinity);
        var first = Share(rows, high, room.Height, 0);
        foreach (var e in Children) if (rows[Math.Min(e.Row, rows.Count - 1)] is { Height.Unit: GridUnitType.Star }) Fit(e, double.IsInfinity(room.Height) ? room.Height : first[Math.Min(e.Row, rows.Count - 1)]);
        for (int i = 0; i < high.Length; i++) if (rows[i].Height.Unit == GridUnitType.Pixel) high[i] = rows[i].Height.Value;
        _rows = high;

        // As wide as what is in it, not as the shares, so that it can be centered or put to the right.
        double wide = 0;
        if (endless) wide = _columns.Sum() + _spacing * (columns.Count - 1);
        else
        {
            var needs = (double[])auto.Clone();
            for (int i = 0; i < needs.Length; i++) if (columns[i].Width.Unit == GridUnitType.Pixel) needs[i] = columns[i].Width.Value;
            foreach (var e in Children) if (e.ColumnSpan == 1) { int c = Math.Min(e.Column, columns.Count - 1); if (columns[c].Width.Unit == GridUnitType.Star) needs[c] = Math.Max(needs[c], e.DesiredSize.Width); }
            wide = Math.Min(room.Width, needs.Sum() + _spacing * (columns.Count - 1));
        }
        return new(wide, high.Sum());
    }

    protected override void ArrangeInside(Rect r)
    {
        IReadOnlyList<Division> columns = ColumnDefinitions.Count > 0 ? ColumnDefinitions : One, rows = RowDefinitions.Count > 0 ? RowDefinitions : One;
        var auto = new double[columns.Count];
        for (int i = 0; i < auto.Length; i++) auto[i] = _columns[i];
        var wide = Share(columns, auto, r.Width, _spacing);
        var high = Share(rows, _rows, r.Height, 0);
        foreach (var e in Children)
        {
            int c = Math.Min(e.Column, columns.Count - 1), row = Math.Min(e.Row, rows.Count - 1);
            double x = r.X + Span(wide, 0, c, _spacing) + (c > 0 ? _spacing : 0), w = Span(wide, c, e.ColumnSpan, _spacing);
            // Text was measured for the room it was offered. With another width its lines may break elsewhere.
            if (Math.Abs(w - Span(_columns, c, e.ColumnSpan, _spacing)) > 0.01) e.Measure(new(w, double.PositiveInfinity));
            e.Arrange(new(x, r.Y + high.Take(row).Sum(), w, high[row]));
        }
    }
}

/// <summary>Puts things at exact places.</summary>
internal sealed class Canvas : Panel
{
    public static void SetLeft(Element e, double left) { if (e.Left != left) { e.Left = left; e.Remeasure(); } }
    public static void SetTop(Element e, double top) { if (e.Top != top) { e.Top = top; e.Remeasure(); } }

    protected override Size MeasureInside(Size room)
    {
        foreach (var e in Children) e.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return default;
    }
    protected override void ArrangeInside(Rect r)
    {
        foreach (var e in Children) e.Arrange(new(r.X + e.Left, r.Y + e.Top, e.DesiredSize.Width, e.DesiredSize.Height));
    }
}

/// <summary>A frame around one element.</summary>
internal class Border : Framed
{
    private Element? _child;
    public Element? Child
    {
        get => _child;
        set
        {
            if (_child == value) return;
            if (_child != null) { Host?.Lost(_child); _child.Parent = null; }
            _child = value;
            if (value != null) { (value.Parent as Panel)?.Children.Remove(value); value.Parent = this; value.RedrawAll(); }
            Remeasure();
        }
    }
    public override IEnumerable<Element> Below => _child == null ? [] : [_child];
    protected override Size MeasureInside(Size room) => _child?.Measure(room) ?? default;
    protected override void ArrangeInside(Rect r) => _child?.Arrange(r);
}

/// <summary>Something the keyboard can reach.</summary>
internal class Focusable : Border
{
    public bool IsTabStop = true;
    private bool _enabled = true;
    public bool IsEnabled { get => _enabled; set { if (_enabled == value) return; _enabled = value; Enabled(); RedrawAll(); } }
    protected virtual void Enabled() { }
    /// <summary>How far outside the element the focus outline goes. Negative is inside.</summary>
    public double FocusReach = -1;
    public FocusState FocusState { get; private set; }
    public event Action? GotFocus, LostFocus;
    /// <summary>Return true when the key has been used.</summary>
    public Func<Key, bool>? KeyDown;
    protected override bool Solid => true;

    internal void Focused(FocusState state)
    {
        if (FocusState == state) return;
        FocusState = state;
        if (state == FocusState.Unfocused) LostFocus?.Invoke(); else GotFocus?.Invoke();
    }
}

internal enum Key { Other, Left, Right, Up, Down, Escape }

/// <summary>A button. With words in it, it looks like one. Otherwise it looks like what is in it.</summary>
internal sealed class Button : Focusable
{
    public event Action? Click;
    internal void Push() { if (IsEnabled) Click?.Invoke(); }

    /// <summary>The colors of buttons with words, for the theme in use.</summary>
    public static (Brush Text, Brush Off, Brush Back, Brush Over, Brush Down, Brush Edge) Colors = (null!, null!, null!, null!, null!, null!);

    private readonly TextBlock? _words;
    public Brush? HoverBorder;
    private bool _over, _down;
    internal bool Over { get => _over; set => Set(ref _over, value, false); }
    internal bool Down { get => _down; set => Set(ref _down, value, false); }

    public Button(Element content) => Child = content;

    public Button(string text)
    {
        Child = _words = new TextBlock { Text = text, Foreground = Colors.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        (Padding, BorderThickness, CornerRadius, BorderBrush, FocusReach) = (new(11, 5, 11, 6), new(1), 4, Colors.Edge, 2);
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Center);
    }

    public string? Text
    {
        get => _words?.Text;
        set { if (_words != null) _words.Text = value ?? ""; }
    }
    public double FontSize { set { if (_words != null) _words.FontSize = value; } }

    protected override Brush? Back => _words == null || !IsEnabled ? Background : _down && _over ? Colors.Down : _over ? Colors.Over : Colors.Back;
    protected override Brush? Edge => _words == null && _over && HoverBorder != null ? HoverBorder : BorderBrush;
    protected override bool Draws => base.Draws || _words != null || HoverBorder != null;
    protected override void Enabled() { if (_words != null) _words.Foreground = IsEnabled ? Colors.Text : Colors.Off; }
}

/// <summary>A list that can be taller than its place.</summary>
internal sealed class ScrollViewer : Border
{
    private double _offset;
    public double Offset => _offset;
    public double ViewportHeight => ActualHeight;
    public double Longest => Math.Max(0, (Child?.DesiredSize.Height ?? 0) - ActualHeight);
    protected override bool Solid => true;
    protected override bool Draws => true;
    protected override void Draw(Painter p) { }
    public required Brush Thumb;

    protected override Size MeasureInside(Size room)
    {
        var s = Child?.Measure(new(room.Width, double.PositiveInfinity)) ?? default;
        return new(s.Width, Math.Min(s.Height, room.Height));
    }
    protected override void ArrangeInside(Rect r)
    {
        if (Child == null) return;
        _offset = Math.Clamp(_offset, 0, Math.Max(0, Child.DesiredSize.Height - r.Height));
        // To whole pixels, so that text stays sharp while scrolling.
        double at = Math.Round(_offset * Px.Scale) / Px.Scale;
        Child.Arrange(new(r.X, r.Y - at, r.Width, Child.DesiredSize.Height));
    }

    public bool ScrollTo(double offset)
    {
        offset = Math.Clamp(offset, 0, Longest);
        if (Math.Abs(offset - _offset) < 0.01) return false;
        _offset = offset;
        Remeasure();
        return true;
    }

    /// <summary>Scrolls only as far as needed. Something taller than the list starts at its top.</summary>
    public void BringIntoView(Element e)
    {
        double top = e.Bounds.Y - Bounds.Y, bottom = e.Bounds.Bottom - Bounds.Bottom;
        if (e.ActualHeight > ActualHeight || top < 0) ScrollTo(_offset + top);
        else if (bottom > 0) ScrollTo(_offset + bottom);
    }

    // The scroll bar: a thin line on the right that shows while the pointer is on the list.
    private bool _showBar;
    internal bool ShowBar { get => _showBar; set => Set(ref _showBar, value, false); }
    internal Rect? BarAt()
    {
        if (Longest < 0.5) return null;
        double high = Math.Max(28, ActualHeight * ActualHeight / Child!.DesiredSize.Height);
        return new(Bounds.Right - 5, Bounds.Y + (ActualHeight - high) * _offset / Longest, 3, high);
    }
    internal bool OnBar(Point p) => BarAt() != null && Bounds.Contains(p) && p.X >= Bounds.Right - 10;
    internal void DragBar(double by) { if (BarAt() is { } bar && ActualHeight > bar.Height) ScrollTo(_offset + by * Longest / (ActualHeight - bar.Height)); }

    private double _drawnOffset;
    internal override void Changes(bool shown, Px clip, List<Px> into)
    {
        // After scrolling, everything in view is new.
        if (_drawnOffset != _offset) (_drawnOffset, Undrawn) = (_offset, true);
        var own = new List<Px>();
        bool wasUndrawn = Undrawn;
        base.Changes(shown, clip.Meet(Px.Of(Bounds)), own);
        if (wasUndrawn && shown && Visibility == Visibility.Visible) Add(into, Px.Of(Bounds).Meet(clip));
        into.AddRange(own);
    }

    internal override void Paint(Painter p)
    {
        if (Visibility == Visibility.Collapsed || Opacity <= 0) return;
        var before = p.Clip;
        p.Clip = before.Meet(Px.Of(Bounds));
        if (!p.Clip.Empty)
        {
            base.Paint(p);
            if (_showBar && BarAt() is { } bar) p.Frame(Px.Of(bar), Thumb.Color, default, default, 1.5);
        }
        p.Clip = before;
    }

    internal override Element? At(Point p) => Bounds.Contains(p) ? base.At(p) : null;
}

/// <summary>The top of a tree: the window's contents, or something that floats over them.</summary>
internal sealed class Layer : Border
{
    internal Host? Window;
    protected override bool Solid => false;
}
