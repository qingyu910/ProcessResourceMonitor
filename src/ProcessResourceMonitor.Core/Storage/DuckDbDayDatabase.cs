using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using ProcessResourceMonitor.Core.Models;

namespace ProcessResourceMonitor.Core.Storage;

internal sealed class DuckDbDayDatabase : IDisposable
{
    private readonly object _gate = new();
    private readonly DuckDBConnection _connection;
    private readonly bool _hasPrivateWorkingSetColumn;

    public string Path { get; }

    public DuckDbDayDatabase(string path, bool createIfMissing)
    {
        Path = path;
        if (!createIfMissing && !File.Exists(path))
            throw new FileNotFoundException("History database not found.", path);

        _connection = new DuckDBConnection($"Data Source={path}");
        _connection.Open();

        if (createIfMissing)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS instances (
                    instance_id BIGINT PRIMARY KEY,
                    pid INTEGER,
                    start_ticks BIGINT,
                    name VARCHAR,
                    exe_path VARCHAR,
                    description VARCHAR,
                    first_seen BIGINT
                );
                CREATE TABLE IF NOT EXISTS samples (
                    instance_id BIGINT,
                    ts BIGINT,
                    cpu REAL,
                    ws_mb INTEGER,
                    private_mb INTEGER,
                    threads INTEGER,
                    handles INTEGER,
                    pws_mb INTEGER
                );
                """;
            cmd.ExecuteNonQuery();
        }

        _hasPrivateWorkingSetColumn = HasColumn("samples", "pws_mb");
        if (createIfMissing && !_hasPrivateWorkingSetColumn)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "ALTER TABLE samples ADD COLUMN pws_mb INTEGER";
            cmd.ExecuteNonQuery();
            _hasPrivateWorkingSetColumn = true;
        }
    }

    public void EnsureInstances(IReadOnlyList<ProcessInstance> instances, long firstSeenTs)
    {
        if (instances.Count == 0) return;
        lock (_gate)
        {
            var sql = new StringBuilder("INSERT OR IGNORE INTO instances VALUES ");
            for (int i = 0; i < instances.Count; i++)
            {
                var inst = instances[i];
                if (i > 0) sql.Append(',');
                sql.Append('(')
                    .Append(inst.InstanceId.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(inst.Pid.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(inst.StartTicks.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(Quote(inst.Name)).Append(',')
                    .Append(Quote(inst.ExecutablePath)).Append(',')
                    .Append(Quote(inst.Description)).Append(',')
                    .Append(firstSeenTs.ToString(CultureInfo.InvariantCulture))
                    .Append(')');
            }
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = sql.ToString();
            cmd.ExecuteNonQuery();
        }
    }

    public void AppendSamples(IReadOnlyList<ProcessSample> samples)
    {
        if (samples.Count == 0) return;
        lock (_gate)
        {
            using var appender = _connection.CreateAppender("samples");
            foreach (var s in samples)
            {
                appender.AppendRow(row => row
                    .AppendValue(s.InstanceId)
                    .AppendValue(s.Timestamp)
                    .AppendValue(s.Cpu)
                    .AppendValue(s.WorkingSetMb)
                    .AppendValue(s.PrivateMb)
                    .AppendValue(s.Threads)
                    .AppendValue(s.Handles)
                    .AppendValue(s.PrivateWorkingSetMb)
                    .EndRow());
            }
            appender.Close();
        }
    }

    public List<ProcessSample> QuerySamples(long instanceId, long fromTs, long toTs)
    {
        var result = new List<ProcessSample>();
        lock (_gate)
        {
            var pwsColumn = _hasPrivateWorkingSetColumn ? "pws_mb" : "CAST(NULL AS INTEGER)";
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT instance_id, ts, cpu, ws_mb, {pwsColumn} AS pws_mb, private_mb, threads, handles
                FROM samples
                WHERE instance_id = {instanceId} AND ts >= {fromTs} AND ts < {toTs}
                ORDER BY ts
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new ProcessSample(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetFloat(2),
                    reader.GetInt32(3),
                    reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                    reader.GetInt32(5),
                    reader.GetInt32(6),
                    reader.GetInt32(7)));
            }
        }
        return result;
    }

    public void Checkpoint()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "CHECKPOINT;";
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _connection.Dispose(); } catch { }
        }
    }

    private bool HasColumn(string table, string column)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT * FROM {table} LIMIT 0";
        using var reader = cmd.ExecuteReader();
        for (int i = 0; i < reader.FieldCount; i++)
        {
            if (string.Equals(reader.GetName(i), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string Quote(string? value)
    {
        if (value is null) return "NULL";
        return "'" + value.Replace("'", "''") + "'";
    }
}
