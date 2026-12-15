using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using PcHealthMonitor.Core;
using PcHealthMonitor.Data;
using PcHealthMonitor.Models;
using SkiaSharp;

namespace PcHealthMonitor;

public partial class MainWindow : Window
{
    private readonly HistoryDatabase db;
    private readonly DiagnosticsService diagnostics;
    private readonly ActivityTracker activityTracker;
    private readonly DispatcherTimer bgTimer;
    private readonly DispatcherTimer liveTimer;
    private bool isExiting;
    private bool isDarkTheme = true;

    public MainWindow()
    {
        InitializeComponent();

        db = new HistoryDatabase();
        diagnostics = new DiagnosticsService();
        activityTracker = new ActivityTracker(db);
        activityTracker.Start();

        TrayIcon.Icon = LoadIconResource("icons/green.ico");

        bgTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        bgTimer.Tick += async (_, _) => await RunDiagnosticsAndSaveAsync();
        bgTimer.Start();

        liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        liveTimer.Tick += async (_, _) =>
        {
            if (IsVisible)
            {
                var (cpu, ram, uptime) = await diagnostics.GetLiveMetricsAsync();
                QuickCpuText.Text = $"{cpu:F0}%";
                QuickRamText.Text = $"{ram:F0}%";
                QuickUptimeText.Text = $"{uptime:F1} ч";
                UpdateTrayIconByUptime(uptime);
            }
        };
        liveTimer.Start();

        Loaded += async (_, _) =>
        {
            SetWindowTitleBarTheme(isDarkTheme);
            StartupCheck.IsChecked = IsStartupEnabled();
            StartupCheck.Content = StartupCheck.IsChecked == true ? "Автозапуск: Вкл" : "Автозапуск: Выкл";
            if (Environment.GetCommandLineArgs().Contains("--minimized"))
                Hide();
            await RunDiagnosticsAndSaveAsync();
            RefreshAppsTables();
            RefreshResourcesGrid();
        };
    }

    private async Task RunDiagnosticsAndSaveAsync()
    {
        try
        {
            var report = await diagnostics.RunFullDiagnosticsAsync();
            db.SaveSnapshot(report);
            UpdateVerdictUi(report);
            RefreshCharts();
            GC.Collect(2, GCCollectionMode.Optimized);
        }
        catch (Exception ex)
        {
            LastCheckText.Text = $"Ошибка диагностики: {ex.Message}";
        }
    }

    private void UpdateVerdictUi(DiagnosticReport report)
    {
        LastCheckText.Text = $"Последняя проверка: {report.Timestamp:HH:mm:ss} • Фоновый мониторинг активен";
        ScoreText.Text = report.Score.ToString();
        VerdictTitleText.Text = report.VerdictTitle;
        VerdictSummaryText.Text = report.VerdictSummary;
        UptimeVerdictText.Text = report.UptimeVerdict;

        var accentColor = report.Score >= 90 ? Color.FromRgb(16, 185, 129)
            : report.Score >= 75 ? Color.FromRgb(59, 130, 246)
            : report.Score >= 50 ? Color.FromRgb(245, 158, 11)
            : Color.FromRgb(239, 68, 68);
        var accentBrush = new SolidColorBrush(accentColor);
        Resources["AccentBrush"] = accentBrush;
        ScoreBadge.Background = accentBrush;

        QuickCpuText.Text = $"{report.CpuLoadPercent:F0}%";
        QuickRamText.Text = $"{report.RamUsedPercent:F0}%";
        QuickUptimeText.Text = $"{report.UptimeHours:F1} ч";
        QuickErrorsText.Text = report.CriticalErrors24h.ToString();

        AdviceList.ItemsSource = report.IssuesAndAdvice.Count > 0
            ? report.IssuesAndAdvice
            : new List<string> { "Проблем не обнаружено. Система работает в штатном режиме." };

        DetailsGrid.ItemsSource = report.Metrics;

        TrayIcon.ToolTipText = $"Время работы: {report.UptimeHours:F1} ч";
        UpdateTrayIconByUptime(report.UptimeHours);

        if (report.RamTotalGb > 0)
        {
            string ramStatus = report.RamUsedPercent < 65 ? "Нормально" : report.RamUsedPercent < 85 ? "Повышено" : "Высокое";
            RamSummaryTitle.Text = $"Память: {report.RamUsedGb:F1} из {report.RamTotalGb:F0} ГБ ({report.RamUsedPercent:F0}%) - {ramStatus}";
            RamSummaryDetail.Text = report.RamUsedPercent < 65
                ? "Запас памяти достаточный, система работает свободно."
                : report.RamUsedPercent < 85
                    ? "Память заметно загружена, но критичной нехватки нет."
                    : "Память почти заполнена - закройте лишние тяжёлые программы.";
        }

        var todaySnapshots = db.GetSnapshots(1);
        if (todaySnapshots.Count > 0)
        {
            double avgScore = todaySnapshots.Average(s => s.Score);
            double avgCpu = todaySnapshots.Average(s => s.CpuLoad);
            double avgRam = todaySnapshots.Average(s => s.RamUsed);
            AvgScoreText.Text = $"{avgScore:F0}/100";
            AvgCpuText.Text = $"{avgCpu:F0}%";
            AvgRamText.Text = $"{avgRam:F0}%";
        }
    }

