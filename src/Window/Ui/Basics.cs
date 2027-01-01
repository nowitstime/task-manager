namespace TaskManager.Window.Ui;

// A small drawing kit with just what this window needs. It works like the big ones: a tree of elements that
// measure and arrange themselves, in units of 1/96 inch. Drawing happens on the CPU and only where something changed.
// That keeps the whole window near 20 MB, where an empty one of Microsoft's own framework takes 40.

internal enum HorizontalAlignment { Stretch, Left, Center, Right }
internal enum VerticalAlignment { Stretch, Top, Center, Bottom }
internal enum Visibility { Visible, Collapsed }
internal enum Orientation { Vertical, Horizontal }
internal enum TextWrapping { NoWrap, Wrap, WrapWholeWords }
internal enum TextAlignment { Left, Right }
internal enum GridUnitType { Auto, Pixel, Star }
internal enum FocusState { Unfocused, Pointer, Keyboard }

internal readonly record struct Color(byte A, byte R, byte G, byte B)
{
    public static readonly Color Transparent = default;
    public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    public Color Fade(double opacity) => this with { A = (byte)Math.Round(A * Math.Clamp(opacity, 0, 1)) };
}

/// <summary>Two brushes of the same color are equal, so that setting one again draws nothing.</summary>
internal sealed record Brush(Color Color);

internal readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
{
    public Thickness(double all) : this(all, all, all, all) { }
    public double Wide => Left + Right;
    public double High => Top + Bottom;
}

internal readonly record struct Size(double Width, double Height);
internal readonly record struct Point(double X, double Y);

internal readonly record struct Rect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Contains(Point p) => p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;
    public Rect Less(Thickness t) => new(X + t.Left, Y + t.Top, Math.Max(0, Width - t.Wide), Math.Max(0, Height - t.High));
}

/// <summary>A rectangle in whole pixels.</summary>
internal readonly record struct Px(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool Empty => Right <= Left || Bottom <= Top;
    public Px Meet(Px o) => new(Math.Max(Left, o.Left), Math.Max(Top, o.Top), Math.Min(Right, o.Right), Math.Min(Bottom, o.Bottom));
    public Px Join(Px o) => Empty ? o : o.Empty ? this : new(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));
    public bool Touches(Px o) => !Meet(o).Empty;
    public Px Grow(int by) => new(Left - by, Top - by, Right + by, Bottom + by);

    public static double Scale = 1;
    public static int Of(double units) => (int)Math.Round(units * Scale, MidpointRounding.AwayFromZero);
    /// <summary>A line's thickness: never less than one pixel.</summary>
    public static int Line(double units) => units <= 0 ? 0 : Math.Max(1, (int)Math.Floor(units * Scale));
    public static Px Of(Rect r) => new(Of(r.X), Of(r.Y), Of(r.Right), Of(r.Bottom));
}

internal readonly record struct GridLength(double Value, GridUnitType Unit = GridUnitType.Pixel)
{
    public static readonly GridLength Auto = new(0, GridUnitType.Auto);
}

/// <summary>One column or row of a grid.</summary>
internal sealed class Division
{
    internal Element? Owner;
    public GridLength Width { get => _length; set { if (_length == value) return; _length = value; Owner?.Remeasure(); } }
    public GridLength Height { get => Width; set => Width = value; }
    private GridLength _length = new(1, GridUnitType.Star);
    public double MinWidth { get => _least; set { if (_least == value) return; _least = value; Owner?.Remeasure(); } }
    private double _least;
}
