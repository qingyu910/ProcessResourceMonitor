using System.Runtime.InteropServices;

namespace ProcessResourceMonitor.Services;

internal static class ProcessMemoryInfo
{
    private const int ProcessQueryLimitedInformation = 0x1000;

    public static long GetPrivateWorkingSetBytes(int pid, long fallbackWorkingSetBytes)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            return fallbackWorkingSetBytes;

        try
        {
            var counters = new ProcessMemoryCountersEx2
            {
                cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>()
            };
            if (!GetProcessMemoryInfo(handle, ref counters, counters.cb))
                return fallbackWorkingSetBytes;

            // EX2 需要 Win10 22H2 / Win11 22H2 的 2023-09 更新，取不到时退回总工作集
            var bytes = counters.PrivateWorkingSetSize.ToUInt64();
            return bytes > 0 ? (long)bytes : fallbackWorkingSetBytes;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
        public UIntPtr PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCountersEx2 counters, uint size);
}
