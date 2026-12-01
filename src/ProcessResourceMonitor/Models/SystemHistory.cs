using System.Globalization;
using ProcessResourceMonitor.Core.Models;

namespace ProcessResourceMonitor.Models;

/// <summary>
/// 系统总览的时间序列缓存（1 秒一帧，保留 15 分钟），供总览区各图表按窗口取数。
/// </summary>
public sealed class SystemHistory
{
    private const int Capacity = 900;

    private readonly List<long> _timestamps = new(Capacity);
    private readonly List<double> _cpu = new(Capacity);
    private readonly List<double> _cpuKernel = new(Capacity);
    private readonly List<double> _memUsedGb = new(Capacity);
    private readonly Dictionary<int, List<double>> _gpu = new();
    private readonly List<double> _netDownKb = new(Capacity);
    private readonly List<double> _netUpKb = new(Capacity);
    private readonly List<double> _diskActive = new(Capacity);

    private float[][] _cores = Array.Empty<float[]>();
    private readonly int _coreCount;

    public SystemHistory(int coreCount)
    {
        _coreCount = Math.Max(1, coreCount);
        _cores = Array.Empty<float[]>();
    }

    public IReadOnlyList<long> Timestamps => _timestamps;

    public void Append(SystemSnapshot snapshot)
    {
        var ts = snapshot.Timestamp;
        if (_timestamps.Count > 0 && _timestamps[^1] >= ts) return;

        _timestamps.Add(ts);
        _cpu.Add(snapshot.CpuTotalPercent);
        _cpuKernel.Add(snapshot.CpuKernelPercent);
        _memUsedGb.Add(snapshot.Memory.UsedBytes / 1024.0 / 1024 / 1024);
        _netDownKb.Add(snapshot.Network.DownloadBytesPerSecond / 1024.0);
        _netUpKb.Add(snapshot.Network.UploadBytesPerSecond / 1024.0);
        _diskActive.Add(snapshot.Disk.ActivePercent);

        foreach (var gpu in snapshot.Gpus)
        {
            if (!_gpu.TryGetValue(gpu.Index, out var list))
            {
                list = new List<double>(Capacity);
                // 补齐已有历史长度，避免新出现的卡序列长度不一致
                for (int i = 0; i < _timestamps.Count - 1; i++) list.Add(0);
                _gpu[gpu.Index] = list;
            }
            list.Add(gpu.UtilizationPercent);
        }

        // 每核历史
        if (_cores.Length != _coreCount)
            _cores = new float[_coreCount][];
        for (int i = 0; i < _coreCount; i++)
        {
            var arr = _cores[i] ??= Array.Empty<float>();
            var v = i < snapshot.PerCorePercent.Count ? snapshot.PerCorePercent[i] : 0f;
            _cores[i] = AppendBounded(arr, v, 300);
        }

        TrimToCapacity();
    }

    /// <summary>清空历史（切换采样暂停后继续时使用）。</summary>
    public void Clear()
    {
        _timestamps.Clear();
        _cpu.Clear();
        _cpuKernel.Clear();
        _memUsedGb.Clear();
        _netDownKb.Clear();
        _netUpKb.Clear();
        _diskActive.Clear();
        foreach (var list in _gpu.Values) list.Clear();
        for (int i = 0; i < _cores.Length; i++) _cores[i] = Array.Empty<float>();
    }

    public int Count => _timestamps.Count;

    public IReadOnlyList<double> CpuWindow(int seconds) => Tail(_cpu, seconds);
    public IReadOnlyList<double> CpuKernelWindow(int seconds) => Tail(_cpuKernel, seconds);
    public IReadOnlyList<double> MemWindow(int seconds) => Tail(_memUsedGb, seconds);
    public IReadOnlyList<double> NetDownWindow(int seconds) => Tail(_netDownKb, seconds);
    public IReadOnlyList<double> NetUpWindow(int seconds) => Tail(_netUpKb, seconds);
    public IReadOnlyList<double> DiskWindow(int seconds) => Tail(_diskActive, seconds);

    public IReadOnlyList<double> GpuWindow(int index, int seconds)
        => _gpu.TryGetValue(index, out var list) ? Tail(list, seconds) : Array.Empty<double>();

    public IReadOnlyList<DateTime> TimesWindow(int seconds)
    {
        var count = Math.Min(seconds, _timestamps.Count);
        if (count <= 0) return Array.Empty<DateTime>();
        var start = _timestamps.Count - count;
        var result = new List<DateTime>(count);
        for (int i = start; i < _timestamps.Count; i++)
            result.Add(DateTimeOffset.FromUnixTimeSeconds(_timestamps[i]).LocalDateTime);
        return result;
    }

    public IReadOnlyList<float[]> CoreWindows(int seconds)
    {
        var result = new List<float[]>(_cores.Length);
        foreach (var arr in _cores)
        {
            var span = Math.Min(seconds, arr.Length);
            result.Add(span <= 0 ? Array.Empty<float>() : arr.AsSpan(arr.Length - span).ToArray());
        }
        return result;
    }

    private static IReadOnlyList<double> Tail(List<double> list, int seconds)
    {
        var count = Math.Min(seconds, list.Count);
        if (count <= 0) return Array.Empty<double>();
        return list.GetRange(list.Count - count, count);
    }

    private static float[] AppendBounded(float[] arr, float value, int max)
    {
        var next = new float[Math.Min(max, arr.Length + 1)];
        var skip = arr.Length + 1 - next.Length;
        next[^1] = value;
        if (skip == 0)
            Array.Copy(arr, 0, next, 0, arr.Length);
        else if (next.Length > 1)
            Array.Copy(arr, skip, next, 0, next.Length - 1);
        return next;
    }

    private void TrimToCapacity()
    {
        var overflow = _timestamps.Count - Capacity;
        if (overflow <= 0) return;

        _timestamps.RemoveRange(0, overflow);
        _cpu.RemoveRange(0, overflow);
        _cpuKernel.RemoveRange(0, overflow);
        _memUsedGb.RemoveRange(0, overflow);
        _netDownKb.RemoveRange(0, overflow);
        _netUpKb.RemoveRange(0, overflow);
        _diskActive.RemoveRange(0, overflow);
        foreach (var list in _gpu.Values)
        {
            if (list.Count > Capacity) list.RemoveRange(0, list.Count - Capacity);
        }
    }

    public static string FormatBytesRate(double bytesPerSecond)
    {
        if (bytesPerSecond >= 1024 * 1024)
            return (bytesPerSecond / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " MB/s";
        return (bytesPerSecond / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " KB/s";
    }
}
