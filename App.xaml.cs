using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace PcHealthMonitor;

public partial class App : Application
{
    private Mutex? singleInstanceMutex;
    private EventWaitHandle? showWindowEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        const string mutexName = "LanternPC_SingleInstance_Mutex";
        const string eventName = "LanternPC_ShowWindow_Event";

        singleInstanceMutex = new Mutex(true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(eventName);
                existingEvent.Set();
            }
            catch { }

            Shutdown();
            return;
        }

        showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();

        Task.Run(() =>
        {
            while (showWindowEvent.WaitOne())
            {
                Dispatcher.Invoke(() =>
                {
                    if (MainWindow != null)
                    {
                        MainWindow.Show();
                        MainWindow.WindowState = WindowState.Normal;
                        MainWindow.Activate();
                    }
                });
            }
        });

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        singleInstanceMutex?.ReleaseMutex();
        singleInstanceMutex?.Dispose();
        showWindowEvent?.Dispose();
        base.OnExit(e);
    }
}
