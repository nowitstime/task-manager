#nullable enable
using System.Text.RegularExpressions;

namespace TaskManager.Core;

public enum AppGroup { YourApps, Background, Windows }

public sealed record AppIdentity(string Name, AppGroup Group);

/// <summary>
/// Decides which app each process belongs to. Rules, first match wins:
/// the person's own correction; part of Windows; same app as another process; open window; background.
/// </summary>
public static class Grouping
{
    public const string Services = "Windows services", Desktop = "Desktop and taskbar", Core = "Windows system";

    // Programs that other apps use as a part. Each one follows whatever started it.
    private static readonly HashSet<string> Runtimes = Set(
        "python", "pythonw", "py", "node", "java", "javaw", "dotnet", "bash", "sh", "git", "ssh", "wsl", "wslhost",
        "cmd", "powershell", "pwsh", "conhost", "msedgewebview2", "crashpad_handler", "vbcscompiler", "msbuild");
    private static readonly HashSet<string> FollowWindowsToo = Set("msedgewebview2", "conhost");

    private static readonly HashSet<string> CoreExes = Set(
        "system", "registry", "secure system", "smss", "csrss", "wininit", "winlogon", "fontdrvhost", "logonui");
    private static readonly HashSet<string> DesktopExes = Set(
        "dwm", "explorer", "sihost", "taskhostw", "ctfmon", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "shellhost", "textinputhost", "runtimebroker", "applicationframehost", "dllhost", "lockapp", "widgets", "widgetboard",
        "tabtip", "systemsettingsbroker", "useroobebroker", "backgroundtaskhost", "crossdeviceservice", "smartscreen");

