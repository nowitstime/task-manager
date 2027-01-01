namespace TaskManager.Window.Ui;

internal abstract class Shape : Element
{
    private Brush? _fill, _stroke;
    private double _thick = 1;
    public Brush? Fill { get => _fill; set => Set(ref _fill, value, false); }
    public Brush? Stroke { get => _stroke; set => Set(ref _stroke, value, false); }
    public double StrokeThickness { get => _thick; set => Set(ref _thick, value, false); }
    protected override bool Draws => true;
    protected override bool Solid => false;
    protected Color Of(Brush? b) => (b?.Color ?? default).Fade(Opacity);
}

internal sealed class Rectangle : Shape
{
    public double Radius;
    protected override void Draw(Painter p) => p.Frame(Px.Of(Bounds), Of(Fill), default, default, Radius);
}

internal sealed class Ellipse : Shape
{
    protected override void Draw(Painter p) => p.Frame(Px.Of(Bounds), Of(Fill), default, default, Math.Min(Bounds.Width, Bounds.Height) / 2);
}

/// <summary>An upright line of one pixel or more.</summary>
internal sealed class Tick : Shape
{
    protected override void Draw(Painter p) { var r = Px.Of(Bounds); p.Fill(r with { Right = r.Left + Px.Line(StrokeThickness) }, Of(Stroke)); }
    protected override Px DrawnArea => Px.Of(Bounds) is var r ? r with { Right = r.Left + Px.Line(StrokeThickness) } : default;
}

/// <summary>A line through points, or the area they enclose.</summary>
internal sealed class Polyline : Shape
{
    private List<Point> _points = [];
    public bool Dashed, Closed;
    public List<Point> Points { get => _points; set { if (_points.SequenceEqual(value)) return; _points = value; Redraw(); } }
    protected override bool Draws => _points.Count > 1;
    protected override Px DrawnArea => _points.Count == 0 ? default : Px.Of(new Rect(Bounds.X + _points.Min(p => p.X), Bounds.Y + _points.Min(p => p.Y),
        _points.Max(p => p.X) - _points.Min(p => p.X), _points.Max(p => p.Y) - _points.Min(p => p.Y))).Grow(Px.Line(StrokeThickness) + 1);
    protected override void Draw(Painter p)
    {
        if (Closed) p.Area(_points, Bounds, Of(Fill));
        else p.Line(_points, Bounds, Of(Stroke), StrokeThickness, Dashed);
    }
}

/// <summary>A picture of 32-bit pixels, blue first, already multiplied by their alpha.</summary>
internal sealed class Picture32(int width, int height, byte[] pixels)
{
    public readonly int Width = width, Height = height;
    public readonly byte[] Pixels = pixels;
}

internal sealed class Image : Element
{
    private Picture32? _source;
    public Picture32? Source { get => _source; set => Set(ref _source, value, false); }
    protected override bool Draws => _source != null;
    protected override bool Solid => false;
    protected override void Draw(Painter p) => p.Picture(_source!, Px.Of(Bounds));
}
