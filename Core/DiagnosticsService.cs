using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using PcHealthMonitor.Models;

namespace PcHealthMonitor.Core;

public class DiagnosticsService
{
    public Task<(double cpuPct, double ramPct, double uptimeHours)> GetLiveMetricsAsync()
    {
        return Task.Run(() =>
        {
            double cpu = GetCpuUsagePercent();
            var (_, _, ramPct) = GetMemoryUsage();
            double uptime = TimeSpan.FromMilliseconds(Environment.TickCount64).TotalHours;
            return (cpu, ramPct, uptime);
        });
    }

    public async Task<DiagnosticReport> RunFullDiagnosticsAsync()
    {
        return await Task.Run(() =>
        {
            var report = new DiagnosticReport { Timestamp = DateTime.Now };
            int score = 100;

            CheckHardware(report, ref score);
            CheckDisksAndSmart(report, ref score);
            CheckSystemAndStability(report, ref score);
            CheckNetworkAndSecurity(report, ref score);

            report.Score = Math.Clamp(score, 0, 100);

            if (report.Score >= 80)
            {
                report.OverallLevel = HealthLevel.Good;
                report.VerdictTitle = "ПК в отличном состоянии";
                report.VerdictSummary = "Критических проблем не обнаружено. Система работает стабильно.";
            }
            else if (report.Score >= 50)
            {
                report.OverallLevel = HealthLevel.Warning;
                report.VerdictTitle = "Требуется внимание";
                report.VerdictSummary = "Обнаружены факторы, снижающие производительность или надёжность. См. советы ниже.";
            }
            else
            {
                report.OverallLevel = HealthLevel.Critical;
                report.VerdictTitle = "Критическое состояние";
                report.VerdictSummary = "Есть серьёзные проблемы с ресурсами, дисками или стабильностью. Рекомендуется принять меры.";
            }

            report.UptimeVerdict = EvaluateUptimeImpact(report.UptimeHours, report.RamUsedPercent, report.CriticalErrors24h);
            return report;
        });
    }

