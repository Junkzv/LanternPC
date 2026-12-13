using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Timers;
using PcHealthMonitor.Data;

namespace PcHealthMonitor.Core;

public class ActivityTracker : IDisposable
{
    private readonly HistoryDatabase _db;
    private readonly System.Timers.Timer _timer;
    private const int IntervalSeconds = 5;
    private const uint AfkThresholdMs = 60_000; // 60 секунд без ввода = АФК

    public ActivityTracker(HistoryDatabase db)
    {
        _db = db;
        _timer = new System.Timers.Timer(IntervalSeconds * 1000);
        _timer.Elapsed += OnTick;
        _timer.AutoReset = true;
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    private void OnTick(object? sender, ElapsedEventArgs e)
    {
        try
        {
            var idleMs = GetIdleTimeMs();
            bool isAfk = idleMs >= AfkThresholdMs;
            string? fgProcess = GetForegroundProcessName();

            if (!isAfk && !string.IsNullOrEmpty(fgProcess))
            {
                _db.RecordAppUsage(fgProcess, IntervalSeconds, 0);
            }

            // Учитываем запущенные оконные приложения, которые сейчас простаивают в фоне (или в АФК)
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.MainWindowHandle == IntPtr.Zero) continue;
                    var name = proc.ProcessName;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!seen.Add(name)) continue;

                    // Если пользователь в АФК — простаивают все оконные приложения, иначе — все кроме активного
                    if (isAfk || !name.Equals(fgProcess, StringComparison.OrdinalIgnoreCase))
                    {
                        _db.RecordAppUsage(name, 0, IntervalSeconds);
                    }
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch { }
    }

    private static string? GetForegroundProcessName()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static uint GetIdleTimeMs()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)Environment.TickCount - info.dwTime);
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }
}
