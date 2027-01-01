#nullable enable
using System.Text.Json.Serialization;

namespace TaskManager.Core;

public sealed record AppUsage(string Name, AppGroup Group, int Processes, double Cpu, long Memory, double Gpu, long GpuMemory)
{
    public List<ProcessRef> Pids { get; init; } = [];

    /// <summary>What each of those processes uses, in the same order.</summary>
    public List<PartUse> Parts { get; init; } = [];

    /// <summary>Set once a window of the app hasn't reacted for about ten seconds.</summary>
    public DateTime? StuckSince { get; init; }

    /// <summary>The program file whose icon stands for the app. Null for parts of Windows without one.</summary>
    public string? Path { get; init; }

    /// <summary>Bytes read and written each second, whether or not a drive had to do the work.</summary>
    public double Files { get; init; }

    /// <summary>Bytes a second over the network, and on each drive by its letters. Null without the helper.</summary>
    public double? Down { get; init; }
    public double? Up { get; init; }
    public Dictionary<string, double>? OnDrives { get; init; }

    /// <summary>What it does on the drive picked in the window.</summary>
    [JsonIgnore]
    public double? OnPicked { get; set; }
}

/// <summary>A process number plus its start time, which together never repeat.</summary>
public sealed record ProcessRef(int Pid, long Created);

/// <summary>Totals at one moment: percentages, bytes a second for the network, and how busy each drive was.</summary>
public sealed record HistoryPoint(DateTime Time, double Cpu, double Gpu, double GpuMemory, double Memory)
{
    public double Video { get; init; }
    public double Down { get; init; }
    public double Up { get; init; }
    public Dictionary<int, double>? Drives { get; init; }

    public static HistoryPoint Of(Snapshot s) => new(s.Time, Math.Round(s.Cpu, 1), Math.Round(s.Gpu, 1),
        Math.Round(SpikeDetector.Percent(s, Metric.GpuMemory), 1), Math.Round(SpikeDetector.Percent(s, Metric.Memory), 1))
    {
        Video = Math.Round(s.GpuVideo, 1), Down = Math.Round(s.Network?.Down ?? 0), Up = Math.Round(s.Network?.Up ?? 0), Drives = s.Drives.ToDictionary(d => d.Disk, d => Math.Round(d.Busy, 1))
    };
}

/// <summary>One reading, as the monitor sends it to the window. Sizes are in bytes.</summary>
public sealed record Snapshot(
    DateTime Time, double Cpu, long MemoryUsed, long MemoryTotal, long MemoryNotTiedToApps,
    string? GpuName, double Gpu, long GpuMemoryUsed, long GpuMemoryTotal, double? GpuTemperature, List<AppUsage> Apps)
{
    /// <summary>Newest first, the ones happening now included.</summary>
    public List<Spike> Spikes { get; init; } = [];

    /// <summary>Apps using far more than they normally do, or steadily taking more memory.</summary>
    public List<Notice> Notices { get; init; } = [];

    /// <summary>The app in front, if it fills a whole screen, as games do. A maximized window doesn't count.</summary>
    [JsonIgnore]
    public string? FullScreen { get; init; }

    public List<DriveUse> Drives { get; init; } = [];
    public NetworkUse? Network { get; init; }

    /// <summary>The helper is running, so each app's network and drive use is known.</summary>
    public bool AppsMeasured { get; init; }

    /// <summary>The drive picked in the window.</summary>
    [JsonIgnore]
    public DriveUse? Picked { get; init; }

    /// <summary>How busy the part of the GPU for playing and recording video is. Not part of Gpu.</summary>
    public double GpuVideo { get; init; }

    /// <summary>In °C. Null without the helper.</summary>
    public double? CpuTemperature { get; init; }

    /// <summary>The last two minutes. Only in the first message after connecting.</summary>
    public List<HistoryPoint>? History { get; init; }

    /// <summary>Every spike of the last week, and when the monitor was running, oldest first. Only in the first message too.</summary>
    public List<Spike>? Week { get; init; }
    public List<Session>? Running { get; init; }
}

[JsonSerializable(typeof(Snapshot))]
[JsonSerializable(typeof(Dictionary<string, AppGroup>))]
[JsonSourceGenerationOptions(UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
public sealed partial class SnapshotJson : JsonSerializerContext;

/// <summary>Names shared by the monitor and everything that talks to it.</summary>
public static class MonitorNames
{
    public const string Pipe = "BetterTaskManager.Monitor";
    public const string Mutex = @"Local\BetterTaskManager.Monitor";
    public const string HelperPipe = "BetterTaskManager.Helper";
    public const string StopEvent = @"Local\BetterTaskManager.Monitor.Stop";
}
