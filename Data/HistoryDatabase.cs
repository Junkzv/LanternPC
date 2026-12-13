using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using PcHealthMonitor.Models;

namespace PcHealthMonitor.Data;

public class HistoryDatabase
{
    private readonly string _connectionString;
    private readonly object _lock = new();

    public HistoryDatabase()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(appData, "PcHealthMonitor");
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "history.db");
        _connectionString = $"Data Source={dbPath}";
        Initialize();
    }

    private void Initialize()
    {
        lock (_lock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS health_snapshots (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp TEXT NOT NULL,
                    score INTEGER NOT NULL,
                    cpu_load REAL NOT NULL,
                    ram_used REAL NOT NULL,
                    uptime_hours REAL NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_snapshots_ts ON health_snapshots(timestamp);

                CREATE TABLE IF NOT EXISTS app_usage (
                    date TEXT NOT NULL,
                    process_name TEXT NOT NULL,
                    active_seconds INTEGER NOT NULL DEFAULT 0,
                    afk_seconds INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (date, process_name)
                );
            ";
            cmd.ExecuteNonQuery();

            // Очистка данных старше 30 дней
            using var cleanup = conn.CreateCommand();
            var cutoff = DateTime.Now.AddDays(-30).ToString("yyyy-MM-dd");
            cleanup.CommandText = @"
                DELETE FROM health_snapshots WHERE timestamp < @cutoffTs;
                DELETE FROM app_usage WHERE date < @cutoffDate;
            ";
            cleanup.Parameters.AddWithValue("@cutoffTs", DateTime.Now.AddDays(-30).ToString("O"));
            cleanup.Parameters.AddWithValue("@cutoffDate", cutoff);
            cleanup.ExecuteNonQuery();
        }
    }

    public void SaveSnapshot(DiagnosticReport report)
    {
        lock (_lock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO health_snapshots (timestamp, score, cpu_load, ram_used, uptime_hours)
                VALUES (@ts, @score, @cpu, @ram, @uptime);
            ";
            cmd.Parameters.AddWithValue("@ts", report.Timestamp.ToString("O"));
            cmd.Parameters.AddWithValue("@score", report.Score);
            cmd.Parameters.AddWithValue("@cpu", Math.Round(report.CpuLoadPercent, 1));
            cmd.Parameters.AddWithValue("@ram", Math.Round(report.RamUsedPercent, 1));
            cmd.Parameters.AddWithValue("@uptime", Math.Round(report.UptimeHours, 2));
            cmd.ExecuteNonQuery();
        }
    }

    public List<HealthSnapshot> GetSnapshots(int days)
    {
        var result = new List<HealthSnapshot>();
        lock (_lock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT timestamp, score, cpu_load, ram_used, uptime_hours
                FROM health_snapshots
                WHERE timestamp >= @since
                ORDER BY timestamp ASC;
            ";
            cmd.Parameters.AddWithValue("@since", DateTime.Now.AddDays(-days).ToString("O"));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new HealthSnapshot
                {
                    Timestamp = DateTime.Parse(reader.GetString(0)),
                    Score = reader.GetInt32(1),
                    CpuLoad = reader.GetDouble(2),
                    RamUsed = reader.GetDouble(3),
                    UptimeHours = reader.GetDouble(4)
                });
            }
        }
        return result;
    }

    public void RecordAppUsage(string processName, long activeDeltaSec, long afkDeltaSec)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;
        var today = DateTime.Now.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO app_usage (date, process_name, active_seconds, afk_seconds)
                VALUES (@date, @proc, @active, @afk)
                ON CONFLICT(date, process_name) DO UPDATE SET
                    active_seconds = active_seconds + @active,
                    afk_seconds = afk_seconds + @afk;
            ";
            cmd.Parameters.AddWithValue("@date", today);
            cmd.Parameters.AddWithValue("@proc", processName);
            cmd.Parameters.AddWithValue("@active", activeDeltaSec);
            cmd.Parameters.AddWithValue("@afk", afkDeltaSec);
            cmd.ExecuteNonQuery();
        }
    }

    public List<AppUsageSummary> GetTopApps(int days, bool sortByAfk, int limit = 10)
    {
        var result = new List<AppUsageSummary>();
        var sinceDate = DateTime.Now.AddDays(-(days - 1)).ToString("yyyy-MM-dd");
        var orderCol = sortByAfk ? "total_afk" : "total_active";

        lock (_lock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                SELECT process_name,
                       SUM(active_seconds) AS total_active,
                       SUM(afk_seconds) AS total_afk
                FROM app_usage
                WHERE date >= @since
                GROUP BY process_name
                HAVING {orderCol} > 0
                ORDER BY {orderCol} DESC
                LIMIT @limit;
            ";
            cmd.Parameters.AddWithValue("@since", sinceDate);
            cmd.Parameters.AddWithValue("@limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new AppUsageSummary
                {
                    ProcessName = reader.GetString(0),
                    ActiveSeconds = reader.GetInt64(1),
                    AfkSeconds = reader.GetInt64(2)
                });
            }
        }
        return result;
    }
}