    public List<ProcessResourceInfo> GetTopResourceProcesses(int limit = 25)
    {
        var map = new Dictionary<string, (double memMb, int threads)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                double mb = p.WorkingSet64 / 1024.0 / 1024.0;
                int th = p.Threads.Count;
                if (map.TryGetValue(p.ProcessName, out var cur))
                    map[p.ProcessName] = (cur.memMb + mb, cur.threads + th);
                else
                    map[p.ProcessName] = (mb, th);
            }
            catch { }
            finally { p.Dispose(); }
        }

        return map
            .Select(kv => new ProcessResourceInfo
            {
                Name = kv.Key,
                MemoryMb = kv.Value.memMb,
                Threads = kv.Value.threads
            })
            .OrderByDescending(x => x.MemoryMb)
            .Take(limit)
            .ToList();
    }

    private static string EvaluateUptimeImpact(double uptimeHours, double ramPercent, int errors24h)
    {
        if (uptimeHours < 4)
            return $"ПК работает {uptimeHours:F1} ч - свежая сессия, деградации от аптайма нет.";
        if (uptimeHours < 12)
        {
            return ramPercent > 80
                ? $"ПК работает {uptimeHours:F1} ч, при этом память занята на {ramPercent:F0}% - возможна лёгкая заторможенность."
                : $"ПК работает {uptimeHours:F1} ч - нагрузка в норме, система держится стабильно.";
        }
        if (uptimeHours < 24)
        {
            return ramPercent > 75 || errors24h > 3
                ? $"ПК работает уже {uptimeHours:F1} ч: накоплена нагрузка на память ({ramPercent:F0}%) и ошибки ({errors24h}). Рекомендуется перезагрузка."
                : $"ПК работает {uptimeHours:F1} ч без перезагрузки - пока держится нормально, но скоро лучше перезагрузить.";
        }
        return $"ПК работает без перезагрузки {uptimeHours:F1} ч! Длительный аптайм часто вызывает утечки памяти и падение отзывчивости - перезагрузите ПК.";
    }

    private static void CheckHardware(DiagnosticReport report, ref int score)
    {
        // Uptime
        var uptimeHours = TimeSpan.FromMilliseconds(Environment.TickCount64).TotalHours;
        report.UptimeHours = uptimeHours;
        var uptimeLevel = uptimeHours > 48 ? HealthLevel.Warning : HealthLevel.Good;
        if (uptimeLevel == HealthLevel.Warning)
        {
            score -= 5;
            report.IssuesAndAdvice.Add($"ПК не перезагружался {uptimeHours:F1} ч - перезагрузите систему для очистки памяти и кэша.");
        }
        report.Metrics.Add(new DiagnosticMetric
        {
            Category = "Железо",
            Name = "Время работы (Uptime)",
            Value = $"{uptimeHours:F1} ч",
            Level = uptimeLevel
        });

        // CPU Load (через WinAPI GetSystemTimes — работает надёжно без WMI)
        double cpuLoad = GetCpuUsagePercent();

        report.CpuLoadPercent = cpuLoad;
        var cpuLevel = cpuLoad > 90 ? HealthLevel.Critical : cpuLoad > 75 ? HealthLevel.Warning : HealthLevel.Good;
        if (cpuLevel == HealthLevel.Critical)
        {
            score -= 15;
            report.IssuesAndAdvice.Add($"Процессор перегружен ({cpuLoad:F0}%). Закройте тяжёлые фоновые программы.");
        }
        else if (cpuLevel == HealthLevel.Warning)
        {
            score -= 5;
        }
        report.Metrics.Add(new DiagnosticMetric
        {
            Category = "Железо",
            Name = "Загрузка процессора (CPU)",
            Value = $"{cpuLoad:F0}%",
            Level = cpuLevel
        });

        // RAM (через WinAPI GlobalMemoryStatusEx — мгновенно и точно)
        var (totalGb, usedGb, usedPct) = GetMemoryUsage();
        if (totalGb > 0)
        {
            report.RamTotalGb = totalGb;
            report.RamUsedGb = usedGb;
            report.RamUsedPercent = usedPct;

            var ramLevel = usedPct > 90 ? HealthLevel.Critical : usedPct > 80 ? HealthLevel.Warning : HealthLevel.Good;
            if (ramLevel == HealthLevel.Critical)
            {
                score -= 20;
                report.IssuesAndAdvice.Add($"Оперативная память почти заполнена ({usedPct:F0}%). Закройте лишние вкладки браузера или программы.");
            }
            else if (ramLevel == HealthLevel.Warning)
            {
                score -= 10;
                report.IssuesAndAdvice.Add($"Высокое потребление ОЗУ ({usedPct:F0}%).");
            }
            report.Metrics.Add(new DiagnosticMetric
            {
                Category = "Железо",
                Name = "Оперативная память (RAM)",
                Value = $"{usedGb:F1} / {totalGb:F1} ГБ ({usedPct:F0}%)",
                Level = ramLevel
            });
        }

        // GPU
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, Status FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? "Видеоадаптер";
                var status = obj["Status"]?.ToString() ?? "OK";
                var lvl = status.Equals("OK", StringComparison.OrdinalIgnoreCase) ? HealthLevel.Good : HealthLevel.Warning;
                if (lvl != HealthLevel.Good) score -= 10;
                report.Metrics.Add(new DiagnosticMetric
                {
                    Category = "Железо",
                    Name = "Видеокарта (GPU)",
                    Value = $"{name} ({status})",
                    Level = lvl
                });
            }
        }
        catch { }

        // Battery (если ноутбук)
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
            foreach (ManagementObject obj in searcher.Get())
            {
                var charge = obj["EstimatedChargeRemaining"]?.ToString() ?? "?";
                report.Metrics.Add(new DiagnosticMetric
                {
                    Category = "Железо",
                    Name = "Батарея",
                    Value = $"Заряд {charge}%",
                    Level = HealthLevel.Good
                });
            }
        }
        catch { }
    }

    private static void CheckDisksAndSmart(DiagnosticReport report, ref int score)
    {
        double maxUsed = 0;
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            double totalGb = drive.TotalSize / 1024.0 / 1024.0 / 1024.0;
            double freeGb = drive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;
            double usedPct = ((totalGb - freeGb) / totalGb) * 100.0;
            if (usedPct > maxUsed) maxUsed = usedPct;

            var lvl = usedPct > 92 ? HealthLevel.Critical : usedPct > 85 ? HealthLevel.Warning : HealthLevel.Good;
            if (lvl == HealthLevel.Critical)
            {
                score -= 20;
                report.IssuesAndAdvice.Add($"Диск {drive.Name} почти переполнен (свободно {freeGb:F1} ГБ). Очистите корзину и временные файлы.");
            }
            else if (lvl == HealthLevel.Warning)
            {
                score -= 10;
                report.IssuesAndAdvice.Add($"Мало места на диске {drive.Name} (свободно {freeGb:F1} ГБ).");
            }

            report.Metrics.Add(new DiagnosticMetric
            {
                Category = "Диски",
                Name = $"Локальный диск {drive.Name}",
                Value = $"Свободно {freeGb:F1} ГБ из {totalGb:F0} ГБ ({usedPct:F0}% занято)",
                Level = lvl
            });
        }
        report.MaxDiskUsedPercent = maxUsed;

        // SMART статус через WMI
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Model, Status FROM Win32_DiskDrive");
            foreach (ManagementObject obj in searcher.Get())
            {
                var model = obj["Model"]?.ToString()?.Trim() ?? "Диск";
                var status = obj["Status"]?.ToString() ?? "OK";
                var ok = status.Equals("OK", StringComparison.OrdinalIgnoreCase);
                if (!ok)
                {
                    score -= 30;
                    report.IssuesAndAdvice.Add($"Проблема со здоровьем накопителя {model} (статус: {status}). Сделайте резервную копию данных!");
                }
                report.Metrics.Add(new DiagnosticMetric
                {
                    Category = "Диски",
                    Name = $"SMART: {model}",
                    Value = ok ? "Исправен (OK)" : $"Внимание ({status})",
                    Level = ok ? HealthLevel.Good : HealthLevel.Critical
                });
            }
        }
        catch { }
    }

    private static void CheckSystemAndStability(DiagnosticReport report, ref int score)
    {
        // Критические ошибки в EventLog за 24 часа
        int critCount = 0;
        try
        {
            var since = DateTime.Now.AddHours(-24);
            using var log = new EventLog("System");
            for (int i = log.Entries.Count - 1; i >= 0; i--)
            {
                var entry = log.Entries[i];
                if (entry.TimeGenerated < since) break;
                if (entry.EntryType == EventLogEntryType.Error)
                    critCount++;
                if (critCount >= 50) break;
            }
        }
        catch { }

        report.CriticalErrors24h = critCount;
        var errLevel = critCount > 15 ? HealthLevel.Critical : critCount > 5 ? HealthLevel.Warning : HealthLevel.Good;
        if (errLevel == HealthLevel.Critical)
        {
            score -= 15;
            report.IssuesAndAdvice.Add($"В журнале Windows за сутки зафиксировано {critCount}+ системных ошибок. Возможны сбои драйверов или служб.");
        }
        else if (errLevel == HealthLevel.Warning)
        {
            score -= 5;
        }
        report.Metrics.Add(new DiagnosticMetric
        {
            Category = "Система",
            Name = "Ошибки Windows за 24 ч",
            Value = critCount >= 50 ? "50+" : critCount.ToString(),
            Level = errLevel
        });

        // Автозагрузка
        int startupCount = 0;
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (hkcu != null) startupCount += hkcu.GetValueNames().Length;
            using var hklm = Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (hklm != null) startupCount += hklm.GetValueNames().Length;
        }
        catch { }

        var startupLevel = startupCount > 12 ? HealthLevel.Warning : HealthLevel.Good;
        if (startupLevel == HealthLevel.Warning)
        {
            score -= 5;
            report.IssuesAndAdvice.Add($"В автозагрузке {startupCount} программ - это может замедлять старт Windows.");
        }
        report.Metrics.Add(new DiagnosticMetric
        {
            Category = "Система",
            Name = "Программы в автозагрузке",
            Value = $"{startupCount} шт.",
            Level = startupLevel
        });
    }

    private static void CheckNetworkAndSecurity(DiagnosticReport report, ref int score)
    {
        // Интернет
        bool internetOk = false;
        long pingMs = -1;
        try
        {
            using var ping = new Ping();
            var reply = ping.Send("1.1.1.1", 1500);
            if (reply.Status == IPStatus.Success)
            {
                internetOk = true;
                pingMs = reply.RoundtripTime;
            }
        }
        catch { }

        if (!internetOk)
        {
            score -= 10;
            report.IssuesAndAdvice.Add("Нет подключения к интернету или высокий таймаут до внешних серверов.");
        }
        report.Metrics.Add(new DiagnosticMetric
        {
            Category = "Сеть и защита",
            Name = "Интернет-соединение",
            Value = internetOk ? $"Подключено (пинг {pingMs} мс)" : "Нет соединения",
            Level = internetOk ? HealthLevel.Good : HealthLevel.Warning
        });

        // Антивирус: проверяем SecurityCenter2 (Dr.Web, Kaspersky, Defender и др.)
        var activeAntiviruses = GetActiveAntiviruses();
        bool hasProtection = activeAntiviruses.Count > 0;
        if (!hasProtection)
        {
            score -= 10;
            report.IssuesAndAdvice.Add("Не обнаружен активный антивирус (ни Windows Defender, ни сторонний).");
        }
        report.Metrics.Add(new DiagnosticMetric
        {
            Category = "Сеть и защита",
            Name = "Антивирусная защита",
            Value = hasProtection ? string.Join(", ", activeAntiviruses) : "Не обнаружена",
            Level = hasProtection ? HealthLevel.Good : HealthLevel.Warning
        });
    }

    private static List<string> GetActiveAntiviruses()
    {
        var list = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntivirusProduct");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["displayName"]?.ToString();
                if (!string.IsNullOrWhiteSpace(name))
                    list.Add(name);
            }
        }
        catch { }

        if (list.Count == 0)
        {
            var knownAvProcesses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dwservice"] = "Dr.Web",
                ["spideragent"] = "Dr.Web",
                ["dwengine"] = "Dr.Web",
                ["avp"] = "Kaspersky",
                ["egui"] = "ESET",
                ["ekrn"] = "ESET",
                ["mbamservice"] = "Malwarebytes"
            };
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (knownAvProcesses.TryGetValue(p.ProcessName, out var avName))
                        list.Add(avName);
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        if (list.Count == 0)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT AntivirusEnabled, RealTimeProtectionEnabled FROM MSFT_MpComputerStatus");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["AntivirusEnabled"] is bool av && av && obj["RealTimeProtectionEnabled"] is bool rt && rt)
                        list.Add("Windows Defender");
                }
            }
            catch { }
        }
        return list.Distinct().ToList();
    }

    private static double GetCpuUsagePercent()
    {
        try
        {
            using var cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
            _ = cpuCounter.NextValue();
            Thread.Sleep(300);
            return Math.Clamp(cpuCounter.NextValue(), 0, 100);
        }
        catch { return 0; }
    }

    private static (double totalGb, double usedGb, double usedPct) GetMemoryUsage()
    {
        try
        {
            double totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            double totalGb = totalBytes / 1024.0 / 1024.0 / 1024.0;
            using var ramCounter = new PerformanceCounter("Memory", "Available MBytes");
            double availGb = ramCounter.NextValue() / 1024.0;
            double usedGb = Math.Max(0, totalGb - availGb);
            double pct = totalGb > 0 ? Math.Clamp((usedGb / totalGb) * 100.0, 0, 100) : 0;
            return (totalGb, usedGb, pct);
        }
        catch { return (0, 0, 0); }
    }

    private static ulong FileTimeToUInt64(System.Runtime.InteropServices.ComTypes.FILETIME ft)
        => ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out System.Runtime.InteropServices.ComTypes.FILETIME lpIdleTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpKernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }
}
