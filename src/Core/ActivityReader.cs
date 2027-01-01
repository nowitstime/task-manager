#nullable enable
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TaskManager.Core;

/// <summary>One physical drive. Rates are bytes a second.</summary>
public sealed record DriveUse(int Disk, string Letters, string Kind, double Busy, double Rate, double WaitMs, long Free)
{
    /// <summary>The app that is probably behind most of it, when only totals can be read.</summary>
    public string? Likely { get; init; }

    /// <summary>Requests have been slow for a while, so other apps are being held up.</summary>
    public bool Slow { get; init; }

    /// <summary>"Drive C", or "Disk 2" for one without a letter.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Name => Letters == "" ? $"Disk {Disk}" : "Drive " + Letters;
}

public enum NetworkState { Working, Disconnected, NoInternet, NoAnswer }

/// <summary>All real network adapters together, without virtual ones that would count the same data twice. Rates are bytes a second.</summary>
/// <param name="Adapter">"Ethernet" or "Wi-Fi", or null when nothing is connected.</param>
/// <param name="Limited">Windows says the connection doesn't reach the internet.</param>
/// <param name="Received">Bytes sent to this PC alone since the last reading, without what goes to everyone on the network.</param>
public sealed record NetworkUse(string? Adapter, double Down, double Up, bool Limited, long Received, long Sent)
{
    public NetworkState State { get; init; }
    public DateTime Since { get; init; }
}

/// <summary>Drive and network totals. None of it needs administrator rights.</summary>
public sealed class ActivityReader : IDisposable
{
    private IntPtr _query;
    private readonly IntPtr _idle, _rate, _wait;
    private readonly Dictionary<int, (string Kind, long Free, DateTime Checked)> _facts = new();
    private readonly Dictionary<int, DateTime> _active = new();
    private Dictionary<ulong, (long In, long Out, long InOwn, long OutOwn)> _before = new();
    private long _readAt;

    public ActivityReader()
    {
        GpuCounters.Check(Native.PdhOpenQuery(null!, IntPtr.Zero, out _query), "open");
        GpuCounters.Check(Native.PdhAddEnglishCounter(_query, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out _idle), "drives");
        GpuCounters.Check(Native.PdhAddEnglishCounter(_query, @"\PhysicalDisk(*)\Disk Bytes/sec", IntPtr.Zero, out _rate), "drives");
        GpuCounters.Check(Native.PdhAddEnglishCounter(_query, @"\PhysicalDisk(*)\Avg. Disk sec/Transfer", IntPtr.Zero, out _wait), "drives");
        Native.PdhCollectQueryData(_query);
        Network();
    }

    public List<DriveUse> Drives()
    {
        var result = new List<DriveUse>();
        if (Native.PdhCollectQueryData(_query) != 0) return result;
        var rates = GpuCounters.Items(_rate).ToDictionary(x => x.Key, x => x.Value);
        var waits = GpuCounters.Items(_wait).ToDictionary(x => x.Key, x => x.Value);
        foreach (var (name, idle) in GpuCounters.Items(_idle))
        {
            // "3 C:", "0 C: D:", or "2" for a drive without a letter
            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !int.TryParse(parts[0], out int disk)) continue;
            var letters = parts.Skip(1).Where(p => p.Length == 2 && p[1] == ':').Select(p => p[..1]).ToList();
            double rate = rates.GetValueOrDefault(name);
            if (letters.Count == 0)
            {
                // Only listed while something uses it, and for a minute after.
                if (rate >= 1 << 20) _active[disk] = DateTime.UtcNow;
                if (!_active.TryGetValue(disk, out var last) || (DateTime.UtcNow - last).TotalSeconds > 60) continue;
            }
            if (!_facts.TryGetValue(disk, out var facts) || (DateTime.UtcNow - facts.Checked).TotalSeconds > 15)
                _facts[disk] = facts = (facts.Kind ?? Kind(disk), letters.Sum(FreeSpace), DateTime.UtcNow);
            result.Add(new DriveUse(disk, string.Join(", ", letters), facts.Kind, Math.Clamp(100 - idle, 0, 100), rate, waits.GetValueOrDefault(name) * 1000, facts.Free));
        }
        return result.OrderBy(d => d.Letters == "").ThenBy(d => d.Letters).ThenBy(d => d.Disk).ToList();
    }

    private static long FreeSpace(string letter)
    {
        try { return new DriveInfo(letter).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    // Asks whether the drive has to move a head to reach data, which only hard disks do.
    private static string Kind(int disk)
    {
        using var handle = Native.CreateFile(@"\\.\PhysicalDrive" + disk, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid) return "";
        byte[] question = [7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], answer = new byte[12];
        return Native.DeviceIoControl(handle, 0x2D1400, question, question.Length, answer, answer.Length, out int size, IntPtr.Zero) && size >= 9
            ? answer[8] != 0 ? "Hard disk" : "SSD" : "";
    }

    /// <summary>Null on a PC without a network adapter.</summary>
    public NetworkUse? Network()
    {
        if (Native.GetIfTable2(out IntPtr table) != 0) return null;
        var now = new Dictionary<ulong, (long In, long Out, long InOwn, long OutOwn)>();
        long down = 0, up = 0, received = 0, sent = 0, most = -1;
        string? adapter = null;
        bool any = false;
        try
        {
            // Offsets are the 64-bit MIB_IF_ROW2 layout.
            for (int i = 0; i < Marshal.ReadInt32(table); i++)
            {
                IntPtr row = table + 8 + i * 1352;
                int type = Marshal.ReadInt32(row, 1128);
                const int Hardware = 1, Filter = 2, Connector = 4;
                if ((Marshal.ReadByte(row, 1152) & (Hardware | Filter | Connector)) != (Hardware | Connector)) continue;
                if (type is not (6 or 71 or 243 or 244)) continue; // Ethernet, Wi-Fi, mobile
                any = true;
                if (Marshal.ReadInt32(row, 1156) != 1) continue; // not connected
                ulong id = (ulong)Marshal.ReadInt64(row);
                var c = now[id] = (Marshal.ReadInt64(row, 1208), Marshal.ReadInt64(row, 1280), Marshal.ReadInt64(row, 1256), Marshal.ReadInt64(row, 1320));
                if (c.In > most) (most, adapter) = (c.In, type switch { 6 => "Ethernet", 71 => "Wi-Fi", _ => "Mobile data" });
                if (!_before.TryGetValue(id, out var old)) continue;
                down += Math.Max(0, c.In - old.In);
                up += Math.Max(0, c.Out - old.Out);
                received += Math.Max(0, c.InOwn - old.InOwn);
                sent += Math.Max(0, c.OutOwn - old.OutOwn);
            }
        }
        finally { Native.FreeMibTable(table); }
        long time = Environment.TickCount64;
        double seconds = Math.Max(0.1, (time - _readAt) / 1000.0);
        (_before, _readAt) = (now, time);
        if (!any) return null;
        // 1 is no connection and 2 is the local network only. Anything Windows isn't sure of counts as fine.
        bool limited = Native.GetNetworkConnectivityHint(out var hint) == 0 && hint.Level is 1 or 2;
        return new NetworkUse(adapter, down / seconds, up / seconds, limited, received, sent);
    }

    public static bool AirplaneMode()
    {
        try { return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState", "", 0) is 1; }
        catch (Exception e) when (e is IOException or System.Security.SecurityException) { return false; }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) Native.PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }
}
