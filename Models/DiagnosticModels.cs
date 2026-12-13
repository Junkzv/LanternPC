using System;
using System.Collections.Generic;

namespace PcHealthMonitor.Models;

public enum HealthLevel
{
    Good,
    Warning,
    Critical
}

public class DiagnosticMetric
{
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public HealthLevel Level { get; set; } = HealthLevel.Good;
    public string Advice { get; set; } = string.Empty;
}

public class DiagnosticReport
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public int Score { get; set; } = 100;
    public HealthLevel OverallLevel { get; set; } = HealthLevel.Good;
    public string VerdictTitle { get; set; } = "Состояние отличное";
    public string VerdictSummary { get; set; } = string.Empty;
    public string UptimeVerdict { get; set; } = string.Empty;

    public double CpuLoadPercent { get; set; }
    public double RamUsedPercent { get; set; }
    public double RamTotalGb { get; set; }
    public double RamUsedGb { get; set; }
    public double MaxDiskUsedPercent { get; set; }
    public double UptimeHours { get; set; }
    public int CriticalErrors24h { get; set; }

    public List<DiagnosticMetric> Metrics { get; set; } = new();
    public List<string> IssuesAndAdvice { get; set; } = new();
}

public class HealthSnapshot
{
    public DateTime Timestamp { get; set; }
    public int Score { get; set; }
    public double CpuLoad { get; set; }
    public double RamUsed { get; set; }
    public double UptimeHours { get; set; }
}

public class AppUsageSummary
{
    public string ProcessName { get; set; } = string.Empty;
    public long ActiveSeconds { get; set; }
    public long AfkSeconds { get; set; }

    public string ActiveFormatted => FormatTime(ActiveSeconds);
    public string AfkFormatted => FormatTime(AfkSeconds);

    private static string FormatTime(long totalSeconds)
    {
        var ts = TimeSpan.FromSeconds(totalSeconds);
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}ч {ts.Minutes}м";
        if (ts.TotalMinutes >= 1)
            return $"{ts.Minutes}м {ts.Seconds}с";
        return $"{ts.Seconds}с";
    }
}

public class ProcessResourceInfo
{
    public string Name { get; set; } = string.Empty;
    public double MemoryMb { get; set; }
    public string MemoryFormatted => $"{MemoryMb:F0} МБ";
    public int Threads { get; set; }
}
