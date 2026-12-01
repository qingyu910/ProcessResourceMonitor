using System.Globalization;
using ProcessResourceMonitor.Core.Models;

namespace ProcessResourceMonitor.Core.Storage;

/// <summary>
/// 按天 DuckDB 文件保存原始采样；当前分钟先驻留内存，定期批量落盘。
/// 查询时只返回请求进程和时间范围的数据，并在返回前按像素级需求降采样。
/// </summary>
public sealed class HistoryStore : IDisposable
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(60);
    private readonly object _gate = new();
    private readonly List<ProcessSample> _pending = new();
    private readonly Dictionary<long, ProcessInstance> _instances = new();
    private readonly Dictionary<DateOnly, HashSet<long>> _ensuredInstances = new();
    private DateOnly _activeDay;
    private DuckDbDayDatabase? _activeDb;
    private DateTime _lastFlushUtc = DateTime.UtcNow;
    private bool _disposed;

    public string RootPath { get; }
    public int RetentionDays { get; }

    public HistoryStore(string rootPath, int retentionDays = 7)
    {
        RootPath = rootPath;
        RetentionDays = Math.Max(1, retentionDays);
        Directory.CreateDirectory(rootPath);
        _activeDay = Today;
        OpenActiveDb();
        CleanupOldDays();
    }

    public int PendingCount
    {
        get { lock (_gate) return _pending.Count; }
    }

    public void Record(IReadOnlyList<ProcessSample> samples, IReadOnlyList<ProcessInstance> instances)
    {
        if (samples.Count == 0 && instances.Count == 0) return;

        lock (_gate)
        {
            if (_disposed) return;
            EnsureActiveDay();

            foreach (var inst in instances)
                _instances[inst.InstanceId] = inst;

            if (samples.Count > 0)
                _pending.AddRange(samples);

            if (DateTime.UtcNow - _lastFlushUtc >= FlushInterval)
                FlushLocked();
        }
    }

    public void FlushIfDue()
    {
        lock (_gate)
        {
            if (_disposed) return;
            EnsureActiveDay();
            if (_pending.Count > 0 && DateTime.UtcNow - _lastFlushUtc >= FlushInterval)
                FlushLocked();
        }
    }

    public void Flush()
    {
        lock (_gate)
        {
            if (_disposed) return;
            FlushLocked();
        }
    }

    /// <summary>
    /// 返回某进程在时间范围内的样本，包括尚未落盘的当前分钟。
    /// 数据按 bucket 降采样到 maxPoints 以内。
    /// </summary>
    public IReadOnlyList<ProcessSample> Query(long instanceId, long fromTs, long toTs, int maxPoints = 4000)
    {
        lock (_gate)
        {
            if (_disposed) return Array.Empty<ProcessSample>();
            var result = new List<ProcessSample>();

            foreach (var day in DaysBetween(fromTs, toTs))
            {
                var dbPath = DbPathFor(day);
                if (day == _activeDay && _activeDb is not null)
                {
                    result.AddRange(_activeDb.QuerySamples(instanceId, fromTs, toTs));
                }
                else if (File.Exists(dbPath))
                {
                    try
                    {
                        using var db = new DuckDbDayDatabase(dbPath, createIfMissing: false);
                        result.AddRange(db.QuerySamples(instanceId, fromTs, toTs));
                    }
                    catch
                    {
                        // 损坏或正在恢复的旧日库跳过，不影响实时监控
                    }
                }
            }

            foreach (var s in _pending)
            {
                if (s.InstanceId == instanceId && s.Timestamp >= fromTs && s.Timestamp < toTs)
                    result.Add(s);
            }

            result.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            return Downsample(result, maxPoints);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try { FlushLocked(); } catch { }
            _disposed = true;
            _activeDb?.Dispose();
            _activeDb = null;
        }
    }

    private void EnsureActiveDay()
    {
        var today = Today;
        if (today == _activeDay && _activeDb is not null) return;
        if (_activeDb is not null)
        {
            FlushLocked();
            _activeDb.Dispose();
            _activeDb = null;
        }
        _activeDay = today;
        OpenActiveDb();
        _lastFlushUtc = DateTime.UtcNow;
        CleanupOldDays();
    }

    private void OpenActiveDb()
    {
        _activeDb = new DuckDbDayDatabase(DbPathFor(_activeDay), createIfMissing: true);
    }

    private void FlushLocked()
    {
        if (_pending.Count == 0)
        {
            _lastFlushUtc = DateTime.UtcNow;
            return;
        }

        var groups = _pending
            .GroupBy(s => LocalDay(s.Timestamp))
            .ToList();

        var nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var group in groups)
        {
            DuckDbDayDatabase? tempDb = null;
            try
            {
                var db = group.Key == _activeDay && _activeDb is not null
                    ? _activeDb
                    : (tempDb = new DuckDbDayDatabase(DbPathFor(group.Key), createIfMissing: true));

                if (!_ensuredInstances.TryGetValue(group.Key, out var ensured))
                {
                    ensured = new HashSet<long>();
                    _ensuredInstances[group.Key] = ensured;
                }

                var newInstances = _instances.Values.Where(i => !ensured.Contains(i.InstanceId)).ToList();
                if (newInstances.Count > 0)
                {
                    db.EnsureInstances(newInstances, nowTs);
                    foreach (var inst in newInstances)
                        ensured.Add(inst.InstanceId);
                }

                var ordered = group.OrderBy(s => s.Timestamp).ToList();
                db.AppendSamples(ordered);
            }
            finally
            {
                tempDb?.Dispose();
            }
        }

        _pending.Clear();
        _lastFlushUtc = DateTime.UtcNow;
        _activeDb?.Checkpoint();
    }

    private void CleanupOldDays()
    {
        try
        {
            var cutoff = Today.AddDays(-RetentionDays);
            foreach (var file in Directory.EnumerateFiles(RootPath, "*.duckdb"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && day < cutoff)
                {
                    try { File.Delete(file); } catch { }
                    try { File.Delete(file + ".wal"); } catch { }
                }
            }
        }
        catch
        {
            // 清理失败不影响采样
        }
    }

    private string DbPathFor(DateOnly day) =>
        Path.Combine(RootPath, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".duckdb");

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private static DateOnly LocalDay(long unixSeconds) =>
        DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().DateTime);

    private static IEnumerable<DateOnly> DaysBetween(long fromTs, long toTs)
    {
        var day = LocalDay(fromTs);
        var last = LocalDay(toTs);
        while (day <= last)
        {
            yield return day;
            day = day.AddDays(1);
        }
    }

    private static IReadOnlyList<ProcessSample> Downsample(List<ProcessSample> points, int maxPoints)
    {
        if (maxPoints <= 0 || points.Count <= maxPoints) return points;

        var bucketSize = (int)Math.Ceiling(points.Count / (double)maxPoints);
        var result = new List<ProcessSample>((points.Count + bucketSize - 1) / bucketSize);
        for (int i = 0; i < points.Count; i += bucketSize)
        {
            var end = Math.Min(points.Count, i + bucketSize);
            var count = end - i;
            float cpu = 0;
            int ws = 0, pws = 0, pwsCount = 0, priv = 0, threads = 0, handles = 0;
            for (int j = i; j < end; j++)
            {
                cpu += points[j].Cpu;
                ws += points[j].WorkingSetMb;
                if (points[j].PrivateWorkingSetMb > 0)
                {
                    pws += points[j].PrivateWorkingSetMb;
                    pwsCount++;
                }
                priv += points[j].PrivateMb;
                threads += points[j].Threads;
                handles += points[j].Handles;
            }
            result.Add(new ProcessSample(
                points[i].InstanceId,
                points[i].Timestamp,
                cpu / count,
                ws / count,
                pwsCount > 0 ? pws / pwsCount : 0,
                priv / count,
                (int)Math.Round(threads / (double)count),
                (int)Math.Round(handles / (double)count)));
        }
        return result;
    }
}
