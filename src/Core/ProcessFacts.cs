#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TaskManager.Core;

/// <summary>What the grouping rules need to know about one process.</summary>
public sealed record ProcessFacts(
    int Pid, int ParentPid, long CreateTime, int SessionId, string Exe, string? Path,
    string Description = "", string Product = "", string Company = "");

/// <summary>Finds each program's file and version details, once per process.</summary>
public sealed class FactsReader
{
    private readonly Dictionary<(int, long), ProcessFacts> _known = new();
    private readonly Dictionary<string, (string Description, string Product, string Company)> _versions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Device, string Drive)> _drives = ReadDrives();

    public List<ProcessFacts> Read(List<ProcessInfo> processes)
    {
        var result = new List<ProcessFacts>(processes.Count);
        foreach (var p in processes)
        {
            if (p.Pid == 0) continue;
            var key = (p.Pid, p.CreateTime);
            if (!_known.TryGetValue(key, out var facts))
            {
                string? path = PathOf(p.Pid);
                var v = path == null ? ("", "", "") : VersionOf(path);
                facts = new ProcessFacts(p.Pid, p.ParentPid, p.CreateTime, p.SessionId, p.Name, path, v.Item1, v.Item2, v.Item3);
                _known[key] = facts;
            }
            result.Add(facts);
        }
        if (_known.Count > result.Count * 2)
        {
            _known.Clear();
            foreach (var f in result) _known[(f.Pid, f.CreateTime)] = f;
        }
        return result;
    }

    private (string, string, string) VersionOf(string path)
    {
        if (_versions.TryGetValue(path, out var found)) return found;
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            found = ((v.FileDescription ?? "").Trim(), (v.ProductName ?? "").Trim(), (v.CompanyName ?? "").Trim());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            found = ("", "", "");
        }
        return _versions[path] = found;
    }

    // Asks for the file name by process number, so no process has to be opened.
    internal string? PathOf(int pid)
    {
        const int SystemProcessIdInformation = 88;
        const int Bytes = 32 * 1024;
        IntPtr text = Marshal.AllocHGlobal(Bytes), info = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.WriteInt64(info, 0, pid);
            Marshal.WriteInt64(info, 8, 0);
            Marshal.WriteInt16(info, 10, unchecked((short)(Bytes - 2)));
            Marshal.WriteIntPtr(info, 16, text);
            if (Native.NtQuerySystemInformation(SystemProcessIdInformation, info, 24, out _) != 0) return null;
            int length = (ushort)Marshal.ReadInt16(info, 8);
            if (length == 0) return null;
            string path = Marshal.PtrToStringUni(text, length / 2);
            foreach (var (device, drive) in _drives)
                if (path.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase)) return drive + path[device.Length..];
            return path.Contains('\\') ? path : null;
        }
        finally
        {
            Marshal.FreeHGlobal(text);
            Marshal.FreeHGlobal(info);
        }
    }

    private static List<(string, string)> ReadDrives()
    {
        var result = new List<(string, string)>();
        var buffer = new StringBuilder(1024);
        for (char c = 'A'; c <= 'Z'; c++)
            if (QueryDosDevice(c + ":", buffer, buffer.Capacity) != 0) result.Add((buffer.ToString(), c + ":"));
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string name, StringBuilder target, int size);
}

/// <summary>Which processes have a window the person can see or has minimized.</summary>
public static class OpenWindows
{
    private delegate bool EnumProc(IntPtr window, IntPtr data);

    public static HashSet<int> Pids()
    {
        var pids = new HashSet<int>();
        ForEach((_, owners) => pids.UnionWith(owners));
        return pids;
    }

    /// <summary>Every process with a window, and among those the ones with a window that has ignored Windows for five seconds.</summary>
    public static (HashSet<int> All, HashSet<int> Stuck) PidsAndStuck()
    {
        HashSet<int> all = [], stuck = [];
        ForEach((window, owners) =>
        {
            all.UnionWith(owners);
            if (IsHungAppWindow(window)) stuck.UnionWith(owners);
        });
        return (all, stuck);
    }

    /// <summary>The process whose window is in front and fills a whole screen, or 0. Maximized windows don't count.</summary>
    public static int FullScreenPid()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || IsZoomed(window)) return 0;
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW") return 0; // the desktop itself
        var screen = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(window, out var r) || !GetMonitorInfo(MonitorFromWindow(window, 2), ref screen)) return 0;
        var m = screen.Screen;
        if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return 0;
        GetWindowThreadProcessId(window, out int pid);
        return pid;
    }

    /// <summary>The windows that belong to these processes.</summary>
    public static List<IntPtr> Of(HashSet<int> pids)
    {
        var windows = new List<IntPtr>();
        ForEach((window, owners) => { if (owners.Overlaps(pids)) windows.Add(window); });
        return windows;
    }

    private static void ForEach(Action<IntPtr, HashSet<int>> found)
    {
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero || GetWindowTextLength(window) == 0) return true;
            if ((GetWindowLong(window, -20) & 0x80) != 0) return true; // tool window
            if (DwmGetWindowAttribute(window, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            // Windows covers a frozen window with a faded copy of its own. The app is the one behind it.
            if (name.ToString() == "Ghost" && HungWindowFromGhostWindow(window) is var behind && behind != IntPtr.Zero) window = behind;
            GetWindowThreadProcessId(window, out int pid);
            var owners = new HashSet<int>();

            // Store apps sit inside a frame that belongs to Windows; the content belongs to the app.
            if (name.ToString() == "ApplicationFrameWindow")
                EnumChildWindows(window, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out int owner);
                    if (owner != pid) owners.Add(owner);
                    return true;
                }, IntPtr.Zero);
            else owners.Add(pid);
            found(window, owners);
            return true;
        }, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Screen, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr HungWindowFromGhostWindow(IntPtr ghost);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
