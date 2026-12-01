using ProcessResourceMonitor.Core.Models;

namespace ProcessResourceMonitor.Models;

public sealed record ProcessSnapshot(
    long InstanceId,
    int Pid,
    string Name,
    DateTime SampleTime,
    double CpuPercent,
    long WorkingSetBytes,
    long PrivateWorkingSetBytes,
    long PrivateBytes,
    int Threads,
    int Handles,
    DateTime? StartedAt,
    string? ExecutablePath);

public sealed record SampleResult(
    IReadOnlyList<ProcessSnapshot> Snapshots,
    IReadOnlyList<ProcessInstance> Instances,
    IReadOnlyList<long> ExitedInstanceIds,
    long Timestamp);
