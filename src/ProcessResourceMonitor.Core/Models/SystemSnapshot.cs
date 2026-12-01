namespace ProcessResourceMonitor.Core.Models;

public sealed record GpuInfo(
    int Index,
    string Name,
    uint LuidLow,
    int LuidHigh,
    ulong DedicatedVideoBytes);

public sealed record MachineInfo(
    string CpuName,
    int LogicalProcessors,
    ulong TotalMemoryBytes,
    string OsName,
    IReadOnlyList<GpuInfo> Gpus);

public sealed record MemorySnapshot(
    ulong TotalBytes,
    ulong UsedBytes,
    ulong ModifiedBytes,
    ulong StandbyBytes,
    ulong FreeBytes,
    ulong CommitBytes,
    ulong CommitLimitBytes);

public sealed record GpuSnapshot(
    int Index,
    string Name,
    double UtilizationPercent,
    ulong DedicatedUsedBytes,
    ulong DedicatedLimitBytes,
    ulong SharedUsedBytes,
    double Engine3DPercent,
    double EngineVideoDecodePercent,
    double EngineCopyPercent);

public sealed record NetworkSnapshot(
    string InterfaceName,
    string AdapterDescription,
    long LinkSpeedBitsPerSecond,
    double DownloadBytesPerSecond,
    double UploadBytesPerSecond);

public sealed record DiskSnapshot(
    double ActivePercent,
    double ReadBytesPerSecond,
    double WriteBytesPerSecond,
    string SystemDriveName,
    double SystemDriveUsedPercent);

public sealed record SystemSnapshot(
    long Timestamp,
    string CpuName,
    int LogicalProcessors,
    double CpuSpeedGhz,
    double CpuBaseGhz,
    double CpuTotalPercent,
    double CpuKernelPercent,
    IReadOnlyList<float> PerCorePercent,
    MemorySnapshot Memory,
    IReadOnlyList<GpuSnapshot> Gpus,
    NetworkSnapshot Network,
    DiskSnapshot Disk);