    private void RefreshCharts()
    {
        if (ChartsPeriodCombo?.SelectedItem is not ComboBoxItem item) return;
        int days = int.TryParse(item.Tag?.ToString(), out var d) ? d : 1;

        var snapshots = db.GetSnapshots(days);
        if (snapshots.Count == 0) return;

        var labels = snapshots.Select(s => days == 1 ? s.Timestamp.ToString("HH:mm") : s.Timestamp.ToString("dd.MM HH:mm")).ToArray();

        var labelColor = isDarkTheme ? SKColors.LightGray : SKColors.DimGray;
        var frameFill = isDarkTheme ? new SKColor(30, 30, 36) : new SKColor(255, 255, 255);

        ScoreChart.DrawMarginFrame = new DrawMarginFrame { Fill = new SolidColorPaint(frameFill) };
        ScoreChart.LegendTextPaint = new SolidColorPaint(labelColor);
        ScoreChart.Series = new ISeries[]
        {
            new LineSeries<int>
            {
                Name = "Балл здоровья",
                Values = snapshots.Select(s => s.Score).ToArray(),
                Stroke = new SolidColorPaint(new SKColor(16, 185, 129), 3),
                Fill = new SolidColorPaint(new SKColor(16, 185, 129, 45)),
                GeometrySize = 5,
                LineSmoothness = 0.5
            }
        };
        ScoreChart.XAxes = new[] { new Axis { Labels = labels, LabelsPaint = new SolidColorPaint(labelColor), TextSize = 11 } };
        ScoreChart.YAxes = new[] { new Axis { MinLimit = 0, MaxLimit = 100, LabelsPaint = new SolidColorPaint(labelColor), TextSize = 11 } };

        LoadChart.DrawMarginFrame = new DrawMarginFrame { Fill = new SolidColorPaint(frameFill) };
        LoadChart.LegendTextPaint = new SolidColorPaint(labelColor);
        LoadChart.Series = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "CPU %",
                Values = snapshots.Select(s => s.CpuLoad).ToArray(),
                Stroke = new SolidColorPaint(new SKColor(59, 130, 246), 2.5f),
                Fill = new SolidColorPaint(new SKColor(59, 130, 246, 35)),
                GeometrySize = 4,
                LineSmoothness = 0.5
            },
            new LineSeries<double>
            {
                Name = "RAM %",
                Values = snapshots.Select(s => s.RamUsed).ToArray(),
                Stroke = new SolidColorPaint(new SKColor(245, 158, 11), 2.5f),
                Fill = new SolidColorPaint(new SKColor(245, 158, 11, 35)),
                GeometrySize = 4,
                LineSmoothness = 0.5
            }
        };
        LoadChart.XAxes = new[] { new Axis { Labels = labels, LabelsPaint = new SolidColorPaint(labelColor), TextSize = 11 } };
        LoadChart.YAxes = new[] { new Axis { MinLimit = 0, MaxLimit = 100, LabelsPaint = new SolidColorPaint(labelColor), TextSize = 11 } };
    }

    private void RefreshAppsTables()
    {
        if (AppsPeriodCombo?.SelectedItem is not ComboBoxItem item) return;
        int days = int.TryParse(item.Tag?.ToString(), out var d) ? d : 1;

        AppsUnifiedGrid.ItemsSource = db.GetTopApps(days, sortByAfk: false, limit: 100);
    }

    private void RefreshResourcesGrid()
    {
        var list = diagnostics.GetTopResourceProcesses(30);
        ResourcesGrid.ItemsSource = list;
        var top3 = list.Take(3).Select(p => $"{p.Name} ({p.MemoryFormatted})");
        Top3ProcessesText.Text = top3.Any() ? string.Join("  •  ", top3) : "-";
    }

    private void RefreshResources_Click(object sender, RoutedEventArgs e) => RefreshResourcesGrid();

    private async void RunCheck_Click(object sender, RoutedEventArgs e)
    {
        LastCheckText.Text = "Выполняется диагностика...";
        await RunDiagnosticsAndSaveAsync();
        RefreshAppsTables();
        RefreshResourcesGrid();
    }

    private void PeriodCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshCharts();
        RefreshAppsTables();
    }

    private void StartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            key?.DeleteValue("LanternPC", false);

            if (StartupCheck.IsChecked == true)
            {
                StartupCheck.Content = "Автозапуск: Вкл";
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    var xmlPath = Path.Combine(Path.GetTempPath(), "LanternPC_Task.xml");
                    var userId = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                    var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{System.Security.SecurityElement.Escape(userId)}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{System.Security.SecurityElement.Escape(userId)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{System.Security.SecurityElement.Escape(exePath)}</Command>
      <Arguments>--minimized</Arguments>
    </Exec>
  </Actions>
</Task>";
                    File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
                    RunSchtasks($"/Create /TN \"LanternPC\" /XML \"{xmlPath}\" /F");
                    try { File.Delete(xmlPath); } catch { }
                }
            }
            else
            {
                StartupCheck.Content = "Автозапуск: Выкл";
                RunSchtasks("/Delete /TN \"LanternPC\" /F");
            }
        }
        catch { }
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            return RunSchtasks("/Query /TN \"LanternPC\"") == 0;
        }
        catch { return false; }
    }

    private static int RunSchtasks(string args)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = args,
            CreateNoWindow = true,
            UseShellExecute = false
        });
        proc?.WaitForExit(3000);
        return proc?.ExitCode ?? -1;
    }

    private void RefreshApps_Click(object sender, RoutedEventArgs e) => RefreshAppsTables();

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        isDarkTheme = !isDarkTheme;
        if (isDarkTheme)
        {
            Resources["WindowBg"] = new SolidColorBrush(Color.FromRgb(18, 18, 22));
            Resources["CardBg"] = new SolidColorBrush(Color.FromRgb(30, 30, 36));
            Resources["CardBorder"] = new SolidColorBrush(Color.FromRgb(45, 45, 54));
            Resources["SubCardBg"] = new SolidColorBrush(Color.FromRgb(38, 38, 48));
            Resources["TextPrimary"] = new SolidColorBrush(Color.FromRgb(243, 244, 246));
            Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(156, 163, 175));
            Resources["HeaderBg"] = new SolidColorBrush(Color.FromRgb(45, 45, 54));
            Resources["HeaderText"] = new SolidColorBrush(Colors.White);
            ThemeToggleBtn.Content = "🌙";
        }
        else
        {
            Resources["WindowBg"] = new SolidColorBrush(Color.FromRgb(243, 244, 246));
            Resources["CardBg"] = new SolidColorBrush(Colors.White);
            Resources["CardBorder"] = new SolidColorBrush(Color.FromRgb(209, 213, 219));
            Resources["SubCardBg"] = new SolidColorBrush(Color.FromRgb(243, 244, 246));
            Resources["TextPrimary"] = new SolidColorBrush(Color.FromRgb(17, 24, 39));
            Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(75, 85, 99));
            Resources["HeaderBg"] = new SolidColorBrush(Color.FromRgb(229, 231, 235));
            Resources["HeaderText"] = new SolidColorBrush(Color.FromRgb(17, 24, 39));
            ThemeToggleBtn.Content = "☀️";
        }
        SetWindowTitleBarTheme(isDarkTheme);
        RefreshCharts();
    }

    private void SetWindowTitleBarTheme(bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int useImmersiveDarkMode = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref useImmersiveDarkMode, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!isExiting)
        {
            e.Cancel = true;
            Hide();
            GC.Collect(2, GCCollectionMode.Optimized);
            return;
        }
        activityTracker.Dispose();
        bgTimer.Stop();
        liveTimer.Stop();
        TrayIcon.Dispose();
        base.OnClosing(e);
    }

    private async void TrayIcon_LeftClick(object sender, RoutedEventArgs e)
    {
        var (cpu, ram, uptime) = await diagnostics.GetLiveMetricsAsync();
        TrayIcon.ShowBalloonTip(
            "LanternPC",
            $"Балл: {ScoreText.Text}/100 | CPU: {cpu:F0}% | RAM: {ram:F0}% | Аптайм: {uptime:F1} ч",
            Hardcodet.Wpf.TaskbarNotification.BalloonIcon.Info);
    }

    private string currentTrayIconPath = string.Empty;

    private void UpdateTrayIconByUptime(double uptimeHours)
    {
        string path = uptimeHours < 4 ? "icons/green.ico"
            : uptimeHours < 12 ? "icons/blue.ico"
            : uptimeHours < 24 ? "icons/orange.ico"
            : "icons/red.ico";

        if (path == currentTrayIconPath) return;
        var icon = LoadIconResource(path);
        if (icon != null)
        {
            TrayIcon.Icon = icon;
            currentTrayIconPath = path;
        }
    }

    private static System.Drawing.Icon? LoadIconResource(string relativePath)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/{relativePath}", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo == null) return null;
            using var stream = streamInfo.Stream;
            return new System.Drawing.Icon(stream);
        }
        catch { return null; }
    }

    private void TrayIcon_DoubleClick(object sender, RoutedEventArgs e)
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void TrayOpen_Click(object sender, RoutedEventArgs e) => TrayIcon_DoubleClick(sender, e);

    private void TrayExit_Click(object sender, RoutedEventArgs e)
    {
        isExiting = true;
        Close();
    }
}
