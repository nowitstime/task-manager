using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using TaskManager.Core;

namespace TaskManager.Helper;

/// <summary>
/// The optional helper: a Windows service for the readings that need administrator rights. Those are the CPU
/// temperature, which also needs the PawnIO driver, and how much each app uses the network and each drive.
/// It only sends these numbers. It accepts no requests, so other programs can't make it do anything.
///   Helper.exe --service SID   run by Windows; SID is the account allowed to listen
///   Helper.exe --console SID   the same without being a service, for checking
///   Helper.exe --once          print the readings and stop, for checking (as administrator)
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        switch (args)
        {
            case ["--service", var sid]:
                ServiceBase.Run(new Service(new SecurityIdentifier(sid)));
                return 0;
            case ["--console", var sid]:
                new Service(new SecurityIdentifier(sid)).Work().Wait();
                return 0;
            case ["--once"]:
                using (var sensor = new CpuSensor())
                {
                    sensor.Read(); // the first reading can be empty
                    Thread.Sleep(500);
                    double? c = sensor.Read();
                    Console.WriteLine(c == null ? "No CPU temperature could be read." : $"CPU temperature: {c:0.0} °C");
                }
                try
                {
                    using var uses = new UseReader();
                    Thread.Sleep(3000);
                    var use = uses.Take() ?? [];
                    Console.WriteLine($"Network and drive use was read for {use.Count} programs.");
                    return use.Count > 0 ? 0 : 1;
                }
                catch (Exception e) { Console.WriteLine("Network and drive use could not be read: " + e.Message); return 1; }
            default: return 2;
        }
    }
}

internal sealed class CpuSensor : IDisposable
{
    // The overall temperature on AMD, then on Intel.
    private static readonly string[] Preferred = ["Core (Tctl/Tdie)", "Core (Tdie)", "Core (Tctl)", "CPU Package"];
    private readonly Computer _computer = new() { IsCpuEnabled = true };

    public CpuSensor() => _computer.Open();

    public double? Read()
    {
        var found = new List<(string Name, double Value)>();
        foreach (var part in _computer.Hardware.Where(h => h.HardwareType == HardwareType.Cpu))
        {
            part.Update();
            found.AddRange(part.Sensors.Where(s => s.SensorType == SensorType.Temperature && s.Value is > 0 and < 130)
                .Select(s => (s.Name, (double)s.Value!)));
        }
        if (found.Count == 0) return null;
        foreach (string name in Preferred)
            if (found.FirstOrDefault(f => f.Name == name) is { Name: not null } best) return best.Value;
        return found.Where(f => !f.Name.Contains("Distance")).Select(f => (double?)f.Value).Max();
    }

    public void Dispose() => _computer.Close();
}

internal sealed class Service : ServiceBase
{
    private readonly SecurityIdentifier _listener;
    private readonly CancellationTokenSource _stop = new();
    private Task? _work;

    public Service(SecurityIdentifier listener)
    {
        _listener = listener;
        ServiceName = "BetterTaskManagerHelper";
        CanShutdown = true;
    }

    protected override void OnStart(string[] args) => _work = Task.Run(Work);
    protected override void OnShutdown() => OnStop();

    protected override void OnStop()
    {
        _stop.Cancel();
        _work?.Wait(5000);
    }

    // One listener at a time, and no sensor reading while nobody listens.
    internal async Task Work()
    {
        var access = new PipeSecurity();
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        access.AddAccessRule(new PipeAccessRule(_listener, PipeAccessRights.Read | PipeAccessRights.Synchronize, AccessControlType.Allow));
        CpuSensor? sensor = null;
        UseReader? uses = null;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var pipe = NamedPipeServerStreamAcl.Create("BetterTaskManager.Helper", PipeDirection.Out, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, access);
                    await pipe.WaitForConnectionAsync(_stop.Token);
                    sensor ??= new CpuSensor();
                    try { uses = new UseReader(); }
                    catch (Exception) { uses = null; } // the temperature still works
                    while (true)
                    {
                        await Task.Delay(2000, _stop.Token);
                        var use = uses?.Take();
                        var reading = new HelperReading(sensor.Read(), use != null, use ?? []);
                        await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(reading, HelperJson.Default.HelperReading), _stop.Token);
                        await pipe.WriteAsync("\n"u8.ToArray(), _stop.Token);
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception) when (Free(ref uses)) { await Task.Delay(1000, CancellationToken.None); } // the listener left, or the sensor failed once
            }
        }
        finally { Free(ref uses); sensor?.Dispose(); }
    }

    // Nothing is measured while nobody listens.
    private static bool Free(ref UseReader? uses)
    {
        uses?.Dispose();
        uses = null;
        return true;
    }
}
