using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using TaskManager.Core;

namespace TaskManager.Helper;

/// <summary>Adds up how much each process uses the network and each drive, from Windows' own event stream. Only sizes are read.</summary>
internal sealed class UseReader : IDisposable
{
    private readonly TraceEventSession _session;
    private readonly Dictionary<int, Use> _uses = new();
    private readonly Thread _thread;
    private long _since = Environment.TickCount64;
    private volatile bool _stopped;

    private sealed class Use { public long Down, Up; public readonly Dictionary<int, long> Disks = new(); }

    public UseReader()
    {
        // Our own session name, so that other programs' tracing is left alone.
        _session = new TraceEventSession("BetterTaskManagerUse") { StopOnDispose = true };
        // Processes and threads are needed to know whose a drive request is.
        _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.DiskIO
            | KernelTraceEventParser.Keywords.Process | KernelTraceEventParser.Keywords.Thread);
        var k = _session.Source.Kernel;
        k.TcpIpRecv += e => Net(e.ProcessID, e.size, 0);
        k.TcpIpRecvIPV6 += e => Net(e.ProcessID, e.size, 0);
        k.UdpIpRecv += e => Net(e.ProcessID, e.size, 0);
        k.UdpIpRecvIPV6 += e => Net(e.ProcessID, e.size, 0);
        k.TcpIpSend += e => Net(e.ProcessID, 0, e.size);
        k.TcpIpSendIPV6 += e => Net(e.ProcessID, 0, e.size);
        k.UdpIpSend += e => Net(e.ProcessID, 0, e.size);
        k.UdpIpSendIPV6 += e => Net(e.ProcessID, 0, e.size);
        k.DiskIORead += e => Disk(e.ProcessID, e.DiskNumber, e.TransferSize);
        k.DiskIOWrite += e => Disk(e.ProcessID, e.DiskNumber, e.TransferSize);
        _thread = new Thread(() => { try { _session.Source.Process(); } catch (Exception) { } _stopped = true; }) { IsBackground = true };
        _thread.Start();
    }

    private Use Of(int pid) => _uses.TryGetValue(pid, out var u) ? u : _uses[pid] = new Use();

    private void Net(int pid, int down, int up)
    {
        lock (_uses) { var u = Of(pid); u.Down += down; u.Up += up; }
    }

    private void Disk(int pid, int disk, int bytes)
    {
        lock (_uses) { var u = Of(pid); u.Disks[disk] = u.Disks.GetValueOrDefault(disk) + bytes; }
    }

    /// <summary>Bytes a second since the last call, or null if Windows has ended the stream.</summary>
    public List<ProcessActivity>? Take()
    {
        if (_stopped) return null;
        lock (_uses)
        {
            long now = Environment.TickCount64;
            double seconds = Math.Max(0.1, (now - _since) / 1000.0);
            _since = now;
            var result = _uses.Select(u => new ProcessActivity(u.Key, Math.Round(u.Value.Down / seconds), Math.Round(u.Value.Up / seconds),
                u.Value.Disks.Count == 0 ? null : u.Value.Disks.ToDictionary(d => d.Key, d => Math.Round(d.Value / seconds)))).ToList();
            _uses.Clear();
            return result;
        }
    }

    public void Dispose()
    {
        _session.Dispose();
        _thread.Join(2000);
    }
}
