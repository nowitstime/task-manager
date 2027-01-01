#nullable enable
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TaskManager.Core;

/// <summary>What one process of an app uses. The GPU figure is for the engine the whole app uses most, so that parts add up.</summary>
public sealed record PartUse(double Cpu, long Memory, double Gpu, long GpuMemory, double Files)
{
    public double? Down { get; init; }
    public double? Up { get; init; }
    public Dictionary<string, double>? OnDrives { get; init; }
}

public enum PartRole { Unknown, Main, Page, Extension, Graphics, Helper }

/// <param name="Parent">What started it, if that is still running.</param>
public sealed record PartInfo(string? Path, PartRole Role, ProcessRef? Parent);

/// <summary>One line inside an opened app: one process, or several that do the same job.</summary>
public sealed record AppPart(string Key, string Name, PartRole Role, string? Path, AppUsage Use)
{
    public List<ProcessRef> Pids => Use.Pids;

    /// <summary>What an app that isn't a browser shows in its windows. Ending it usually leaves them blank.</summary>
    public bool IsWindowContents => Role is PartRole.Page or PartRole.Extension && Name == AppParts.WindowContents;
}

public static class AppParts
{
    public const string WindowContents = "Window contents";

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe" };

    /// <summary>Splits an app into lines that together hold every one of its processes.</summary>
    /// <param name="heaviest">The page shown on its own last time. It stays until another is clearly heavier.</param>
    public static List<AppPart> Of(AppUsage app, IReadOnlyDictionary<ProcessRef, PartInfo> known, ProcessRef? heaviest = null)
    {
        var all = app.Pids.Zip(app.Parts, (pid, use) => (Pid: pid, Use: use, Info: known.GetValueOrDefault(pid) ?? new(null, PartRole.Unknown, null))).ToList();
        // Only the app's own program has roles worth naming. Anything else it runs goes by its file name.
        bool Own(PartInfo i) => i.Path != null && i.Path.Equals(app.Path, StringComparison.OrdinalIgnoreCase);
        var starters = all.Where(x => Own(x.Info) && x.Info.Role != PartRole.Unknown).Select(x => x.Info.Parent).OfType<ProcessRef>().ToHashSet();
        PartRole Role((ProcessRef Pid, PartUse Use, PartInfo Info) x) =>
            !Own(x.Info) ? PartRole.Unknown : x.Info.Role != PartRole.Unknown ? x.Info.Role : starters.Contains(x.Pid) ? PartRole.Main : PartRole.Unknown;

        bool browser = Browsers.Contains(FileName(app.Path));
        var pages = browser ? all.Where(x => Role(x) == PartRole.Page).ToList() : [];
        ProcessRef? top = null;
        if (pages.Count > 0)
        {
            var most = pages.MaxBy(x => x.Use.Memory);
            var before = pages.FirstOrDefault(x => x.Pid == heaviest);
            top = before.Pid != null && most.Use.Memory < before.Use.Memory * 1.2 ? before.Pid : most.Pid;
        }
        bool extensions = all.Any(x => Role(x) == PartRole.Extension);

        return all.GroupBy(x => Role(x) switch
        {
            PartRole.Unknown => "file:" + x.Info.Path?.ToLowerInvariant(),
            PartRole.Page when x.Pid == top => "heaviest",
            PartRole.Page or PartRole.Extension => "pages",
            var r => r.ToString()
        }).Select(g =>
        {
            var first = g.First();
            var role = Role(first);
            int count = g.Count();
            string name = role switch
            {
                PartRole.Main => browser ? "The browser itself" : "The app itself",
                PartRole.Graphics => "Graphics",
                PartRole.Helper => count == 1 ? "Helper" : "Helpers",
                PartRole.Page or PartRole.Extension when !browser => WindowContents,
                PartRole.Page or PartRole.Extension when g.Key == "heaviest" => pages.Count == 1 ? "Page" : "Heaviest page",
                PartRole.Page or PartRole.Extension => pages.Count <= 1 ? "Extensions" : extensions ? "Other pages, extensions" : "Other pages",
                _ => first.Info.Path == null ? "Parts without a file" : FileName(first.Info.Path)
            };
            return new AppPart(g.Key, name, role, first.Info.Path, Sum(app, g.Select(x => (x.Pid, x.Use)).ToList()));
        }).ToList();
    }

