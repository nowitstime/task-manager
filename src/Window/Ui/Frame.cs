using System.Runtime.InteropServices;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Gdi = System.Drawing;

namespace TaskManager.Window.Ui;

// The window's own title bar. Windows still draws the border and the shadow, and still moves, sizes and snaps it.
internal partial class Host
{
    private const int NcCalcSize = 0x83, NcHitTest = 0x84, NcMouseMove = 0xA0, NcMouseLeave = 0x2A2, NcLeftDown = 0xA1, NcLeftDouble = 0xA3, NcLeftUp = 0xA2, SettingChange = 0x1A, GetObject = 0x3D, MaxButton = 9;

    /// <summary>Drawn by the window but known to Windows, so that resting on it offers the snap layouts.</summary>
    protected Button? Maximize;
    public event Action? ThemeChanged;

    public static bool WindowsIsDark => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    protected void DarkFrame(bool dark) { int on = dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref on, 4); }

    protected override void WndProc(ref Forms.Message m)
    {
        switch (m.Msg)
        {
            case NcCalcSize when m.WParam != 0:
                int top = Marshal.ReadInt32(m.LParam, 4);
                base.WndProc(ref m);
                // Keeps the sides, which are for sizing, and takes back the title bar.
                Marshal.WriteInt32(m.LParam, 4, top + (IsZoomed(Handle) ? Edge : 0));
                if (IsZoomed(Handle)) LeaveTaskbarEdge(m.LParam);
                m.Result = 0;
                return;
            // WinForms' newer accessibility only knows its own controls. Without an answer here, Windows asks for the
            // older kind, which Spoken.cs provides, and translates it.
            case GetObject when (int)(long)m.LParam == -25:
                m.Result = 0;
                return;
            case NcHitTest:
                base.WndProc(ref m);
                if (m.Result != 1 /* inside */ && m.Result != 2) return;
                m.Result = PartAt(PointToClient(new Gdi.Point((short)(long)m.LParam, (short)((long)m.LParam >> 16))));
                return;
            case NcMouseMove when m.WParam == MaxButton:
                var track = new Track { Size = Marshal.SizeOf<Track>(), Flags = 0x12, Window = Handle };
                TrackMouseEvent(ref track);
                Hover(Units(PointToClient(Forms.Cursor.Position)));
                break;
            case NcMouseMove:
                Hover(null);
                break;
            case NcMouseLeave:
                if (_pointer == null) Hover(null);
                if (Maximize != null) Maximize.Down = false;
                break;
            case NcLeftDown or NcLeftDouble when m.WParam == MaxButton:
                Maximize!.Down = true;
                return;
            case NcLeftUp when m.WParam == MaxButton:
                if (Maximize!.Down) { Maximize.Down = false; Maximize.Push(); }
                return;
            case NcLeftDown when _popups is [.., { Dialog: false }]:
                _popups[^1].Close();
                break;
            case SettingChange when m.LParam != 0 && Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet":
                ThemeChanged?.Invoke();
                break;
        }
        base.WndProc(ref m);
    }

    // A taskbar that hides itself only comes back if the pointer can reach the edge of the screen it hides behind.
    private void LeaveTaskbarEdge(IntPtr area)
    {
        var screen = Forms.Screen.FromHandle(Handle).Bounds;
        var bar = new AppBar { Size = Marshal.SizeOf<AppBar>(), Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom };
        for (int edge = 0; edge < 4; edge++)
        {
            bar.Edge = edge;
            if (SHAppBarMessage(11 /* the one that hides at this edge */, ref bar) == 0) continue;
            Marshal.WriteInt32(area, edge * 4, Marshal.ReadInt32(area, edge * 4) + (edge < 2 ? 2 : -2));
        }
    }

    private int Edge => GetSystemMetricsForDpi(33, (uint)DeviceDpi) + GetSystemMetricsForDpi(92, (uint)DeviceDpi);

    private int PartAt(Gdi.Point p)
    {
        if (WindowState == Forms.FormWindowState.Normal && p.Y < Px.Of(5)) return p.X < Px.Of(10) ? 13 : p.X >= ClientSize.Width - Px.Of(10) ? 14 : 12;
        var on = Units(p);
        if (_popups.Count > 0 && _popups[^1].Covers(on)) return 1;
        var hit = Root.At(on);
        return Maximize?.Contains(hit) == true ? MaxButton : hit?.MovesWindow == true ? 2 /* the title */ : 1;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Track { public int Size, Flags; public IntPtr Window; public int Time; }
    [StructLayout(LayoutKind.Sequential)] private struct AppBar { public int Size; public IntPtr Window; public int Message, Edge, Left, Top, Right, Bottom; public IntPtr Extra; }
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(int message, ref AppBar bar);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref Track track);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int which, uint dpi);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int which, ref int value, int size);
}
