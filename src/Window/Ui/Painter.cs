using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Gdi = System.Drawing;

namespace TaskManager.Window.Ui;

/// <summary>Draws a strip of the window at a time into a small buffer, so that no picture of the whole window is kept.</summary>
internal sealed unsafe class Painter : IDisposable
{
    private readonly IntPtr _dc, _bitmap, _before;
    private readonly uint* _bits;
    private readonly Gdi.Bitmap _image;
    private readonly Gdi.Graphics _shapes;
    public readonly int Width, Height;
    private int _left, _top;
    private bool _textPending;

    /// <summary>What may be drawn on, in the window's pixels.</summary>
    public Px Clip;

    public Painter(int width, int height)
    {
        (Width, Height) = (width, height);
        var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        _dc = CreateCompatibleDC(IntPtr.Zero);
        _bitmap = CreateDIBSection(_dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero) throw new OutOfMemoryException("No memory to draw the window.");
        _before = SelectObject(_dc, _bitmap);
        _bits = (uint*)bits;
        SetBkMode(_dc, 1);
        _image = new Gdi.Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, bits);
        _shapes = Gdi.Graphics.FromImage(_image);
        _shapes.SmoothingMode = SmoothingMode.AntiAlias;
        _shapes.PixelOffsetMode = PixelOffsetMode.Half; // whole numbers are the edges of pixels
    }

    public void Dispose()
    {
        _shapes.Dispose();
        _image.Dispose();
        SelectObject(_dc, _before);
        DeleteObject(_bitmap);
        DeleteDC(_dc);
    }

    public void Begin(Px strip) => (_left, _top, Clip) = (strip.Left, strip.Top, strip);
    public void Show(IntPtr target, Px strip) => BitBlt(target, strip.Left, strip.Top, strip.Width, strip.Height, _dc, 0, 0, 0xCC0020);

    /// <summary>Copies the strip into a picture of the whole window.</summary>
    public void CopyTo(byte[] picture, int stride, Px strip)
    {
        GdiFlush();
        for (int y = 0; y < strip.Height; y++) Marshal.Copy((IntPtr)(_bits + y * Width), picture, (strip.Top + y) * stride + strip.Left * 4, strip.Width * 4);
    }

    public void Fill(Px area, Color c)
    {
        area = area.Meet(Clip);
        if (area.Empty || c.A == 0) return;
        Settle();
        uint solid = 0xFF000000u | (uint)(c.R << 16 | c.G << 8 | c.B);
        for (int y = area.Top; y < area.Bottom; y++)
        {
            var line = new Span<uint>(_bits + (y - _top) * Width + area.Left - _left, area.Width);
            if (c.A == 255) line.Fill(solid);
            else for (int i = 0; i < line.Length; i++) line[i] = Mix(line[i], (uint)(c.B * c.A), (uint)(c.G * c.A), (uint)(c.R * c.A), 255u - c.A);
        }
    }

    private static uint Mix(uint under, uint b, uint g, uint r, uint rest) =>
        0xFF000000u | ((under >> 16 & 255) * rest + r + 127) / 255 << 16 | ((under >> 8 & 255) * rest + g + 127) / 255 << 8 | ((under & 255) * rest + b + 127) / 255;

    private void Settle() { if (_textPending) { GdiFlush(); _textPending = false; } }

    private Gdi.Graphics Shapes()
    {
        Settle();
        _shapes.SetClip(new Gdi.Rectangle(Clip.Left - _left, Clip.Top - _top, Clip.Width, Clip.Height));
        return _shapes;
    }

    private static Gdi.Color Of(Color c) => Gdi.Color.FromArgb(c.A, c.R, c.G, c.B);

    /// <summary>A filled box with an outline, both optional.</summary>
    public void Frame(Px r, Color back, Color edge, Thickness line, double corner)
    {
        if (r.Empty || !r.Touches(Clip)) return;
        int l = Px.Line(line.Left), t = Px.Line(line.Top), rr = Px.Line(line.Right), b = Px.Line(line.Bottom);
        bool outline = edge.A > 0 && l + t + rr + b > 0;
        double round = Math.Min(corner * Px.Scale, Math.Min(r.Width, r.Height) / 2.0);
        if (round < 1)
        {
            Fill(r, back);
            if (!outline) return;
            Fill(r with { Bottom = r.Top + t }, edge);
            Fill(r with { Top = r.Bottom - b }, edge);
            Fill(new(r.Left, r.Top + t, r.Left + l, r.Bottom - b), edge);
            Fill(new(r.Right - rr, r.Top + t, r.Right, r.Bottom - b), edge);
            return;
        }
        var g = Shapes();
        if (back.A > 0)
        {
            using var brush = new Gdi.SolidBrush(Of(back));
            using var path = Round(r, 0, round);
            g.FillPath(brush, path);
        }
        if (outline)
        {
            using var pen = new Gdi.Pen(Of(edge), l);
            using var path = Round(r, l / 2f, round);
            g.DrawPath(pen, path);
        }
        g.Flush(FlushIntention.Sync);
    }

    private GraphicsPath Round(Px r, float inset, double corner)
    {
        float x = r.Left - _left + inset, y = r.Top - _top + inset, w = r.Width - 2 * inset, h = r.Height - 2 * inset, d = Math.Min(Math.Max(1, (float)(corner - inset) * 2), Math.Min(w, h));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private Gdi.PointF[] Pixels(List<Point> points, Rect at) =>
        points.Select(p => new Gdi.PointF((float)((at.X + p.X) * Px.Scale - _left), (float)((at.Y + p.Y) * Px.Scale - _top))).ToArray();

    public void Line(List<Point> points, Rect at, Color c, double thick, bool dashed)
    {
        var g = Shapes();
        using var pen = new Gdi.Pen(Of(c), (float)(thick * Px.Scale)) { LineJoin = LineJoin.Round };
        if (dashed) pen.DashPattern = [2, 2];
        g.DrawLines(pen, Pixels(points, at));
        g.Flush(FlushIntention.Sync);
    }

    public void Area(List<Point> points, Rect at, Color c)
    {
        var g = Shapes();
        using var brush = new Gdi.SolidBrush(Of(c));
        g.FillPolygon(brush, Pixels(points, at));
        g.Flush(FlushIntention.Sync);
    }

    public void Text(string text, Font font, int x, int y, Color c)
    {
        if (text == "" || c.A == 0) return;
        SelectObject(_dc, font.Handle);
        SetTextColor(_dc, (uint)(c.R | c.G << 8 | c.B << 16));
        var clip = new Box { Left = Clip.Left - _left, Top = Clip.Top - _top, Right = Clip.Right - _left, Bottom = Clip.Bottom - _top };
        ExtTextOut(_dc, x - _left, y - _top, 4 /* clipped */, ref clip, text, (uint)text.Length, IntPtr.Zero);
        _textPending = true;
    }

    public void Picture(Picture32 picture, Px at)
    {
        var area = at.Meet(Clip);
        if (area.Empty) return;
        Settle();
        fixed (byte* pixels = picture.Pixels)
            for (int y = area.Top; y < area.Bottom; y++)
            {
                uint* from = (uint*)pixels + (y - at.Top) * picture.Height / at.Height * picture.Width, to = _bits + (y - _top) * Width - _left;
                for (int x = area.Left; x < area.Right; x++)
                {
                    uint p = from[(x - at.Left) * picture.Width / at.Width], a = p >> 24;
                    if (a != 0) to[x] = Mix(to[x], (p & 255) * 255, (p >> 8 & 255) * 255, (p >> 16 & 255) * 255, 255 - a);
                }
            }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left, Top, Right, Bottom; }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, uint how);
    [DllImport("gdi32.dll", EntryPoint = "ExtTextOutW", CharSet = CharSet.Unicode)]
    private static extern bool ExtTextOut(IntPtr dc, int x, int y, uint options, ref Box clip, string text, uint length, IntPtr gaps);
}

