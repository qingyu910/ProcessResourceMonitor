using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace ProcessResourceMonitor.Services;

public sealed record ProcessDetails(string? ExecutablePath, string? UserName, string Priority);

public static class ProcessDetailsProvider
{
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int TokenQuery = 0x0008;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, int desiredAccess, out IntPtr tokenHandle);

    public static Task<ProcessDetails> GetAsync(int pid)
        => Task.Run(() => Get(pid));

    /// <summary>获取进程可执行文件路径；权限不足时返回 null。</summary>
    public static string? GetExecutablePath(int pid) => GetPath(pid);

    private static ProcessDetails Get(int pid)
    {
        string? path = GetPath(pid);
        string? user = GetUser(pid);
        string priority = GetPriority(pid);
        return new ProcessDetails(path, user, priority);
    }

    private static string? GetPath(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle != IntPtr.Zero)
        {
            try
            {
                var buffer = new StringBuilder(1024);
                int size = buffer.Capacity;
                if (QueryFullProcessImageName(handle, 0, buffer, ref size))
                    return buffer.ToString(0, size);
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private static string? GetUser(int pid)
    {
        IntPtr processHandle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (processHandle == IntPtr.Zero) return null;

        try
        {
            if (!OpenProcessToken(processHandle, TokenQuery, out var token)) return null;
            try
            {
                using var identity = new WindowsIdentity(token);
                return identity.Name;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(processHandle);
        }
    }

    private static string GetPriority(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.PriorityClass switch
            {
                ProcessPriorityClass.Idle => "空闲",
                ProcessPriorityClass.BelowNormal => "低于正常",
                ProcessPriorityClass.Normal => "标准",
                ProcessPriorityClass.AboveNormal => "高于正常",
                ProcessPriorityClass.High => "高",
                ProcessPriorityClass.RealTime => "实时",
                _ => "—"
            };
        }
        catch
        {
            return "—";
        }
    }
}
