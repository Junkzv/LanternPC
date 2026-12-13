using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Timers;
using PcHealthMonitor.Data;

namespace PcHealthMonitor.Core;

public class ActivityTracker : IDisposable
{
    private readonly HistoryDatabase db;
    private readonly System.Timers.Timer timer;
    private const int IntervalSeconds = 5;
    private const uint AfkThresholdMs = 60_000;

    public ActivityTracker(HistoryDatabase db)
    {
        this.db = db;
        timer = new System.Timers.Timer(IntervalSeconds * 1000);
        timer.Elapsed += OnTick;
        timer.AutoReset = true;
    }

    public void Start() => timer.Start();
    public void Stop() => timer.Stop();

    private void OnTick(object? sender, ElapsedEventArgs e)
    {
        try
        {
            var idleMs = GetIdleTimeMs();
            bool isAfk = idleMs >= AfkThresholdMs;
            string? fgProcess = GetForegroundProcessName();

            if (!isAfk && !string.IsNullOrEmpty(fgProcess))
            {
                db.RecordAppUsage(fgProcess, IntervalSeconds, 0);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.MainWindowHandle == IntPtr.Zero) continue;
                    var name = proc.ProcessName;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!seen.Add(name)) continue;

                    if (isAfk || !name.Equals(fgProcess, StringComparison.OrdinalIgnoreCase))
                    {
                        db.RecordAppUsage(name, 0, IntervalSeconds);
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
        timer.Stop();
        timer.Dispose();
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