    // Only for apps whose own files give a poor name or none.
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["windowsterminal"] = "Windows Terminal", ["radeonsoftware"] = "AMD Software", ["amdrsserv"] = "AMD Software",
        ["phoneexperiencehost"] = "Phone Link", ["edgegameassist"] = "Edge Game Assist", ["steam"] = "Steam",
        ["onedrive"] = "Microsoft OneDrive", ["onedrive.sync.service"] = "Microsoft OneDrive", ["code"] = "VS Code",
        ["microsoft.cmdpal.ui"] = "Command Palette", ["taskmgr"] = "Task Manager",
        ["tailscale-ipn"] = "Tailscale", ["lghub_system_tray"] = "Logitech G HUB", ["lghub"] = "Logitech G HUB",
        ["lghub_agent"] = "Logitech G HUB", ["lghub_updater"] = "Logitech G HUB",
        ["microsoftstartfeedprovider"] = "Windows Widgets", ["gamingservices"] = "Xbox Gaming Services"
    };

    // Product names shared by unrelated programs, so no proof of being the same app.
    private static readonly HashSet<string> SharedProducts = Set(
        "electron", "node.js", "python", "microsoft® windows® operating system", "microsoft® windows® gameinput",
        "microsoft® .net", "qt6", "qt5", "sentry native sdk", "java platform se 8");

    private static readonly HashSet<string> PlainFolders = Set(
        "application", "app", "bin", "x64", "x86", "win64", "win-x64", "win32", "resources", "current", "cef", "lib", "helpers");
    private static readonly Regex VersionFolder = new(@"^([a-z]+-)?v?\d+(\.\d+)+.*$|^cef\..*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static HashSet<string> Set(params string[] items) => new(items, StringComparer.OrdinalIgnoreCase);

    private sealed class Cluster
    {
        public string Key = "";
        public readonly List<ProcessFacts> Members = new();
        public Cluster? Owner;
        public AppIdentity? Windows;
        public bool HasWindow, IsRuntime;
        public Cluster Top { get { var c = this; while (c.Owner != null) c = c.Owner; return c; } }
    }

    public static Dictionary<int, AppIdentity> Assign(
        List<ProcessFacts> processes, HashSet<int> withWindow, IReadOnlyDictionary<string, AppGroup>? corrections = null)
    {
        var byPid = processes.ToDictionary(p => p.Pid);
        var clusters = new Dictionary<string, Cluster>(StringComparer.OrdinalIgnoreCase);
        var clusterOf = new Dictionary<int, Cluster>();

        // 1. Put programs from the same install folder together.
        foreach (var p in processes)
        {
            string exe = ExeName(p);
            bool runtime = Runtimes.Contains(exe);
            var windows = runtime ? null : WindowsIdentity(p, exe);
            string key = windows != null ? "windows:" + windows.Name : runtime ? "runtime:" + p.Pid : FolderKey(p);
            if (!clusters.TryGetValue(key, out var c))
                clusters[key] = c = new Cluster { Key = key, Windows = windows, IsRuntime = runtime };
            c.Members.Add(p);
            c.HasWindow |= withWindow.Contains(p.Pid);
            clusterOf[p.Pid] = c;
        }

        // 2. "LGHUB\system_tray" belongs to "LGHUB" when that folder has a program of its own.
        foreach (var c in clusters.Values)
        {
            int slash = c.Key.IndexOf('\\');
            if (c.Key.StartsWith("app:") && slash > 0 && clusters.TryGetValue(c.Key[..slash], out var shorter)) Attach(c, shorter);
        }

        // 3. Same publisher and product name.
        var products = new Dictionary<string, Cluster>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in clusters.Values)
        {
            if (c.Windows != null || c.IsRuntime) continue;
            foreach (var p in c.Members)
            {
                if (p.Product == "" || p.Company == "" || SharedProducts.Contains(p.Product)) continue;
                string id = p.Company + "|" + p.Product;
                if (products.TryGetValue(id, out var first)) Attach(c, first);
                else products[id] = c;
            }
        }

        // 4. A helper with no window joins the one app that started it.
        foreach (var top in clusters.Values.Where(c => c.Owner == null && c.Windows == null).OrderBy(c => c.IsRuntime ? 0 : 1).ToList())
        {
            var all = clusters.Values.Where(c => c.Top == top).ToList();
            if (all.Any(c => c.HasWindow) || top.Key.StartsWith("game:")) continue;
            Cluster? starter = null;
            bool single = true;
            foreach (var p in all.SelectMany(c => c.Members))
            {
                var parent = Parent(p, byPid) is { } q ? clusterOf[q.Pid].Top : null;
                if (parent == top) continue;
                if (parent == null || (starter != null && parent != starter)) { single = false; break; }
                starter = parent;
            }
            if (!single || starter == null) continue;
            if (starter.Windows != null && !FollowWindowsToo.Contains(ExeName(top.Members[0]))) continue;
            // A script that starts a program often ends before it does, so the program goes by its own name from the start.
            if (starter.IsRuntime && !top.IsRuntime) continue;
            Attach(top, starter);
        }

        // 5. Name each app and choose its group.
        var result = new Dictionary<int, AppIdentity>();
        foreach (var app in clusters.Values.GroupBy(c => c.Top))
        {
            var identity = app.Key.Windows;
            if (identity == null && app.Key.IsRuntime && IsFromWindows(app.Key.Members[0]))
                identity = new AppIdentity(NameOf(app.Key.Members[0]), AppGroup.Windows);
            identity ??= new AppIdentity(
                NameOf(Main(app.Key.Members)), app.Any(c => c.HasWindow) ? AppGroup.YourApps : AppGroup.Background);
            if (corrections != null && corrections.TryGetValue(identity.Name, out var corrected))
                identity = identity with { Group = corrected };
            foreach (var p in app.SelectMany(c => c.Members)) result[p.Pid] = identity;
        }
        return result;
    }

    /// <summary>The program whose icon stands for the app: the one it is named after, or else the one with a window.</summary>
    public static string? IconFile(AppIdentity app, List<ProcessFacts> members, HashSet<int> withWindow)
    {
        if (app.Name is Services or Core or "Memory compression") return null;
        if (app.Name == Desktop) return members.FirstOrDefault(p => ExeName(p).Equals("explorer", StringComparison.OrdinalIgnoreCase))?.Path;
        return members.Where(p => p.Path != null)
            .OrderBy(p => NameOf(p) == app.Name ? 0 : 1).ThenBy(p => withWindow.Contains(p.Pid) ? 0 : 1).ThenBy(p => p.CreateTime).FirstOrDefault()?.Path;
    }

    private static void Attach(Cluster c, Cluster to)
    {
        c = c.Top;
        to = to.Top;
        if (c != to) c.Owner = to;
    }

    // Windows reuses process numbers, so a "parent" that started later is somebody else.
    private static ProcessFacts? Parent(ProcessFacts p, Dictionary<int, ProcessFacts> byPid) =>
        byPid.TryGetValue(p.ParentPid, out var parent) && parent.Pid != p.Pid && parent.CreateTime <= p.CreateTime ? parent : null;

    // The first program started that can say what it is called. Services and updaters often start
    // before the app itself, so they only name it when there is nothing better.
    private static ProcessFacts Main(List<ProcessFacts> members) =>
        members.OrderBy(p => Names.ContainsKey(ExeName(p)) ? 0 : p.Description == "" ? 3 : p.SessionId == 0 || IsHelperName(p) ? 2 : 1)
            .ThenBy(p => p.CreateTime).First();

    private static bool IsHelperName(ProcessFacts p) =>
        new[] { "service", "updat", "helper", "agent", "crash" }.Any(w => p.Description.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static string NameOf(ProcessFacts p)
    {
        string exe = ExeName(p);
        if (Names.TryGetValue(exe, out var name)) return name;
        // "PowerToys.Runner" is a code name; the product name is meant for people.
        bool codeName = p.Description.Contains('.') && !p.Description.Contains(' ');
        if (p.Description != "" && !(codeName && p.Product != "")) return p.Description;
        if (p.Product != "" && !SharedProducts.Contains(p.Product)) return p.Product;
        return exe.Replace('_', ' ');
    }

    private static string ExeName(ProcessFacts p) =>
        p.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p.Exe[..^4] : p.Exe;

    private static bool IsFromWindows(ProcessFacts p) =>
        p.Path != null && Relative(p.Path, @":\Windows\") != null;

    private static AppIdentity? WindowsIdentity(ProcessFacts p, string exe)
    {
        bool windows;
        if (p.Path == null) windows = true; // only the kernel's own processes have no file
        else if (IsFromWindows(p))
            windows = p.Company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                      (p.Company == "" && !p.Path.Contains(@"\DriverStore\", StringComparison.OrdinalIgnoreCase));
        else
        {
            windows = p.Path.Contains(@"\Microsoft\Windows Defender\", StringComparison.OrdinalIgnoreCase) ||
                      p.Path.Contains("_cw5n1h2txyewy\\", StringComparison.OrdinalIgnoreCase); // packages that ship as Windows
            windows |= p.Product == "Microsoft® Windows® Operating System" && p.Company == "Microsoft Corporation";
        }
        if (!windows) return null;

        string name =
            exe.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase) ? "Memory compression" :
            p.Path?.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase) == true ? "Windows Security" :
            CoreExes.Contains(exe) || p.Path == null ? Core :
            DesktopExes.Contains(exe) ? Desktop :
            p.SessionId == 0 || exe.Equals("svchost", StringComparison.OrdinalIgnoreCase) ? Services :
            NameOf(p);
        return new AppIdentity(name, AppGroup.Windows);
    }

    private static string? Relative(string path, string marker)
    {
        int at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : path[(at + marker.Length)..];
    }

    private static string FolderKey(ProcessFacts p)
    {
        string path = p.Path!;
        if (Relative(path, @"\steamapps\common\") is { } game) return "game:" + game.Split('\\')[0];
        if (Relative(path, @"\WindowsApps\") is { } package) return "app:" + package.Split('\\', '_')[0];
        string? rest = Relative(path, @":\Program Files\") ?? Relative(path, @":\Program Files (x86)\")
            ?? Relative(path, @"\AppData\Local\Programs\") ?? Relative(path, @"\AppData\Local\")
            ?? Relative(path, @"\AppData\Roaming\") ?? Relative(path, @":\ProgramData\");
        // The Temp folder holds unrelated programs.
        if (rest == null || rest.StartsWith(@"Temp\", StringComparison.OrdinalIgnoreCase)) return "path:" + path;

        var folders = rest.Split('\\').SkipLast(1).ToList();
        while (folders.Count > 1 && (PlainFolders.Contains(folders[^1]) || VersionFolder.IsMatch(folders[^1]))) folders.RemoveAt(folders.Count - 1);
        return folders.Count == 0 ? "path:" + path : "app:" + string.Join('\\', folders.Take(2));
    }
}
