using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using ProcessResourceMonitor.Core.Models;

namespace ProcessResourceMonitor.Core.Sampling;

/// <summary>
/// 系统级资源采样：CPU（总量/内核/每核）、内存组成、GPU（利用率/显存/引擎）、
/// 网络吞吐、磁盘活动与读写。计数器缺失时返回 0 值，不抛异常。
/// PDH 通配符计数器在初始化时添加一次，之后每秒只 Collect + 读取。
/// </summary>
public sealed class SystemSampler : IDisposable
{
    private MachineInfo _machine;
    private readonly double _baseGhz;

    private PdhQuery? _cpuQuery;
    private nint _cpuTotal, _cpuKernel, _cpuPerCore, _cpuPerfPercent;

    private PdhQuery? _memQuery;
    private nint _memStandby, _memModified;

    private PdhQuery? _diskQuery;
    private nint _diskIdle, _diskRead, _diskWrite;

    private PdhQuery? _gpuQuery;
    private nint _gpuUtil, _gpuDedicated, _gpuShared;

    private NetworkState? _net;
    private bool _primed;

    public MachineInfo Machine => _machine;

    public SystemSampler()
    {
        _machine = MachineProbe.Probe();
        _baseGhz = MachineProbe.ProbeBaseGhz();

        var dxgi = DxgiProbe.Enumerate();
        if (dxgi.Count > 0)
            _machine = _machine with { Gpus = dxgi };

        InitCpu();
        InitMemory();
        InitDisk();
        InitGpu();
        InitNetwork();
    }

    public SystemSnapshot Sample()
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (!_primed)
        {
            _cpuQuery?.Collect();
            _memQuery?.Collect();
            _diskQuery?.Collect();
            _gpuQuery?.Collect();
            _primed = true;
        }

        var (cpuTotal, kernel, perCore) = ReadCpu();
        var speed = ReadCpuSpeed();
        var mem = ReadMemory();
        var gpus = ReadGpus();
        var net = ReadNetwork();
        var disk = ReadDisk();

