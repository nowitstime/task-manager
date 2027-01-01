using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>Colors and number formats, for each theme and style.</summary>
internal sealed class Look
{
    public readonly bool Calm;

    private readonly bool _dark;
    public bool Dark => _dark;
    public readonly Brush Page, Card, Header, Line, Text, Quiet, Track, Good, AlertBack, AlertLine, AlertText;

    /// <summary>The outline around whatever the pointer is on. Halfway between the thin lines and the gray text.</summary>
    public readonly Brush Hover;

    /// <summary>Behind an app that is open: a little lighter than the list on dark themes, a little darker on light ones.</summary>
    public readonly Brush Raised;

    /// <param name="theme">Light, Dark or Black.</param>
    public Look(Shade theme, bool calm)
    {
        Calm = calm;
        _dark = theme != Shade.Light;
        // The calmer style is one flat surface with thin lines. The original has cards on a page.
        uint[] c = (theme, calm) switch
        {
            //                       page      card      header    line      text      quiet     track     alert     its line  its text
            (Shade.Black, true) =>  [0x000000, 0x000000, 0x000000, 0x22282D, 0xD9DEE3, 0x929CA5, 0x22282D, 0x000000, 0x8A6A1E, 0xF2C65A],
            (Shade.Light, true) =>  [0xFFFFFF, 0xFFFFFF, 0xFFFFFF, 0xDCE2E7, 0x18222B, 0x55636F, 0xE4E9ED, 0xFFFFFF, 0xC79A2A, 0x7A5600],
            (_, true) =>            [0x1A1D21, 0x1A1D21, 0x1A1D21, 0x343A41, 0xE6EAEE, 0xA3ADB6, 0x343A41, 0x1A1D21, 0x9A7825, 0xF2C65A],
            (Shade.Black, false) => [0x000000, 0x0B0D0F, 0x15181B, 0x22282D, 0xE6EAEE, 0xA3ADB6, 0x2A3036, 0x3A2D0C, 0xC99B2E, 0xE6EAEE],
            (Shade.Light, false) => [0xE9EEF2, 0xFFFFFF, 0xF0F4F7, 0xE1E6EA, 0x18222B, 0x44525E, 0xFFFFFF, 0xFFEFC7, 0x8A6A14, 0x18222B],
            _ =>                    [0x17191D, 0x22262B, 0x2A2F35, 0x353B42, 0xF1F4F6, 0xB3BDC6, 0x3A4149, 0x4A3A12, 0xC99B2E, 0xF1F4F6]
        };
        var b = c.Select(x => new Brush(Rgb(x))).ToArray();
        (Page, Card, Header, Line, Text) = (b[0], b[1], b[2], b[3], b[4]);
        (Quiet, Track, AlertBack, AlertLine, AlertText) = (b[5], b[6], b[7], b[8], b[9]);
        Color from = Line.Color, to = Quiet.Color;
        Hover = new(Color.FromArgb(255, (byte)((from.R + to.R) / 2), (byte)((from.G + to.G) / 2), (byte)((from.B + to.B) / 2)));
        Color flat = Card.Color;
        Raised = new(Color.FromArgb(255, (byte)(flat.R + (from.R - flat.R) * 0.4), (byte)(flat.G + (from.G - flat.G) * 0.4), (byte)(flat.B + (from.B - flat.B) * 0.4)));
        Good = new(Rgb(_dark ? 0x5CC4B8u : 0x0F7168));
    }

    private static Color Rgb(uint c) => Color.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c);

    public Color Accent(Metric m) => Rgb(m switch
    {
        Metric.Cpu => _dark ? 0x82B4F2u : 0x1F5FAE,
        Metric.Gpu => _dark ? 0xD3A0E2u : 0x8A3C9E,
        Metric.GpuMemory => _dark ? 0xF0A574u : 0xA84700,
        Metric.Memory => _dark ? 0x5CC4B8u : 0x0F7168,
        Metric.Download or Metric.Upload => _dark ? 0x93CC7Eu : 0x3F7A2B,
        _ => _dark ? 0xF092ACu : 0xA83259
    });

    /// <summary>The accent laid over the card color at the given strength, as a solid color.</summary>
    public Brush Tint(Metric m, double strength)
    {
        Color a = Accent(m), b = Card.Color;
        byte Mix(byte x, byte y) => (byte)Math.Round(x * strength + y * (1 - strength));
        return new(Color.FromArgb(255, Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B)));
    }

    public static string Name(Metric m) => m switch
    {
        Metric.Cpu => "CPU", Metric.Gpu => "GPU", Metric.GpuMemory => "GPU memory", Metric.Memory => "Memory",
        Metric.Download => "Download", Metric.Upload => "Upload", Metric.Drives => "Drives", _ => "Drive"
    };

    /// <summary>A shorter name for the tiles, where there is little room. The full one is in the list and the tooltip.</summary>
    public static string Short(string name) => name switch
    {
        Grouping.Desktop => "Desktop", Grouping.Services => "Services", "Memory compression" => "Compressed", "Google Chrome" => "Chrome",
        _ => name.StartsWith("Microsoft ") ? name["Microsoft ".Length..] : name
    };

    public static string Format(Metric m, double value)
    {
        if (double.IsNaN(value)) return "–";
        if (m is Metric.Cpu or Metric.Gpu) return $"{value:0}%";
        if (m is Metric.Download or Metric.Upload) return Amount(value * 8 / 1e6) + " Mbps";
        if (m >= Metric.Drives) return Amount(value / 1048576) + " MB/s";
        double gb = value / (1024.0 * 1024 * 1024);
        return gb >= 9.95 ? $"{gb:0} GB" : gb >= 0.0995 ? $"{gb:0.0} GB" : $"{gb * 1024:0} MB";
    }

    private static string Amount(double v) => v < 0.05 ? "0" : v < 9.95 ? $"{v:0.0}" : $"{v:0}";

    /// <summary>What a spike reached, such as "CPU hit 91%" or "Drive C hit 96%".</summary>
    public static string Hit(Spike x) => x.Metric == Metric.Drive ? $"{x.Drive} hit {x.Peak:0}%" : $"{Name(x.Metric)} hit {Format(x.Metric, x.Peak)}";

    public TextBlock Label(string text, double size, bool bold = false, Brush? color = null) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Text, Bold = bold, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>Behind text that is being typed: as light as an ordinary button.</summary>
    public Brush Field => new(_dark ? Mix(Page.Color, 255, 0.06) : Page.Color);
    private static Color Mix(Color c, byte to, double by) => Color.FromArgb(255, (byte)(c.R + (to - c.R) * by), (byte)(c.G + (to - c.G) * by), (byte)(c.B + (to - c.B) * by));

    /// <summary>A button that looks like the surface it covers, with a light outline when pointed at.</summary>
    public Button Flat(Element content) => new(content) { BorderThickness = new(1), HoverBorder = Hover };

    /// <summary>The colors of ordinary buttons: a faint layer over whatever is behind them.</summary>
    public void Apply()
    {
        Brush Layer(byte strength, byte shade = 255) => new(Color.FromArgb(strength, shade, shade, shade));
        Button.Colors = _dark
            ? (Layer(255), Layer(0x5D), Layer(0x0F), Layer(0x1C), Layer(0x08), Layer(0x18))
            : (Layer(0xE4, 0), Layer(0x5C, 0), Layer(0x06, 0), Layer(0x0D, 0), Layer(0x12, 0), Layer(0x24, 0));
    }
}
