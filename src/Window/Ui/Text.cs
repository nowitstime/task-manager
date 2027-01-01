using System.Collections.ObjectModel;

namespace TaskManager.Window.Ui;

/// <summary>Part of a text, with its own size and color where they differ.</summary>
internal sealed record Run(string Text)
{
    public double? FontSize { get; init; }
    public Brush? Foreground { get; init; }
}

internal sealed class TextBlock : Element
{
    private string _text = "";
    private double _size = 14;
    private bool _bold, _icon;
    private Brush? _color;
    private TextWrapping _wrap;
    private TextAlignment _align;
    private int _most;

    public string Text { get => _text; set { if (Inlines.Count > 0) Inlines.Clear(); Set(ref _text, value, true); } }
    public double FontSize { get => _size; set => Set(ref _size, value, true); }
    public bool Bold { get => _bold; set => Set(ref _bold, value, true); }
    /// <summary>From Windows' own set of symbols.</summary>
    public bool Symbol { get => _icon; set => Set(ref _icon, value, true); }
    public Brush? Foreground { get => _color; set => Set(ref _color, value, false); }
    public TextWrapping TextWrapping { get => _wrap; set => Set(ref _wrap, value, true); }
    public TextAlignment TextAlignment { get => _align; set => Set(ref _align, value, true); }
    /// <summary>0 is no limit.</summary>
    public int MaxLines { get => _most; set => Set(ref _most, value, true); }
    public readonly Runs Inlines;
    public TextBlock() => Inlines = new(this);

    internal sealed class Runs(TextBlock owner) : Collection<Run>
    {
        protected override void InsertItem(int index, Run item) { base.InsertItem(index, item); owner.Remeasure(); }
        protected override void ClearItems() { base.ClearItems(); owner.Remeasure(); }
    }

    public string AllText => Inlines.Count > 0 ? string.Concat(Inlines.Select(r => r.Text)) : _text;

    private readonly record struct Piece(string Text, Font Font, Brush? Color, int X, int Width);
    private sealed record Line(List<Piece> Pieces, int Width, int Height, int Ascent);
    private List<Line> _lines = [];
    private double _laidOutFor = -1;

    protected override bool Draws => _lines.Count > 0 && (_text != "" || Inlines.Count > 0);
    protected override bool Solid => ToolTip != null;

    private IEnumerable<Run> Source => Inlines.Count > 0 ? Inlines : [new Run(_text)];

    /// <summary>How wide it is on one line, at another size if asked.</summary>
    public double NaturalWidth(double? size = null) =>
        Math.Ceiling(Source.Sum(r => Parts(r.Text).Sum(p => Fonts.Get(r.FontSize ?? size ?? _size, _bold, _icon, p.Arrow).Width(p.Text))) / Px.Scale * 100) / 100;

    // The arrows are only in Windows' symbol font.
    private static IEnumerable<(string Text, bool Arrow)> Parts(string text)
    {
        int at = text.IndexOfAny(['▾', '▸']);
        if (at < 0) { yield return (text, false); yield break; }
        if (at > 0) yield return (text[..at], false);
        yield return (text[at..(at + 1)], true);
        if (at + 1 < text.Length) yield return (text[(at + 1)..], false);
    }

    protected override Size MeasureOwn(Size room)
    {
        _laidOutFor = room.Width;
        _lines = Break(double.IsInfinity(room.Width) ? int.MaxValue : (int)Math.Floor(room.Width * Px.Scale + 0.5));
        return new(_lines.Max(l => l.Width) / Px.Scale, _lines.Sum(l => l.Height) / Px.Scale);
    }

    protected override void ArrangeOwn(Rect r)
    {
        // Narrower or wider than it was measured for.
        if (Math.Abs(r.Width - _laidOutFor) > 0.01 && (_lines.Max(l => l.Width) > r.Width * Px.Scale + 0.5 || _wrap != TextWrapping.NoWrap && r.Width > _laidOutFor)) MeasureOwn(new(r.Width, r.Height));
    }

