using System.Windows.Forms;
using System.Runtime.InteropServices;
using TaskManager.Core;

namespace TaskManager.Window;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // "--end pid:start ..." is this same program, started with administrator rights to end one app.
        if (args is ["--end", ..])
        {
            var targets = new List<ProcessRef>();
            foreach (string arg in args.Skip(1))
            {
                var parts = arg.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int pid) || !long.TryParse(parts[1], out long created)) return 2;
                targets.Add(new ProcessRef(pid, created));
            }
            return AppEnder.Force(targets, elevated: true) == EndResult.Ended ? 0 : 1;
        }

        // One window at a time: opening it again brings back the one that is open.
        using var mutex = new Mutex(true, @"Local\BetterTaskManager.Window", out bool first);
        if (!first && Picture.Asked == null)
        {
            IntPtr open = FindWindow(null, MainWindow.WindowTitle);
            if (open != IntPtr.Zero)
            {
                if (IsIconic(open)) ShowWindow(open, 9 /* restore */);
                SetForegroundWindow(open);
            }
            return 0;
        }

        // Stay responsive when other programs keep every core busy.
        try { using var me = System.Diagnostics.Process.GetCurrentProcess(); me.PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal; }
        catch (System.ComponentModel.Win32Exception) { }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        // An error ends the program and leaves a report in Windows' event log, instead of a window that is half broken.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var window = new MainWindow();
        if (Picture.Asked != null) Application.Run(); else Application.Run(window);
        return 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? type, string title);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}
