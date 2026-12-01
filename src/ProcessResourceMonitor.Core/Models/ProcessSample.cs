namespace ProcessResourceMonitor.Core.Models;

public readonly record struct ProcessSample(
    long InstanceId,
    long Timestamp,
    float Cpu,
    int WorkingSetMb,
    int PrivateWorkingSetMb,
    int PrivateMb,
    int Threads,
    int Handles);

public sealed record ProcessInstance(
    long InstanceId,
    int Pid,
    long StartTicks,
    string Name,
    string? ExecutablePath,
    string? Description);