        return new SystemSnapshot(
            ts,
            _machine.CpuName,
            _machine.LogicalProcessors,
            speed,
            _baseGhz,
            cpuTotal,
            kernel,
            perCore,
            mem,
            gpus,
            net,
            disk);
    }

    /* ================= CPU ================= */

    private void InitCpu()
    {
        _cpuQuery = PdhQuery.TryCreate();
        if (_cpuQuery is null) return;

        _cpuTotal = _cpuQuery.AddCounter(@"\Processor(_Total)\% Processor Time");
        _cpuKernel = _cpuQuery.AddCounter(@"\Processor(_Total)\% Privileged Time");
        _cpuPerCore = _cpuQuery.AddCounter(@"\Processor(*)\% Processor Time");
        _cpuPerfPercent = _cpuQuery.AddCounter(@"\Processor Information(_Total)\% Processor Performance");

        if (_cpuTotal == 0)
        {
            _cpuQuery.Dispose();
            _cpuQuery = null;
        }
    }

    private (double Total, double Kernel, float[] PerCore) ReadCpu()
    {
        var perCore = new float[_machine.LogicalProcessors];
        if (_cpuQuery is null || !_cpuQuery.Collect())
            return (0, 0, perCore);

        var total = Clamp100(_cpuQuery.ReadDouble(_cpuTotal));
        var kernel = _cpuKernel != 0 ? Clamp100(_cpuQuery.ReadDouble(_cpuKernel)) : 0;

        if (_cpuPerCore != 0 && _cpuQuery.ReadWildcard(_cpuPerCore, out var items))
        {
            var i = 0;
            foreach (var (name, value) in items)
            {
                if (string.Equals(name, "_Total", StringComparison.Ordinal)) continue;
                if (i >= perCore.Length) break;
                perCore[i++] = (float)Clamp100(value);
            }
        }
        return (total, kernel, perCore);
    }

    private double ReadCpuSpeed()
    {
        if (_cpuQuery is null || _cpuPerfPercent == 0 || _baseGhz <= 0)
            return _baseGhz;
        var pct = _cpuQuery.ReadDouble(_cpuPerfPercent);
        if (pct <= 0 || double.IsNaN(pct)) return _baseGhz;
        return Math.Clamp(_baseGhz * pct / 100.0, _baseGhz * 0.3, _baseGhz * 2.5);
    }

    /* ================= 内存 ================= */

    private void InitMemory()
    {
        _memQuery = PdhQuery.TryCreate();
        if (_memQuery is null) return;
        _memStandby = _memQuery.AddCounter(@"\Memory\Standby Cache Normal Priority Bytes");
        _memModified = _memQuery.AddCounter(@"\Memory\Modified Page List Bytes");
        if (_memStandby == 0 && _memModified == 0)
        {
            _memQuery.Dispose();
            _memQuery = null;
        }
    }

    private MemorySnapshot ReadMemory()
    {
        var status = new MemStatus();
        NativeGlobalMemoryStatusEx(status);

        var total = status.TotalPhys;
        var free = status.AvailPhys;

        ulong standby = 0, modified = 0;
        if (_memQuery is not null && _memQuery.Collect())
        {
            if (_memStandby != 0)
            {
                var v = _memQuery.ReadDouble(_memStandby);
                if (v > 0) standby = (ulong)v;
            }
            if (_memModified != 0)
            {
                var v = _memQuery.ReadDouble(_memModified);
                if (v > 0) modified = (ulong)v;
            }
        }

        // 任务管理器口径：可用 = 空闲 + 备用；使用中 = 总 - 可用 - 已修改
        var used = total > free + modified ? total - free - modified : 0;
        var freeReal = free > standby ? free - standby : 0;

        return new MemorySnapshot(
            total,
            used,
            modified,
            standby,
            freeReal,
            status.TotalPageFile > status.AvailPageFile ? status.TotalPageFile - status.AvailPageFile : 0,
            status.TotalPageFile);
    }

    /* ================= GPU ================= */

    private void InitGpu()
    {
        if (_machine.Gpus.Count == 0) return;
        _gpuQuery = PdhQuery.TryCreate();
        if (_gpuQuery is null) return;
        _gpuUtil = _gpuQuery.AddCounter(@"\GPU Engine(*)\Utilization Percentage");
        _gpuDedicated = _gpuQuery.AddCounter(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _gpuShared = _gpuQuery.AddCounter(@"\GPU Adapter Memory(*)\Shared Usage");
        if (_gpuUtil == 0 && _gpuDedicated == 0)
        {
            _gpuQuery.Dispose();
            _gpuQuery = null;
        }
    }

    private List<GpuSnapshot> ReadGpus()
    {
        if (_gpuQuery is null || _machine.Gpus.Count == 0)
            return new List<GpuSnapshot>();

        _gpuQuery.Collect();

        var util = _gpuUtil != 0 && _gpuQuery.ReadWildcard(_gpuUtil, out var u)
            ? u : new List<(string, double)>();
        var ded = _gpuDedicated != 0 && _gpuQuery.ReadWildcard(_gpuDedicated, out var d)
            ? d : new List<(string, double)>();
        var shr = _gpuShared != 0 && _gpuQuery.ReadWildcard(_gpuShared, out var s)
            ? s : new List<(string, double)>();

        var result = new List<GpuSnapshot>(_machine.Gpus.Count);
        foreach (var gpu in _machine.Gpus)
        {
            // 实例名形如 pid_1234_luid_0x00000000_0x00010C4E_phys_0_eng_0_engtype_3D
            // 按 LUID 片段匹配即可覆盖该适配器全部进程/引擎
            double totalUtil = 0, util3d = 0, utilDecode = 0, utilCopy = 0;
            ulong dedBytes = 0, shrBytes = 0;

            foreach (var (name, value) in util)
            {
                if (!MatchesLuid(name, gpu)) continue;
                totalUtil += value;
                var type = EngineTypeOf(name);
                if (type == "3d") util3d += value;
                else if (type.StartsWith("videodecode", StringComparison.Ordinal)) utilDecode += value;
                else if (type == "copy") utilCopy += value;
            }
            foreach (var (name, value) in ded)
            {
                if (!MatchesLuid(name, gpu)) continue;
                if (value > 0) dedBytes += (ulong)value;
            }
            foreach (var (name, value) in shr)
            {
                if (!MatchesLuid(name, gpu)) continue;
                if (value > 0) shrBytes += (ulong)value;
            }

            result.Add(new GpuSnapshot(
                gpu.Index,
                gpu.Name,
                Math.Clamp(totalUtil, 0, 100),
                dedBytes,
                gpu.DedicatedVideoBytes,
                shrBytes,
                Math.Clamp(util3d, 0, 100),
                Math.Clamp(utilDecode, 0, 100),
                Math.Clamp(utilCopy, 0, 100)));
        }
        return result;
    }

    /// <summary>实例名中的 LUID 是 8 位小写十六进制，如 luid_0x00000000_0x00010c4e。</summary>
    private static bool MatchesLuid(string instanceName, GpuInfo gpu)
    {
        var luidPart = "luid_0x" + gpu.LuidHigh.ToString("x8") + "_0x" + gpu.LuidLow.ToString("x8");
        return instanceName.Contains(luidPart, StringComparison.OrdinalIgnoreCase);
    }

    private static string EngineTypeOf(string instanceName)
    {
        var idx = instanceName.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return string.Empty;
        var start = idx + 8;
        var end = instanceName.IndexOf(')', start);
        if (end < 0) end = instanceName.Length;
        return instanceName[start..end].ToLowerInvariant();
    }

    /* ================= 磁盘 ================= */

    private void InitDisk()
    {
        _diskQuery = PdhQuery.TryCreate();
        if (_diskQuery is null) return;
        _diskIdle = _diskQuery.AddCounter(@"\PhysicalDisk(_Total)\% Idle Time");
        _diskRead = _diskQuery.AddCounter(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _diskWrite = _diskQuery.AddCounter(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        if (_diskIdle == 0 && _diskRead == 0)
        {
            _diskQuery.Dispose();
            _diskQuery = null;
        }
    }

    private DiskSnapshot ReadDisk()
    {
        double active = 0, read = 0, write = 0;
        if (_diskQuery is not null && _diskQuery.Collect())
        {
            if (_diskIdle != 0)
            {
                // 用空闲时间反推活动时间，避免多队列下 % Disk Time 超 100
                var idle = Clamp100(_diskQuery.ReadDouble(_diskIdle));
                active = 100 - idle;
            }
            if (_diskRead != 0) read = Math.Max(0, _diskQuery.ReadDouble(_diskRead));
            if (_diskWrite != 0) write = Math.Max(0, _diskQuery.ReadDouble(_diskWrite));
        }

        var (driveName, usedPercent) = SystemDrive();
        return new DiskSnapshot(active, read, write, driveName, usedPercent);
    }

    private static (string Name, double UsedPercent) SystemDrive()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = DriveInfo.GetDrives()
                .FirstOrDefault(d => d.Name.Equals(root, StringComparison.OrdinalIgnoreCase));
            if (drive is { TotalSize: > 0 })
            {
                var used = (drive.TotalSize - drive.TotalFreeSpace) * 100.0 / drive.TotalSize;
                return (root.TrimEnd('\\'), used);
            }
            return (root.TrimEnd('\\'), 0);
        }
        catch
        {
            return ("C:", 0);
        }
    }

    /* ================= 网络 ================= */

    private void InitNetwork()
    {
        try
        {
            var nic = SelectPrimaryInterface();
            if (nic is null) return;
            var stats = nic.GetIPStatistics();
            _net = new NetworkState(
                nic.Id, nic.Name, nic.Description, nic.Speed,
                stats.BytesReceived, stats.BytesSent,
                Stopwatch.GetTimestamp());
        }
        catch
        {
            _net = null;
        }
    }

    private static NetworkInterface? SelectPrimaryInterface()
    {
        try
        {
            // 排除 Hyper-V/虚拟交换机等，优先物理有线 > 物理无线 > 其它
            string[] virtualHints = { "hyper-v", "virtual", "vethernet", "vEthernet", "loopback", "bluetooth", "tap", "vpn", "tunnel" };
            var list = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel
                            && !virtualHints.Any(h => n.Description.Contains(h, StringComparison.OrdinalIgnoreCase)
                                                   || n.Name.Contains(h, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(n => n.Speed)
                .ToList();
            return list.FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                   ?? list.FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                   ?? list.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private NetworkSnapshot ReadNetwork()
    {
        var state = _net;
        if (state is null) return new NetworkSnapshot("—", "—", 0, 0, 0);

        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.Id == state.Id);
            if (nic is null)
            {
                InitNetwork();
                return new NetworkSnapshot(state.Name, state.Description, state.Speed, 0, 0);
            }

            var stats = nic.GetIPStatistics();
            var now = Stopwatch.GetTimestamp();
            var elapsed = (now - state.Ticks) / (double)Stopwatch.Frequency;

            double down = 0, up = 0;
            if (elapsed > 0.2)
            {
                var dRx = stats.BytesReceived - state.LastRx;
                var dTx = stats.BytesSent - state.LastTx;
                if (dRx >= 0) down = dRx / elapsed;
                if (dTx >= 0) up = dTx / elapsed;
                state = state with
                {
                    LastRx = stats.BytesReceived,
                    LastTx = stats.BytesSent,
                    Speed = nic.Speed,
                    Ticks = now
                };
                _net = state;
            }

            return new NetworkSnapshot(state.Name, nic.Description, nic.Speed, down, up);
        }
        catch
        {
            return new NetworkSnapshot(state.Name, state.Description, state.Speed, 0, 0);
        }
    }

    private static double Clamp100(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 100);

    public void Dispose()
    {
        _cpuQuery?.Dispose();
        _memQuery?.Dispose();
        _diskQuery?.Dispose();
        _gpuQuery?.Dispose();
    }

    private sealed record NetworkState(
        string Id,
        string Name,
        string Description,
        long Speed,
        long LastRx,
        long LastTx,
        long Ticks);

    [StructLayout(LayoutKind.Sequential)]
    private sealed class MemStatus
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
    }

    [DllImport("kernel32.dll", EntryPoint = "GlobalMemoryStatusEx", SetLastError = true)]
    private static extern bool NativeGlobalMemoryStatusEx([In, Out] MemStatus status);
}
