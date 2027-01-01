using System.Runtime.InteropServices;

namespace TaskManager.Window;

/// <summary>An app's own icon, or a gear for the parts of Windows that have none.</summary>
internal sealed class AppIcon
{
    private const int Pixels = 48;
    private static readonly Dictionary<string, Task<byte[]?>> Loaded = new(StringComparer.OrdinalIgnoreCase);
    // Already at the size they are drawn, which saves most of the memory.
    private static readonly Dictionary<(string, int), Picture32?> Bitmaps = [];

    public readonly Grid Root = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _image = new();
    private readonly TextBlock _gear;
    private string? _shown = "";

    public AppIcon(Look look)
    {
        _gear = new TextBlock { Symbol = true, Text = "\uE713", FontSize = 14, Foreground = look.Quiet, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Root.Children.Add(_image);
        Root.Children.Add(_gear);
    }

    /// <param name="path">The app's program file, or null when there is none to show.</param>
    public async void Show(string? path)
    {
        if (path == _shown) return;
        _shown = path;
        _image.Source = null;
        _gear.Visibility = path == null ? Visibility.Visible : Visibility.Collapsed;
        if (path == null) return;
        int size = Px.Of(16);
        if (!Bitmaps.TryGetValue((path, size), out var bitmap))
        {
            // Reading files can be slow, so it happens off the window's thread.
            if (!Loaded.TryGetValue(path, out var load)) Loaded[path] = load = Task.Run(() => Read(path) is { } full ? Smaller(full, size) : null);
            byte[]? pixels = await load;
            Loaded.Remove(path);
            // One without an icon is remembered too, so that its file isn't read again and again.
            if (!Bitmaps.TryGetValue((path, size), out bitmap))
                Bitmaps[(path, size)] = bitmap = pixels != null ? new Picture32(size, size, pixels) : null;
        }
        if (_shown != path) return; // another app took this place meanwhile
        _image.Source = bitmap;
        _gear.Visibility = bitmap == null ? Visibility.Visible : Visibility.Collapsed;
    }

    // Each new pixel is the average of what it covers.
    private static byte[] Smaller(byte[] full, int size)
    {
        if (size == Pixels) return full;
        var small = new byte[size * size * 4];
        double step = Pixels / (double)size;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double b = 0, g = 0, r = 0, a = 0, all = 0;
                for (int v = (int)(y * step); v < Math.Min(Pixels, (y + 1) * step); v++)
                    for (int u = (int)(x * step); u < Math.Min(Pixels, (x + 1) * step); u++)
                    {
                        double part = (Math.Min(u + 1, (x + 1) * step) - Math.Max(u, x * step)) * (Math.Min(v + 1, (y + 1) * step) - Math.Max(v, y * step));
                        int i = (v * Pixels + u) * 4;
                        (b, g, r, a, all) = (b + full[i] * part, g + full[i + 1] * part, r + full[i + 2] * part, a + full[i + 3] * part, all + part);
                    }
                int at = (y * size + x) * 4;
                (small[at], small[at + 1], small[at + 2], small[at + 3]) = ((byte)Math.Round(b / all), (byte)Math.Round(g / all), (byte)Math.Round(r / all), (byte)Math.Round(a / all));
            }
        return small;
    }

    private static byte[]? Read(string path)
    {
        var icons = new IntPtr[1];
        if (PrivateExtractIcons(path, 0, Pixels, Pixels, icons, null, 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero)
        {
            // No icon inside: use the one Explorer would show.
            var info = new FileInfoResult();
            SHGetFileInfo(path, 0, ref info, Marshal.SizeOf<FileInfoResult>(), 0x100);
            icons[0] = info.Icon;
        }
        if (icons[0] == IntPtr.Zero) return null;
        try
        {
            byte[]? color = Draw(icons[0], 3);
            if (color == null) return null;
            bool hasAlpha = false;
            for (int i = 3; i < color.Length; i += 4) hasAlpha |= color[i] != 0;
            if (hasAlpha) return color;
            // Old icons keep their transparency in a separate black and white mask.
            byte[]? mask = Draw(icons[0], 1);
            for (int i = 0; i < color.Length; i += 4)
            {
                bool clear = mask != null && mask[i] != 0;
                if (clear) color[i] = color[i + 1] = color[i + 2] = 0;
                color[i + 3] = clear ? (byte)0 : (byte)255;
            }
            return color;
        }
        finally { DestroyIcon(icons[0]); }
    }

    // Four bytes per pixel, blue first, already multiplied by the alpha, which is what the bitmap expects.
    private static byte[]? Draw(IntPtr icon, uint part)
    {
        var header = new BitmapHeader { Size = 40, Width = Pixels, Height = -Pixels, Planes = 1, Bits = 32 };
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bitmap = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero) { DeleteDC(dc); return null; }
        IntPtr old = SelectObject(dc, bitmap);
        var pixels = new byte[Pixels * Pixels * 4];
        bool drawn = DrawIconEx(dc, 0, 0, icon, Pixels, Pixels, 0, IntPtr.Zero, part);
        GdiFlush();
        Marshal.Copy(bits, pixels, 0, pixels.Length);
        SelectObject(dc, old);
        DeleteObject(bitmap);
        DeleteDC(dc);
        return drawn ? pixels : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, X, Y, Used, Important;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoResult
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[]? ids, uint count, uint flags);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoResult info, int size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
