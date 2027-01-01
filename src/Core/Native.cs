using System;
using System.Runtime.InteropServices;

namespace TaskManager.Core
{
    /// <summary>Windows calls used for the readings. None of them need administrator rights.</summary>
    public static class Native
    {
        public const int SystemProcessInformation = 5;
        public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

        [DllImport("ntdll.dll")]
        public static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returned);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

        // Performance counters (PDH)

        public const uint PdhFmtDouble = 0x00000200;
        public const uint PdhFmtNoCap100 = 0x00008000;
        public const uint PdhMoreData = 0x800007D2;

        [StructLayout(LayoutKind.Sequential)]
        public struct PdhItem
        {
            public IntPtr Name;
            public uint Status;
            public double Value;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhOpenQuery(string source, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        public static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhGetFormattedCounterArray(
            IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

        [DllImport("pdh.dll")]
        public static extern uint PdhCloseQuery(IntPtr query);

        // Drives and network

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
            string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code,
            byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

        [DllImport("iphlpapi.dll")]
        public static extern int GetIfTable2(out IntPtr table);

        [DllImport("iphlpapi.dll")]
        public static extern void FreeMibTable(IntPtr table);

        [StructLayout(LayoutKind.Sequential)]
        public struct ConnectivityHint
        {
            public int Level, Cost;
            public byte ApproachingLimit, OverLimit, Roaming;
        }

        [DllImport("iphlpapi.dll")]
        public static extern int GetNetworkConnectivityHint(out ConnectivityHint hint);

        // Graphics kernel (D3DKMT)

        public const uint KmtSegmentSize = 3;
        public const uint KmtAdapterRegistryInfo = 8;
        public const uint KmtAdapterPerfData = 62;

        [StructLayout(LayoutKind.Sequential)]
        public struct KmtAdapterInfo
        {
            public uint Handle;
            public uint LuidLow;
            public int LuidHigh;
            public uint NumSources;
            public int PresentMoveRegionsPreferred;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KmtEnumAdapters2
        {
            public uint NumAdapters;
            public IntPtr Adapters;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KmtQueryAdapterInfo
        {
            public uint Handle;
            public uint Type;
            public IntPtr Data;
            public uint DataSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KmtSegmentSizeInfo
        {
            public ulong DedicatedVideoMemory;
            public ulong DedicatedSystemMemory;
            public ulong SharedSystemMemory;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KmtPerfData
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency;
            public ulong MaxMemoryFrequency;
            public ulong MaxMemoryFrequencyOC;
            public ulong MemoryBandwidth;
            public ulong PcieBandwidth;
            public uint FanRpm;
            public uint Power;          // tenths of a percent
            public uint Temperature;    // tenths of a degree Celsius
            public byte PowerStateOverride;
        }

        [DllImport("gdi32.dll")]
        public static extern int D3DKMTEnumAdapters2(ref KmtEnumAdapters2 args);

        [DllImport("gdi32.dll")]
        public static extern int D3DKMTQueryAdapterInfo(ref KmtQueryAdapterInfo args);

        [DllImport("gdi32.dll")]
        public static extern int D3DKMTCloseAdapter(ref uint handle);
    }
}
