using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TaskManager.Core;

// A plain view of what the monitor knows, until the real window exists.
// ShowApps.exe          live, until Ctrl+C
// ShowApps.exe --once   one reading, every app
const double GB = 1024.0 * 1024 * 1024;
bool once = args.Contains("--once");
Console.OutputEncoding = Encoding.UTF8;

using var pipe = new NamedPipeClientStream(".", MonitorNames.Pipe, PipeDirection.In, PipeOptions.CurrentUserOnly);
try { pipe.Connect(3000); }
catch (TimeoutException)
{
    Console.WriteLine("The monitor isn't running. Start Monitor.exe first.");
    if (!once) { Console.WriteLine("Press Enter to close."); Console.ReadLine(); }
    return 1;
}
using var reader = new StreamReader(pipe, Encoding.UTF8);
while (reader.ReadLine() is { } line)
{
    var s = JsonSerializer.Deserialize(line, SnapshotJson.Default.Snapshot)!;
    var text = new StringBuilder();
    text.AppendLine($"{s.Time:HH:mm:ss}   CPU {s.Cpu:0}%   GPU {s.Gpu:0}%{(s.GpuTemperature is { } t ? $" ({t:0} °C)" : "")}   " +
        $"GPU memory {s.GpuMemoryUsed / GB:0.0} of {s.GpuMemoryTotal / GB:0} GB   Memory {s.MemoryUsed / GB:0.0} of {s.MemoryTotal / GB:0} GB");
    text.AppendLine();
    text.AppendLine($"{"",-42}{"CPU",8}{"GPU",8}{"GPU mem",10}{"Memory",10}");
    foreach (var (group, title) in new[] { (AppGroup.YourApps, "YOUR APPS"), (AppGroup.Background, "BACKGROUND APPS"), (AppGroup.Windows, "WINDOWS") })
    {
        var apps = s.Apps.Where(a => a.Group == group).OrderByDescending(a => a.Memory).ToList();
        text.AppendLine(Row(title, apps.Sum(a => a.Cpu), Math.Min(100, apps.Sum(a => a.Gpu)), apps.Sum(a => a.GpuMemory), apps.Sum(a => a.Memory)));
        int show = once ? apps.Count : 10;
        foreach (var a in apps.Take(show))
            text.AppendLine(Row($"  {a.Name}{(a.Processes > 1 ? $" ({a.Processes})" : "")}", a.Cpu, a.Gpu, a.GpuMemory, a.Memory));
        if (apps.Count > show) text.AppendLine($"  and {apps.Count - show} smaller");
        text.AppendLine();
    }
    text.AppendLine(Row("Memory not tied to an app", null, null, null, s.MemoryNotTiedToApps));
    if (!once) Console.Clear();
    Console.Write(text);
    if (once) return 0;
}
Console.WriteLine("The monitor stopped.");
return 0;

static string Row(string name, double? cpu, double? gpu, long? gpuMemory, long memory) =>
    $"{(name.Length > 41 ? name[..41] : name),-42}{(cpu is { } c ? $"{c:0.0}%" : ""),8}{(gpu is { } g ? $"{g:0.0}%" : ""),8}" +
    $"{(gpuMemory is { } m ? $"{m / GB:0.00} GB" : ""),10}{$"{memory / GB:0.00} GB",10}";
