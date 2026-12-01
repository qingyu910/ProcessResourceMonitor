using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ProcessResourceMonitor.Core.Models;

namespace ProcessResourceMonitor.Core.Sampling;

/// <summary>
/// 一次性探测静态机器信息：CPU 型号/核心数、物理内存、GPU 适配器、系统盘容量。
/// 任何一项探测失败都只返回降级值，不影响实时采样。
/// </summary>
public static class MachineProbe
{
    public static MachineInfo Probe()
    {
        var cpuName = ProbeCpuName();
        var logical = Math.Max(1, Environment.ProcessorCount);
        var totalMem = ProbeTotalMemory();
        var osName = ProbeOsName();
        var gpus = ProbeGpus();
        return new MachineInfo(cpuName, logical, totalMem, osName, gpus);
    }

    public static double ProbeBaseGhz()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("~MHz") is int mhz && mhz > 0)
                return mhz / 1000.0;
        }
        catch
        {
        }
        return 0;
    }

    private static string ProbeCpuName()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name FROM Win32_Processor");
            using var results = searcher.Get();
            foreach (ManagementObject mo in results)
            {
                var name = mo["Name"] as string;
                if (!string.IsNullOrWhiteSpace(name))
                    return name.Trim();
            }
        }
        catch
        {
        }
        return "未知 CPU";
    }

    private static string ProbeOsName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var product = key?.GetValue("ProductName") as string;
            var display = key?.GetValue("DisplayVersion") as string;
            var build = key?.GetValue("CurrentBuild") as string;
            if (string.IsNullOrWhiteSpace(product)) return "Windows";
            // Win11 的 ProductName 仍是 "Windows 10 ..."，按 build 修正
            if (int.TryParse(build, out var b) && b >= 22000)
                product = product.Replace("Windows 10", "Windows 11");
            return string.IsNullOrWhiteSpace(display) ? product : $"{product} {display}";
        }
        catch
        {
            return "Windows";
        }
    }

    private static ulong ProbeTotalMemory()
    {
        try
        {
            var status = new MemoryStatusEx();
            if (GlobalMemoryStatusEx(status))
                return status.TotalPhys;
        }
        catch
        {
        }
        return 0;
    }    private static List<GpuInfo> ProbeGpus()
    {
        var list = new List<GpuInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, AdapterRAM, DeviceID, PNPDeviceID FROM Win32_VideoController");
            using var results = searcher.Get();
            int index = 0;
            foreach (ManagementObject mo in results)
            {
                var name = (mo["Name"] as string)?.Trim() ?? "GPU";
                if (IsVirtualAdapter(name)) continue;

                ulong ram = 0;
                try
                {
                    if (mo["AdapterRAM"] is uint u)
                        ram = u;
                    else if (mo["AdapterRAM"] is ulong ul)
                        ram = ul;
                }
                catch
                {
                }

                list.Add(new GpuInfo(index++, name, 0, 0, ram));
            }
        }
        catch
        {
        }
        return list;
    }

    private static bool IsVirtualAdapter(string name)
    {
        var n = name.ToLowerInvariant();
        return n.Contains("basic display")
            || n.Contains("remote desktop")
            || n.Contains("virtual")
            || n.Contains("hyper-v")
            || n.Contains("parsec")
            || n.Contains("spacedesk")
            || n.Contains("citrix");
    }

    [StructLayout(LayoutKind.Sequential)]
    private sealed class MemoryStatusEx
    {
        public uint Length = 64;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;

        public MemoryStatusEx() { }
    }

    private static bool GlobalMemoryStatusEx(MemoryStatusEx status)
    {
        try
        {
            return NativeGlobalMemoryStatusEx(status);
        }        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GlobalMemoryStatusEx", SetLastError = true)]
    private static extern bool NativeGlobalMemoryStatusEx([In, Out] MemoryStatusEx status);
}