    private static AppUsage Sum(AppUsage app, List<(ProcessRef Pid, PartUse Use)> parts)
    {
        bool measured = app.OnDrives != null;
        var drives = new Dictionary<string, double>();
        foreach (var (_, use) in parts)
            foreach (var (name, bytes) in use.OnDrives ?? []) drives[name] = drives.GetValueOrDefault(name) + bytes;
        return new AppUsage(app.Name, app.Group, parts.Count, Math.Min(100, parts.Sum(p => p.Use.Cpu)), parts.Sum(p => p.Use.Memory),
            Math.Min(100, parts.Sum(p => p.Use.Gpu)), parts.Sum(p => p.Use.GpuMemory))
        {
            Pids = parts.Select(p => p.Pid).ToList(), Files = parts.Sum(p => p.Use.Files),
            Down = measured ? parts.Sum(p => p.Use.Down ?? 0) : null, Up = measured ? parts.Sum(p => p.Use.Up ?? 0) : null, OnDrives = measured ? drives : null
        };
    }

    public static string FileName(string? path) => path == null ? "" : path[(path.LastIndexOf('\\') + 1)..];

    // Browsers, and apps built from one, say what each process is for when they start it.
    private static readonly Regex TypeArgument = new(@"\s--type=([\w-]+)", RegexOptions.Compiled);

    public static PartRole RoleOf(string? command)
    {
        if (command == null) return PartRole.Unknown;
        if (command.Contains(" -contentproc", StringComparison.Ordinal)) // Firefox
            return command[(command.TrimEnd().LastIndexOf(' ') + 1)..].Trim() switch { "tab" => PartRole.Page, "extension" => PartRole.Extension, "gpu" => PartRole.Graphics, _ => PartRole.Helper };
        var type = TypeArgument.Match(command);
        if (!type.Success) return PartRole.Unknown;
        return type.Groups[1].Value switch
        {
            "renderer" => command.Contains(" --extension-process", StringComparison.Ordinal) ? PartRole.Extension : PartRole.Page,
            "gpu-process" => PartRole.Graphics,
            _ => PartRole.Helper
        };
    }

    /// <summary>Looks up where each process runs from, what it is for and what started it. The command line is not kept.</summary>
    public static Dictionary<ProcessRef, PartInfo> Read(IReadOnlyCollection<ProcessRef> wanted)
    {
        using var reader = new ProcessReader();
        var running = reader.Read().Where(p => p.Pid != 0).ToDictionary(p => p.Pid);
        var facts = new FactsReader();
        var result = new Dictionary<ProcessRef, PartInfo>();
        foreach (var pid in wanted)
        {
            if (!running.TryGetValue(pid.Pid, out var p) || p.CreateTime != pid.Created) { result[pid] = new(null, PartRole.Unknown, null); continue; }
            // Windows reuses process numbers, so a "parent" that started later is somebody else.
            var parent = running.TryGetValue(p.ParentPid, out var q) && q.Pid != p.Pid && q.CreateTime <= p.CreateTime ? new ProcessRef(q.Pid, q.CreateTime) : null;
            result[pid] = new(facts.PathOf(pid.Pid), RoleOf(CommandLine(pid.Pid)), parent);
        }
        return result;
    }

    // Null for processes Windows won't let this account ask about.
    private static string? CommandLine(int pid)
    {
        IntPtr process = OpenProcess(0x1000 /* only basic questions */, false, pid);
        if (process == IntPtr.Zero) return null;
        const int Bytes = 70_000;
        IntPtr buffer = Marshal.AllocHGlobal(Bytes);
        try
        {
            if (NtQueryInformationProcess(process, 60, buffer, Bytes, out _) != 0) return null;
            IntPtr text = Marshal.ReadIntPtr(buffer, 8);
            return text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, (ushort)Marshal.ReadInt16(buffer) / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int question, IntPtr buffer, int size, out int returned);
}
