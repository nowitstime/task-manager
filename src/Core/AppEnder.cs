#nullable enable
using System.Runtime.InteropServices;

namespace TaskManager.Core;

public enum EndResult { Ended, NeedsPermission, Protected }

/// <summary>Closes or ends apps. Every process is checked by start time, because Windows reuses process numbers.</summary>
public static class AppEnder
{
    /// <summary>Asks the app's windows to close, so it can offer to save. False if it has no window to ask.</summary>
    public static bool AskToClose(IReadOnlyCollection<ProcessRef> processes)
    {
        var pids = processes.Where(IsRunning).Select(p => p.Pid).ToHashSet();
        bool asked = false;
        foreach (IntPtr window in OpenWindows.Of(pids)) asked |= PostMessage(window, 0x0010 /* WM_CLOSE */, 0, 0);
        return asked;
    }

    /// <summary>Ends the processes at once. Unsaved work is lost.</summary>
    public static EndResult Force(IReadOnlyCollection<ProcessRef> processes, bool elevated = false)
    {
        var result = EndResult.Ended;
        var windows = PartsOfWindows();
        foreach (var p in processes)
        {
            if (windows.Contains(p)) { result = EndResult.Protected; continue; }
            IntPtr handle = OpenProcess(Terminate | QueryLimited, false, p.Pid);
            if (handle == IntPtr.Zero)
            {
                if (IsRunning(p)) result = elevated ? EndResult.Protected : EndResult.NeedsPermission;
                continue;
            }
            try
            {
                if (Created(handle) != p.Created) continue; // a different process now
                if (!TerminateProcess(handle, 1) && Running(handle)) result = elevated ? EndResult.Protected : EndResult.NeedsPermission;
            }
            finally { CloseHandle(handle); }
        }
        return result;
    }

    // Checked again here, whatever the window asked for. The person's own group corrections don't count.
    private static HashSet<ProcessRef> PartsOfWindows()
    {
        using var reader = new ProcessReader();
        var facts = new FactsReader().Read(reader.Read());
        var identities = Grouping.Assign(facts, OpenWindows.Pids());
        return facts.Where(f => identities[f.Pid].Group == AppGroup.Windows).Select(f => new ProcessRef(f.Pid, f.CreateTime)).ToHashSet();
    }

    public static bool IsRunning(ProcessRef p)
    {
        IntPtr handle = OpenProcess(QueryLimited, false, p.Pid);
        if (handle == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5; // exists, but we may not look
        try { return Created(handle) == p.Created && Running(handle); }
        finally { CloseHandle(handle); }
    }

    private static bool Running(IntPtr handle) => !GetExitCodeProcess(handle, out uint code) || code == 259;
    private static long Created(IntPtr handle) => GetProcessTimes(handle, out long created, out _, out _, out _) ? created : -1;

    private const uint Terminate = 0x0001, QueryLimited = 0x1000;
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, nint w, nint l);
}
