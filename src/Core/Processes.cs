using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TaskManager.Core
{
    public sealed class ProcessInfo
    {
        public int Pid;
        public int ParentPid;
        public int SessionId;
        public string Name;
        public long CreateTime;
        public long CpuTime;            // 100 ns units
        public long FileBytes;          // read and written since it started, from files, pipes and Windows' memory cache
        public long PrivateWorkingSet;  // the figure Task Manager shows as "Memory"
    }

    /// <summary>
    /// Lists every process in one call. No process is opened, so protected and
    /// Windows-owned processes are readable with normal rights too.
    /// </summary>
    public sealed class ProcessReader : IDisposable
    {
        private IntPtr _buffer;
        private int _size = 1 << 20;

        public ProcessReader()
        {
            _buffer = Marshal.AllocHGlobal(_size);
        }

        public List<ProcessInfo> Read()
        {
            while (true)
            {
                int needed;
                int status = Native.NtQuerySystemInformation(
                    Native.SystemProcessInformation, _buffer, _size, out needed);
                if (status == 0) break;
                if (status != Native.StatusInfoLengthMismatch)
                    throw new InvalidOperationException("Process list failed: 0x" + status.ToString("X8"));
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _size = Math.Max(needed, _size) + (256 << 10);
                _buffer = Marshal.AllocHGlobal(_size);
            }

            // Offsets are the 64-bit SYSTEM_PROCESS_INFORMATION layout.
            var list = new List<ProcessInfo>();
            IntPtr entry = _buffer;
            while (true)
            {
                int pid = (int)Marshal.ReadInt64(entry, 80);
                int nameBytes = (ushort)Marshal.ReadInt16(entry, 56);
                IntPtr namePtr = Marshal.ReadIntPtr(entry, 64);
                string name = namePtr == IntPtr.Zero
                    ? (pid == 0 ? "Idle" : "pid " + pid)
                    : Marshal.PtrToStringUni(namePtr, nameBytes / 2);

                list.Add(new ProcessInfo
                {
                    Pid = pid,
                    ParentPid = (int)Marshal.ReadInt64(entry, 88),
                    SessionId = Marshal.ReadInt32(entry, 100),
                    Name = name,
                    PrivateWorkingSet = Marshal.ReadInt64(entry, 8),
                    CreateTime = Marshal.ReadInt64(entry, 32),
                    CpuTime = Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48),
                    FileBytes = Marshal.ReadInt64(entry, 232) + Marshal.ReadInt64(entry, 240)
                });

                int next = Marshal.ReadInt32(entry, 0);
                if (next == 0) return list;
                entry = IntPtr.Add(entry, next);
            }
        }

        public void Dispose()
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }

    public static class SystemReader
    {
        /// <summary>Idle and total processor time since start, summed over all cores.</summary>
        public static void CpuTimes(out long idle, out long total)
        {
            long kernel, user;
            if (!Native.GetSystemTimes(out idle, out kernel, out user)) throw new Win32Exception();
            total = kernel + user; // kernel time already includes idle time
        }

        public static void Memory(out ulong used, out ulong total)
        {
            var status = new Native.MemoryStatusEx();
            status.Length = (uint)Marshal.SizeOf(typeof(Native.MemoryStatusEx));
            if (!Native.GlobalMemoryStatusEx(ref status)) throw new Win32Exception();
            total = status.TotalPhys;
            used = status.TotalPhys - status.AvailPhys;
        }
    }
}