    private List<Line> Break(int room)
    {
        var lines = new List<Line>();
        var now = new List<Piece>();
        int x = 0;
        var plain = Fonts.Get(_size, _bold, _icon);

        void End()
        {
            // A space at the end of a line takes no room.
            if (now.Count > 0 && now[^1].Text.EndsWith(' '))
            {
                var last = now[^1];
                string text = last.Text.TrimEnd(' ');
                now[^1] = last with { Text = text, Width = last.Font.Width(text) };
                x = last.X + now[^1].Width;
            }
            int ascent = now.Count == 0 ? plain.Ascent : now.Max(p => p.Font.Ascent), descent = now.Count == 0 ? plain.Height - plain.Ascent : now.Max(p => p.Font.Height - p.Font.Ascent);
            lines.Add(new(now, x, ascent + descent, ascent));
            (now, x) = ([], 0);
        }

        void Put(string text, Font font, Brush? color)
        {
            if (now.Count > 0 && now[^1].Font == font && now[^1].Color == color)
            {
                var last = now[^1];
                string all = last.Text + text;
                now[^1] = last with { Text = all, Width = font.Width(all) };
                x = last.X + now[^1].Width;
                return;
            }
            int wide = font.Width(text);
            now.Add(new(text, font, color, x, wide));
            x += wide;
        }

        foreach (var run in Source)
        {
            var font = Fonts.Get(run.FontSize ?? _size, _bold, _icon);
            string[] rows = run.Text.Split('\n');
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0) End();
                if (_wrap == TextWrapping.NoWrap || room == int.MaxValue) 
                {
                    foreach (var (part, arrow) in Parts(rows[i])) if (part != "") Put(part, arrow ? Fonts.Get(run.FontSize ?? _size, _bold, _icon, true) : font, run.Foreground);
                    continue;
                }
                foreach (string word in Words(rows[i]))
                {
                    bool last = _most > 0 && lines.Count == _most - 1;
                    if (!last && x > 0 && x + font.Width(word.TrimEnd(' ')) > room) End();
                    string rest = word;
                    // Paths have no spaces, so they break anywhere.
                    while (_wrap == TextWrapping.Wrap && x == 0 && font.Width(rest) > room && font.Fits(rest, room) is > 0 and var n && n < rest.Length)
                    {
                        Put(rest[..n], font, run.Foreground);
                        End();
                        rest = rest[n..];
                    }
                    Put(rest, font, run.Foreground);
                }
            }
        }
        End();
        for (int i = 0; i < lines.Count; i++) if (lines[i].Width > room) lines[i] = Trim(lines[i], room);
        return lines;
    }

    private static IEnumerable<string> Words(string text)
    {
        int from = 0;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == ' ' && (i + 1 == text.Length || text[i + 1] != ' ')) { yield return text[from..(i + 1)]; from = i + 1; }
        if (from < text.Length) yield return text[from..];
    }

    private static Line Trim(Line line, int room)
    {
        var kept = new List<Piece>();
        foreach (var p in line.Pieces)
        {
            int dots = p.Font.Width("…");
            if (p.X + p.Width + (p == line.Pieces[^1] ? 0 : dots) <= room) { kept.Add(p); continue; }
            string text = p.Text[..Math.Clamp(p.Font.Fits(p.Text, Math.Max(0, room - p.X - dots)), 0, p.Text.Length)].TrimEnd() + "…";
            kept.Add(p with { Text = text, Width = p.Font.Width(text) });
            break;
        }
        return line with { Pieces = kept, Width = Math.Min(room, kept[^1].X + kept[^1].Width) };
    }

    protected override void Draw(Painter p)
    {
        int left = Px.Of(Bounds.X), top = Px.Of(Bounds.Y), wide = Px.Of(Bounds.Right) - left;
        top += Math.Max(0, (Px.Of(Bounds.Bottom) - top - _lines.Sum(l => l.Height)) / 2);
        foreach (var line in _lines)
        {
            int x = left + (_align == TextAlignment.Right ? wide - line.Width : 0);
            foreach (var piece in line.Pieces)
                p.Text(piece.Text, piece.Font, x + piece.X, top + line.Ascent - piece.Font.Ascent, (piece.Color ?? _color)?.Color ?? default);
            top += line.Height;
        }
    }
}
