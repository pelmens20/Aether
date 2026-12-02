using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Aether.Services;

/// <summary>Reads parent PID relationships from one Toolhelp process snapshot.</summary>
internal static class WindowsProcessTreeSnapshot
{
    private const uint SnapshotAllProcesses = 0x00000002;
    private static readonly IntPtr InvalidHandle = new(-1);

    public static IReadOnlyDictionary<int, int> CaptureParentProcessIds()
    {
        if (!OperatingSystem.IsWindows()) return new Dictionary<int, int>();

        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(SnapshotAllProcesses, 0);
        if (snapshot == InvalidHandle)
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, "Could not capture the Windows process tree.");
        }

        try
        {
            var entry = new ProcessEntry32
            {
                Size = (uint)Marshal.SizeOf<ProcessEntry32>(),
                ExecutableFile = string.Empty
            };
            if (!Process32First(snapshot, ref entry))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == 18) return parents; // ERROR_NO_MORE_FILES
                throw new Win32Exception(error, "Could not read the first Windows process entry.");
            }

            do
            {
                var processId = unchecked((int)entry.ProcessId);
                var parentProcessId = unchecked((int)entry.ParentProcessId);
                if (processId > 0 && parentProcessId > 0)
                    parents[processId] = parentProcessId;

                entry.Size = (uint)Marshal.SizeOf<ProcessEntry32>();
            }
            while (Process32Next(snapshot, ref entry));

            var lastError = Marshal.GetLastWin32Error();
            if (lastError != 18 && lastError != 0)
                throw new Win32Exception(lastError, "The Windows process snapshot ended unexpectedly.");

            return parents;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExecutableFile;
    }
}
