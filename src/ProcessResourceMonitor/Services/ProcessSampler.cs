using System.Diagnostics;
using ProcessResourceMonitor.Core.Models;
using ProcessResourceMonitor.Models;

namespace ProcessResourceMonitor.Services;

public sealed class ProcessSampler : IDisposable
{
    private readonly Dictionary<int, Tracker> _trackers = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private readonly TimeSpan _interval;

    public event Action<SampleResult>? SampleCompleted;

    public ProcessSampler(TimeSpan interval)
    {
        _interval = interval;
    }

    public bool IsRunning => _loopTask is { IsCompleted: false };

    public void Start(bool resetBaseline = false)
    {
        if (IsRunning) return;
        if (resetBaseline)
        {
            foreach (var tracker in _trackers.Values)
            {
                tracker.LastCpuTicks = 0;
                tracker.LastTotalCpu = TimeSpan.Zero;
            }
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
        _loopTask = null;
    }

    public void Dispose() => Stop();

    private async Task RunAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                SampleResult result;
                try
                {
                    result = Sample();
                }
                catch
                {
                    continue;
                }
                try { SampleCompleted?.Invoke(result); }
                catch { }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private SampleResult Sample()
    {
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nowTime = DateTime.Now;
        var nowTicks = Stopwatch.GetTimestamp();
        var processorCount = Math.Max(1, Environment.ProcessorCount);
        var snapshots = new List<ProcessSnapshot>(_trackers.Count + 16);
        var exited = new List<long>();
        var seenPids = new HashSet<int>();

        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { processes = Array.Empty<Process>(); }

        foreach (var process in processes)
        {
            try
            {
                int pid = process.Id;
                string processName;
                try { processName = process.ProcessName; }
                catch { continue; }

                var displayName = DisplayName(processName);
                if (!_trackers.TryGetValue(pid, out var tracker) || !string.Equals(tracker.Name, displayName, StringComparison.Ordinal))
                {
                    if (tracker is not null)
                        exited.Add(tracker.InstanceId);

                    tracker = CreateTracker(process, pid, displayName);
                    _trackers[pid] = tracker;
                }

                seenPids.Add(pid);

                double cpu = 0;
                try
                {
                    var totalCpu = process.TotalProcessorTime;
                    if (tracker.LastCpuTicks != 0)
                    {
                        var elapsedSec = (nowTicks - tracker.LastCpuTicks) / (double)Stopwatch.Frequency;
                        if (elapsedSec > 0.1)
                        {
                            var deltaSeconds = (totalCpu - tracker.LastTotalCpu).TotalSeconds;
                            cpu = Math.Clamp(deltaSeconds / (elapsedSec * processorCount) * 100.0, 0, 100);
                        }
                    }
                    tracker.LastTotalCpu = totalCpu;
                    tracker.LastCpuTicks = nowTicks;
                }
                catch
                {
                    cpu = 0;
                }

                long ws = 0, pws = 0, priv = 0;
                int threads = 0, handles = 0;
                try { ws = process.WorkingSet64; } catch { }
                try { pws = ProcessMemoryInfo.GetPrivateWorkingSetBytes(pid, ws); } catch { pws = ws; }
                try { priv = process.PrivateMemorySize64; } catch { }
                try { threads = process.Threads.Count; } catch { }
                try { handles = process.HandleCount; } catch { }

                var sample = new ProcessSnapshot(
                    tracker.InstanceId,
                    pid,
                    displayName,
                    nowTime,
                    cpu,
                    ws,
                    pws,
                    priv,
                    threads,
                    handles,
                    tracker.StartedAt,
                    tracker.ExecutablePath);

                tracker.Latest = sample;
                snapshots.Add(sample);
            }
            finally
            {
                process.Dispose();
            }
        }

        var toRemove = _trackers.Keys.Where(pid => !seenPids.Contains(pid)).ToList();
        foreach (var pid in toRemove)
        {
            exited.Add(_trackers[pid].InstanceId);
            _trackers.Remove(pid);
        }

        snapshots.Sort((a, b) => b.CpuPercent.CompareTo(a.CpuPercent));
        var instances = _trackers.Values.Select(t => t.Instance).ToList();
        return new SampleResult(snapshots, instances, exited, nowUnix);
    }

    private static Tracker CreateTracker(Process process, int pid, string displayName)
    {
        long startTicks = 0;
        DateTime? startedAt = null;
        try
        {
            var start = process.StartTime;
            startTicks = start.Ticks;
            startedAt = start;
        }
        catch
        {
        }

        string? exePath = null;
        try
        {
            exePath = process.MainModule?.FileName;
        }
        catch
        {
            // 权限不足的进程（系统进程）拿不到路径，图标回退为首字母
        }

        var instanceId = MakeInstanceId(pid, startTicks, displayName);
        var instance = new ProcessInstance(instanceId, pid, startTicks, displayName, exePath, null);
        return new Tracker(instance, displayName, startedAt, exePath);
    }

    private static long MakeInstanceId(int pid, long startTicks, string name)
    {
        unchecked
        {
            ulong hash = 14695981039346656037UL;
            foreach (byte b in BitConverter.GetBytes(pid)) { hash ^= b; hash *= 1099511628211UL; }
            foreach (byte b in BitConverter.GetBytes(startTicks)) { hash ^= b; hash *= 1099511628211UL; }
            foreach (char c in name) { hash ^= (byte)c; hash *= 1099511628211UL; }
            return (long)hash;
        }
    }

    private static string DisplayName(string processName)
    {
        if (processName is "System" or "Idle" or "Registry" or "Memory Compression" or "Secure System")
            return processName;
        return processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName
            : processName + ".exe";
    }

    private sealed class Tracker
    {
        public long InstanceId { get; }
        public int Pid { get; }
        public string Name { get; }
        public ProcessInstance Instance { get; }
        public DateTime? StartedAt { get; }
        public string? ExecutablePath { get; }
        public TimeSpan LastTotalCpu { get; set; }
        public long LastCpuTicks { get; set; }
        public ProcessSnapshot? Latest { get; set; }

        public Tracker(ProcessInstance instance, string name, DateTime? startedAt, string? executablePath)
        {
            Instance = instance;
            InstanceId = instance.InstanceId;
            Pid = instance.Pid;
            Name = name;
            StartedAt = startedAt;
            ExecutablePath = executablePath;
        }
    }
}
