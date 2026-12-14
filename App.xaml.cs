using System.Threading;
using System.Windows;

namespace RemoteDeck;

public partial class App : Application
{
    private const string MutexName = "Local\\RemoteDeck_SingleInstance_Mutex";
    private const string WakeEventName = "Local\\RemoteDeck_SingleInstance_Wake";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // Another instance is already running (maybe in System Tray) -> wake it up and exit!
            try
            {
                using var wake = EventWaitHandle.OpenExisting(WakeEventName);
                wake.Set();
            }
            catch { }

            Shutdown();
            return;
        }

        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        _ = Task.Run(() =>
        {
            while (_wakeEvent != null && _wakeEvent.WaitOne())
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (MainWindow is MainWindow mw)
                        mw.BringToFrontFromTray();
                });
            }
        });

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _wakeEvent?.Dispose(); _wakeEvent = null; } catch { }
        try { _singleInstanceMutex?.ReleaseMutex(); _singleInstanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