/// <summary>A Windows font at one size in pixels.</summary>
internal sealed class Font
{
    public readonly IntPtr Handle;
    public readonly int Height, Ascent;
    private static readonly IntPtr Ruler = CreateCompatibleDC(IntPtr.Zero);

    public Font(int pixels, bool bold, bool symbol, bool arrow)
    {
        // The same faces Windows 11's own apps use. Where they are missing, the older Segoe UI.
        string face = arrow ? "Segoe UI Symbol" : symbol ? "Segoe Fluent Icons" : pixels >= 20 * Px.Scale ? bold ? "Segoe UI Variable Display Semib" : "Segoe UI Variable Display" : bold ? "Segoe UI Variable Text Semibold" : "Segoe UI Variable Text";
        Handle = Make(face, pixels, 400);
        if (Handle == IntPtr.Zero) Handle = Make(symbol ? "Segoe MDL2 Assets" : bold ? "Segoe UI Semibold" : "Segoe UI", pixels, 400);
        if (Handle == IntPtr.Zero) Handle = CreateFont(-pixels, 0, 0, 0, bold ? 600 : 400, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        SelectObject(Ruler, Handle);
        GetTextMetrics(Ruler, out var m);
        (Height, Ascent) = (m.Height, m.Ascent);
    }

    private static IntPtr Make(string face, int pixels, int weight)
    {
        IntPtr font = CreateFont(-pixels, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 4 /* smooth, without colored edges */, 0, face);
        SelectObject(Ruler, font);
        var got = new char[64];
        int n = GetTextFace(Ruler, got.Length, got);
        if (n > 0 && new string(got, 0, n).TrimEnd('\0').Equals(face, StringComparison.OrdinalIgnoreCase)) return font;
        SelectObject(Ruler, GetStockObject(17));
        DeleteObject(font);
        return IntPtr.Zero;
    }

    public int Width(string text)
    {
        if (text == "") return 0;
        SelectObject(Ruler, Handle);
        GetTextExtentPoint32(Ruler, text, text.Length, out var size);
        return size.Width;
    }

    /// <summary>How many characters fit.</summary>
    public int Fits(string text, int width)
    {
        SelectObject(Ruler, Handle);
        GetTextExtentExPoint(Ruler, text, text.Length, width, out int n, IntPtr.Zero, out _);
        return n;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Extent { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Metrics
    {
        public int Height, Ascent, Descent, InternalLeading, ExternalLeading, AverageWidth, MaxWidth, Weight, Overhang, AspectX, AspectY;
        public char First, Last, Default, Break;
        public byte Italic, Underlined, StruckOut, Pitch, Letters;
    }
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int which);
    [DllImport("gdi32.dll", EntryPoint = "CreateFontW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strike, uint charset, uint precision, uint clip, uint quality, uint pitch, string face);
    [DllImport("gdi32.dll", EntryPoint = "GetTextFaceW", CharSet = CharSet.Unicode)] private static extern int GetTextFace(IntPtr dc, int count, [Out] char[] name);
    [DllImport("gdi32.dll", EntryPoint = "GetTextMetricsW", CharSet = CharSet.Unicode)] private static extern bool GetTextMetrics(IntPtr dc, out Metrics metrics);
    [DllImport("gdi32.dll", EntryPoint = "GetTextExtentPoint32W", CharSet = CharSet.Unicode)] private static extern bool GetTextExtentPoint32(IntPtr dc, string text, int count, out Extent size);
    [DllImport("gdi32.dll", EntryPoint = "GetTextExtentExPointW", CharSet = CharSet.Unicode)]
    private static extern bool GetTextExtentExPoint(IntPtr dc, string text, int count, int most, out int fits, IntPtr each, out Extent size);
}

internal static class Fonts
{
    private static readonly Dictionary<(int, bool, bool, bool), Font> Made = [];

    public static Font Get(double size, bool bold, bool symbol, bool arrow = false)
    {
        var key = (Px.Of(size), bold && !arrow, symbol, arrow);
        if (!Made.TryGetValue(key, out var font)) Made[key] = font = new(key.Item1, bold, symbol, arrow);
        return font;
    }
}
