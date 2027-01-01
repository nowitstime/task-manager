using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace TaskManager.Core
{
    public sealed class GpuAdapter
    {
        public string Luid;     // matches the "luid_0x..._0x..." part of counter names
        public string Name;
        public ulong DedicatedBytes;
        public double? TemperatureC;
        public string TemperatureNote;
    }

    /// <summary>Adapter names, memory size and temperature, from the graphics kernel.</summary>
    public static class GpuAdapters
    {
        public static List<GpuAdapter> Read()
        {
            var result = new List<GpuAdapter>();
            var args = new Native.KmtEnumAdapters2();
            int status = Native.D3DKMTEnumAdapters2(ref args);
            if (status != 0 || args.NumAdapters == 0) return result;

            int size = Marshal.SizeOf(typeof(Native.KmtAdapterInfo));
            args.Adapters = Marshal.AllocHGlobal(size * (int)args.NumAdapters);
            try
            {
                status = Native.D3DKMTEnumAdapters2(ref args);
                if (status != 0) return result;
                for (int i = 0; i < args.NumAdapters; i++)
                {
                    var info = (Native.KmtAdapterInfo)Marshal.PtrToStructure(
                        IntPtr.Add(args.Adapters, i * size), typeof(Native.KmtAdapterInfo));
                    try { result.Add(ReadOne(info)); }
                    finally { Native.D3DKMTCloseAdapter(ref info.Handle); }
                }
            }
            finally { Marshal.FreeHGlobal(args.Adapters); }
            return result;
        }

        private static GpuAdapter ReadOne(Native.KmtAdapterInfo info)
        {
            var adapter = new GpuAdapter
            {
                Luid = string.Format(CultureInfo.InvariantCulture, "0x{0:X8}_0x{1:X8}", info.LuidHigh, info.LuidLow),
                Name = "Unknown adapter"
            };

            // Four 260-character strings. The first is the adapter name.
            Query(info.Handle, Native.KmtAdapterRegistryInfo, 4 * 260 * 2, delegate(IntPtr data)
            {
                adapter.Name = Marshal.PtrToStringUni(data);
            });
            Query(info.Handle, Native.KmtSegmentSize, Marshal.SizeOf(typeof(Native.KmtSegmentSizeInfo)), delegate(IntPtr data)
            {
                adapter.DedicatedBytes = ((Native.KmtSegmentSizeInfo)Marshal.PtrToStructure(
                    data, typeof(Native.KmtSegmentSizeInfo))).DedicatedVideoMemory;
            });
            int status = Query(info.Handle, Native.KmtAdapterPerfData, Marshal.SizeOf(typeof(Native.KmtPerfData)), delegate(IntPtr data)
            {
                var perf = (Native.KmtPerfData)Marshal.PtrToStructure(data, typeof(Native.KmtPerfData));
                if (perf.Temperature > 0) adapter.TemperatureC = perf.Temperature / 10.0;
            });
            if (status != 0) adapter.TemperatureNote = "query failed, 0x" + status.ToString("X8");
            else if (adapter.TemperatureC == null) adapter.TemperatureNote = "driver reports none";
            return adapter;
        }

        private static int Query(uint handle, uint type, int size, Action<IntPtr> onSuccess)
        {
            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(data, i, 0);
                var args = new Native.KmtQueryAdapterInfo
                {
                    Handle = handle, Type = type, Data = data, DataSize = (uint)size
                };
                int status = Native.D3DKMTQueryAdapterInfo(ref args);
                if (status == 0) onSuccess(data);
                return status;
            }
            finally { Marshal.FreeHGlobal(data); }
        }
    }

    public sealed class GpuUsage
    {
        public double Percent;          // busiest engine, video left out
        public double VideoPercent;     // busiest video engine
        public string BusiestEngine = "none";
        public double UsedBytes;
        public Dictionary<int, double> PercentByPid = new Dictionary<int, double>();
        public Dictionary<int, Dictionary<string, double>> EnginesByPid = new Dictionary<int, Dictionary<string, double>>();
        public Dictionary<int, double> BytesByPid = new Dictionary<int, double>();
    }

    /// <summary>GPU use and memory per process, from Windows' own performance counters.</summary>
    public sealed class GpuCounters : IDisposable
    {
        private IntPtr _query;
        private readonly IntPtr _engine;
        private readonly IntPtr _processMemory;
        private readonly IntPtr _adapterMemory;

        public GpuCounters()
        {
            Check(Native.PdhOpenQuery(null, IntPtr.Zero, out _query), "open");
            Check(Native.PdhAddEnglishCounter(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _engine), "GPU Engine");
            // Not "Dedicated Usage", which Task Manager shows for each app: it can be far too high
            // (25 GB for dwm.exe on a 24 GB card). "Local Usage" adds up to the card's real total.
            Check(Native.PdhAddEnglishCounter(_query, @"\GPU Process Memory(*)\Local Usage", IntPtr.Zero, out _processMemory), "GPU Process Memory");
            Check(Native.PdhAddEnglishCounter(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _adapterMemory), "GPU Adapter Memory");
        }

        public void Collect()
        {
            Check(Native.PdhCollectQueryData(_query), "collect");
        }

        /// <summary>The engines that decode and encode video. They work beside the rest: while they are full,
        /// games and other apps still have the whole card, so they don't belong in the main number.</summary>
        public static bool IsVideo(string engine)
        {
            return engine.IndexOf("video", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public GpuUsage Read(string luid)
        {
            var usage = new GpuUsage();
            string marker = "luid_" + luid + "_";
            var byEngine = new Dictionary<string, double>();
            var byPidEngine = new Dictionary<int, Dictionary<string, double>>();

            // pid_1234_luid_0x00000000_0x0000ABCD_phys_0_eng_0_engtype_3D
            foreach (var item in Items(_engine))
            {
                int at = item.Key.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                int pid;
                if (at < 0 || !TryPid(item.Key, out pid)) continue;
                string engine = item.Key.Substring(at + marker.Length);
                Add(byEngine, engine, item.Value);
                Dictionary<string, double> mine;
                if (!byPidEngine.TryGetValue(pid, out mine)) byPidEngine[pid] = mine = new Dictionary<string, double>();
                Add(mine, engine, item.Value);
            }
            foreach (var engine in byEngine)
            {
                if (IsVideo(engine.Key))
                {
                    usage.VideoPercent = Math.Min(100, Math.Max(usage.VideoPercent, engine.Value));
                    continue;
                }
                if (engine.Value <= usage.Percent) continue;
                usage.Percent = engine.Value;
                usage.BusiestEngine = engine.Key;
            }
            usage.Percent = Math.Min(100, usage.Percent);
            usage.EnginesByPid = byPidEngine;
            foreach (var pid in byPidEngine)
            {
                double max = 0;
                foreach (var engine in pid.Value) if (!IsVideo(engine.Key)) max = Math.Max(max, engine.Value);
                usage.PercentByPid[pid.Key] = Math.Min(100, max);
            }

            foreach (var item in Items(_processMemory))
            {
                int pid;
                if (item.Key.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0 || !TryPid(item.Key, out pid)) continue;
                double sum;
                usage.BytesByPid.TryGetValue(pid, out sum);
                usage.BytesByPid[pid] = sum + item.Value;
            }
            foreach (var item in Items(_adapterMemory))
                if (item.Key.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) usage.UsedBytes += item.Value;
            return usage;
        }

        private static void Add(Dictionary<string, double> map, string key, double value)
        {
            double sum;
            map.TryGetValue(key, out sum);
            map[key] = sum + value;
        }

        private static bool TryPid(string instance, out int pid)
        {
            pid = 0;
            if (!instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return false;
            int end = instance.IndexOf('_', 4);
            return end > 0 && int.TryParse(instance.Substring(4, end - 4), out pid);
        }

        internal static List<KeyValuePair<string, double>> Items(IntPtr counter)
        {
            var result = new List<KeyValuePair<string, double>>();
            uint size = 0, count;
            uint format = Native.PdhFmtDouble | Native.PdhFmtNoCap100;
            uint status = Native.PdhGetFormattedCounterArray(counter, format, ref size, out count, IntPtr.Zero);
            if (status != Native.PdhMoreData) return result;
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                Check(Native.PdhGetFormattedCounterArray(counter, format, ref size, out count, buffer), "read");
                int itemSize = Marshal.SizeOf(typeof(Native.PdhItem));
                for (int i = 0; i < count; i++)
                {
                    var item = (Native.PdhItem)Marshal.PtrToStructure(IntPtr.Add(buffer, i * itemSize), typeof(Native.PdhItem));
                    if (item.Status > 1) continue; // 0 and 1 are the valid states
                    result.Add(new KeyValuePair<string, double>(Marshal.PtrToStringUni(item.Name), item.Value));
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return result;
        }

        internal static void Check(uint status, string what)
        {
            if (status != 0) throw new InvalidOperationException("Counters (" + what + ") failed: 0x" + status.ToString("X8"));
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) Native.PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }
}
