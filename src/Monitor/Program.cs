using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using TaskManager.Core;

namespace TaskManager.Monitor;

/// <summary>
/// The background monitor. No window. Runs until told to stop.
///   Monitor.exe                    start
///   Monitor.exe --stop             stop the one that is running
///   Monitor.exe --startup on|off   start at sign-in, for this account only
/// </summary>
internal static class Program
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "BetterTaskManager";

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterTaskManager");

    private sealed record Reading(byte[] Json, Lazy<byte[]> WithHistory);

    private static volatile Reading? _latest;
    private static int _clients;
    private static readonly AutoResetEvent ClientArrived = new(false);

    private static int Main(string[] args)
    {
        switch (args)
        {
            case []: return Run();
            case ["--stop"]:
                if (EventWaitHandle.TryOpenExisting(MonitorNames.StopEvent, out var running)) running.Set();
                return 0;
            case ["--startup", "on"]:
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
                return 0;
            case ["--startup", "off"]:
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) key.DeleteValue(RunName, throwOnMissingValue: false);
                return 0;
            default: return 2;
        }
    }

    private static int Run()
    {
        using var mutex = new Mutex(true, MonitorNames.Mutex, out bool first);
        if (!first) return 0;
        // Still answer when other programs keep every core busy, which is when this app is needed most.
        try { using var me = System.Diagnostics.Process.GetCurrentProcess(); me.PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal; }
        catch (System.ComponentModel.Win32Exception) { }
        using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, MonitorNames.StopEvent);
        try
        {
            using var cancel = new CancellationTokenSource();
            _ = Task.Run(() => Serve(cancel.Token));
            using var sampler = new Sampler();
            using var store = OpenStore();
            var habits = new Habits();
            try { habits.Load(store?.LoadHabits() ?? []); }
            catch (SqliteException e) { Log(e); }
            var habitsSaved = DateTime.UtcNow;
            void SaveHabits()
            {
                habitsSaved = DateTime.UtcNow;
                try { store?.Save(habits.TakeChanges()); }
                catch (SqliteException e) { Log(e); }
            }
            _ = Task.Run(() => HelperClient.Run(cancel.Token));
            var detector = new SpikeDetector { IsUsual = habits.IsUsual };
            var watch = new ActivityWatch { NormalHigh = (app, m) => habits.Normal(app, m)?.High };
            var history = new List<HistoryPoint>();
            var spikes = store?.Since(SpikeLines.FirstDay(DateTime.Now)) ?? [];
            var running = store?.Sessions(SpikeLines.FirstDay(DateTime.Now)) ?? [];
            DateTime runningSaved = default;
            void SaveRunning()
            {
                if (running.Count == 0) return;
                runningSaved = running[^1].End;
                try { store?.Save(running[^1]); }
                catch (SqliteException e) { Log(e); }
            }
            void SaveSpike(Spike spike)
            {
                try { store?.Save(spike); }
                catch (SqliteException e) { Log(e); }
            }
            var wake = new WaitHandle[] { stop, ClientArrived };
            int failures = 0;
            long previous = Environment.TickCount64;
            while (true)
            {
                // Every second while something is watching, otherwise every two. A new watcher shortens
                // the wait but never restarts it, or opening the window repeatedly would stop the readings.
                long due = previous + (Volatile.Read(ref _clients) > 0 ? 1000 : 2000);
                int signal = WaitHandle.WaitAny(wake, (int)Math.Max(0, due - Environment.TickCount64));
                if (signal == 0)
                {
                    cancel.Cancel();
                    SaveHabits();
                    SaveRunning();
                    foreach (var x in spikes.Where(x => x.Active)) SaveSpike(x with { Active = false, End = DateTime.Now });
                    return 0;
                }
                if (signal == 1) continue;
                previous = Environment.TickCount64;
                try
                {
                    sampler.Corrections = ReadCorrections();
                    var (now, activity) = watch.Add(HelperClient.AddTo(sampler.Read()));
                    foreach (var spike in detector.Add(now).Concat(activity))
                    {
                        spikes.RemoveAll(s => s.Metric == spike.Metric && s.Start == spike.Start);
                        spikes.Insert(0, spike);
                        SaveSpike(spike);
                    }
                    if (Session.Extend(running, now.Time) || (now.Time - runningSaved).TotalMinutes >= 5) SaveRunning();
                    // The network as a whole is learned like an app, for when single apps can't be measured.
                    habits.Add(now.Network is not { } net ? now : now with
                    {
                        Apps = [.. now.Apps, new AppUsage(ActivityWatch.Everything, AppGroup.Windows, 0, 0, 0, 0, 0) { Down = net.Down, Up = net.Up }]
                    });
                    if ((DateTime.UtcNow - habitsSaved).TotalMinutes >= 10) SaveHabits();
                    var week = SpikeLines.FirstDay(now.Time);
                    spikes = spikes.Where(s => s.Active || (s.End ?? s.Start) >= week).OrderByDescending(s => s.Start).Take(2000).ToList();
                    running.RemoveAll(r => r.End < week);
                    history.Add(HistoryPoint.Of(now));
                    history.RemoveAll(h => (now.Time - h.Time).TotalSeconds is > 120 or < 0);

                    now = now with { Spikes = spikes.Where((s, i) => i < 40 || s.Active).ToList(), Notices = habits.Notices, CpuTemperature = HelperClient.CpuTemperature };
                    // The longer one is only for a window that has just opened. It is made from copies, on that window's thread.
                    var full = now with { History = [.. history], Week = [.. spikes], Running = [.. running] };
                    _latest = new Reading(JsonSerializer.SerializeToUtf8Bytes(now, SnapshotJson.Default.Snapshot),
                        new(() => JsonSerializer.SerializeToUtf8Bytes(full, SnapshotJson.Default.Snapshot)));
                    failures = 0;
                    Tidy.Up();
                }
                catch (Exception e)
                {
                    // One bad reading (such as a graphics driver restart) should not end the monitor.
                    if (failures++ == 0) Log(e);
                    if (failures > 30) return 1;
                }
            }
        }
        catch (Exception e)
        {
            Log(e);
            return 1;
        }
    }

    // Without its database the monitor still works; it only forgets spikes when it restarts.
    private static SpikeStore? OpenStore()
    {
        try { return new SpikeStore(Folder); }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { Log(e); return null; }
    }

    private static async Task Serve(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                // CurrentUserOnly: other accounts on the PC can't connect.
                pipe = new NamedPipeServerStream(MonitorNames.Pipe, PipeDirection.Out,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancel);
                _ = Send(pipe, cancel);
            }
            catch (OperationCanceledException) { pipe?.Dispose(); return; }
            catch (Exception e)
            {
                pipe?.Dispose();
                Log(e);
                try { await Task.Delay(500, cancel); } catch (OperationCanceledException) { return; }
            }
        }
    }

    // Sends the latest reading at once, then each new one, as one line of JSON each.
    private static async Task Send(NamedPipeServerStream pipe, CancellationToken cancel)
    {
        Interlocked.Increment(ref _clients);
        ClientArrived.Set();
        try
        {
            Reading? sent = null;
            while (true)
            {
                var latest = _latest;
                if (latest != null && latest != sent)
                {
                    await pipe.WriteAsync(sent == null ? latest.WithHistory.Value : latest.Json, cancel);
                    await pipe.WriteAsync("\n"u8.ToArray(), cancel);
                    sent = latest;
                }
                await Task.Delay(100, cancel);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { } // the viewer closed
        finally
        {
            Interlocked.Decrement(ref _clients);
            pipe.Dispose();
        }
    }

    private static DateTime _correctionsTime;
    private static Dictionary<string, AppGroup>? _corrections;

    // corrections.json: { "Discord": "YourApps" }. The window will write this later.
    private static Dictionary<string, AppGroup>? ReadCorrections()
    {
        string path = Path.Combine(Folder, "corrections.json");
        var time = File.GetLastWriteTimeUtc(path);
        if (time == _correctionsTime) return _corrections;
        _correctionsTime = time;
        try
        {
            _corrections = File.Exists(path)
                ? JsonSerializer.Deserialize(File.ReadAllBytes(path), SnapshotJson.Default.DictionaryStringAppGroup)
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException) { Log(e); }
        return _corrections;
    }

    private static void Log(Exception e)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, "monitor.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {e}\n", Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
