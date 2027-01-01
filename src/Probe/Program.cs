using System;
using TaskManager.Core;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.Threading;

namespace TaskManager.Probe
{
    /// <summary>
    /// Stage 1: prints CPU, memory, GPU, GPU memory and GPU temperature.
    /// Usage: Probe.exe [number of readings, 0 = until Ctrl+C] [milliseconds between readings]
    /// </summary>
    internal static class Program
    {
        private const double GB = 1024.0 * 1024 * 1024;

        private sealed class AppRow
        {
            public string Name;
            public double Cpu, Memory, Gpu, GpuMemory;
        }

        private static int Main(string[] args)
        {
            if (!Environment.Is64BitProcess)
            {
                Console.Error.WriteLine("Build this as 64-bit.");
                return 1;
            }
            int count = 0, interval = 1000;
            if ((args.Length > 0 && (!int.TryParse(args[0], out count) || count < 0)) ||
                (args.Length > 1 && (!int.TryParse(args[1], out interval) || interval < 100)))
            {
                Console.Error.WriteLine("Usage: Probe.exe [readings, 0 = until Ctrl+C] [milliseconds between, at least 100]");
                return 2;
            }

            bool admin;
            using (var identity = WindowsIdentity.GetCurrent())
                admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            Console.WriteLine("Rights: " + (admin ? "ADMINISTRATOR (run without to test properly)" : "normal"));

            // Use the card with the most memory of its own; skip software adapters.
            GpuAdapter gpu = GpuAdapters.Read().OrderByDescending(a => a.DedicatedBytes).FirstOrDefault();

            using (var processes = new ProcessReader())
            using (var counters = new GpuCounters())
            {
                long idle0, total0;
                SystemReader.CpuTimes(out idle0, out total0);
                var before = processes.Read().ToDictionary(p => p.Pid);
                counters.Collect();

                for (int n = 0; count == 0 || n < count; n++)
                {
                    Thread.Sleep(interval);
                    var cost = Stopwatch.StartNew();

                    long idle1, total1;
                    SystemReader.CpuTimes(out idle1, out total1);
                    var now = processes.Read();
                    counters.Collect();
                    GpuUsage usage = gpu == null ? new GpuUsage() : counters.Read(gpu.Luid);
                    if (gpu != null)
                        gpu = GpuAdapters.Read().FirstOrDefault(a => a.Luid == gpu.Luid) ?? gpu;
                    ulong used, installed;
                    SystemReader.Memory(out used, out installed);

                    double span = Math.Max(1, total1 - total0); // all cores together
                    double cpu = 100.0 * (span - (idle1 - idle0)) / span;
                    var apps = Group(now, before, usage, span);
                    cost.Stop();

                    Print(cpu, used, installed, gpu, usage, apps, now, cost.ElapsedMilliseconds);
                    idle0 = idle1;
                    total0 = total1;
                    before = now.ToDictionary(p => p.Pid);
                }
            }
            return 0;
        }

        // Groups by program name only. Proper app grouping is stage 2.
        private static List<AppRow> Group(List<ProcessInfo> now, Dictionary<int, ProcessInfo> before, GpuUsage usage, double span)
        {
            var apps = new Dictionary<string, AppRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in now)
            {
                if (p.Pid == 0) continue;
                AppRow row;
                if (!apps.TryGetValue(p.Name, out row)) apps[p.Name] = row = new AppRow { Name = p.Name };

                // A reused process number has a different start time; a new process counts from zero.
                ProcessInfo old;
                long start = before.TryGetValue(p.Pid, out old) && old.CreateTime == p.CreateTime ? old.CpuTime : 0;
                row.Cpu += 100.0 * (p.CpuTime - start) / span;
                row.Memory += p.PrivateWorkingSet;

                double value;
                if (usage.PercentByPid.TryGetValue(p.Pid, out value)) row.Gpu += value;
                if (usage.BytesByPid.TryGetValue(p.Pid, out value)) row.GpuMemory += value;
            }
            return apps.Values.ToList();
        }

        private static void Print(double cpu, ulong used, ulong installed, GpuAdapter gpu, GpuUsage usage,
            List<AppRow> apps, List<ProcessInfo> processes, long costMs)
        {
            Console.WriteLine();
            Console.WriteLine("{0:HH:mm:ss}  {1} processes, read in {2} ms", DateTime.Now, processes.Count - 1, costMs);
            Console.WriteLine("CPU         {0,6:0.0} %", cpu);
            Top(apps, a => a.Cpu, v => v.ToString("0.0") + " %");
            Console.WriteLine("Memory      {0,6:0.0} GB of {1:0.0}", used / GB, installed / GB);
            Top(apps, a => a.Memory, v => (v / GB).ToString("0.00") + " GB");
            if (gpu == null)
            {
                Console.WriteLine("GPU         not available");
                return;
            }
            Console.WriteLine("GPU         {0,6:0.0} %   {1}   busiest: {2}", usage.Percent, gpu.Name, usage.BusiestEngine);
            Top(apps, a => a.Gpu, v => v.ToString("0.0") + " %");
            Console.WriteLine("GPU memory  {0,6:0.0} GB of {1:0.0}", usage.UsedBytes / GB, gpu.DedicatedBytes / GB);
            Top(apps, a => a.GpuMemory, v => (v / GB).ToString("0.00") + " GB");
            Console.WriteLine("GPU temp    " + (gpu.TemperatureC.HasValue
                ? string.Format("{0,6:0.0} °C", gpu.TemperatureC.Value)
                : "not available (" + gpu.TemperatureNote + ")"));
        }

        private static void Top(List<AppRow> apps, Func<AppRow, double> by, Func<double, string> show)
        {
            foreach (var app in apps.Where(a => by(a) > 0).OrderByDescending(by).Take(3))
                Console.WriteLine("              {0,-32} {1,10}", app.Name, show(by(app)));
        }
    }
}
