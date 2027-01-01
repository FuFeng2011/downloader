using System.Threading;
using System.Windows;
using System.Windows.Threading;
using FufengNext.Models;
using FufengNext.Services;

namespace FufengNext;

public partial class App : Application
{
    Mutex? _instanceMutex;
    DownloadCoordinator? _coordinator;
    EventWaitHandle? _showSignal;
    BrowserBridge? _bridge;
    CancellationTokenSource? _showListenerStop;
    const string ShowSignalName = "FufengNext.ShowWindow";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Any(a => a.StartsWith(BrowserBridge.ExtensionOrigin, StringComparison.OrdinalIgnoreCase)))
        {
            NativeMessagingHost.Run();
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            try { MessageBox.Show("刚才的操作没有完成。" + DownloadErrors.Describe(args.Exception), "扶风下载器", MessageBoxButton.OK, MessageBoxImage.Warning); } catch { }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => { try { _coordinator?.ShutdownAndSave(); } catch { } };
        bool created;
        _instanceMutex = new Mutex(true, "FufengNext.SingleInstance", out created);
        if (!created)
        {
            try { using var signal = EventWaitHandle.OpenExisting(ShowSignalName); signal.Set(); } catch { }
            Shutdown(); return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        try
        {
            AppPaths.EnsureDataDirectory();
            try { BrowserRegistration.StageExtension(); } catch { /* Keep the previous staged files; the settings page shows the reason. */ }
            var settings = JsonFiles.Load(AppPaths.SettingsFile, () => new AppSettings());
            bool legacyDir = AppPaths.MigrateLegacyDownloadSettings(settings);
            settings.MaxConcurrentTasks = Math.Clamp(settings.MaxConcurrentTasks, 1, 32);
            settings.MaxConnectionsPerTask = Math.Clamp(settings.MaxConnectionsPerTask, 1, 64);
            settings.BtMaxConnections = Math.Clamp(settings.BtMaxConnections, 16, 128);
            settings.TrashRetentionDays = Math.Clamp(settings.TrashRetentionDays, 1, 3650);
            if (settings.FirstRun || legacyDir) { settings.FirstRun = false; try { JsonFiles.Save(AppPaths.SettingsFile, settings); } catch { } }
            ThemeManager.Apply(true);
            if (settings.AutoStart) { try { StartupManager.Apply(true); } catch { } }
            _coordinator = new DownloadCoordinator(settings);
            var window = new MainWindow(_coordinator, _coordinator.Settings.Clone());
            _bridge = new BrowserBridge(_coordinator);
            window.SniffBridge = _bridge;
            _bridge.Requested += incoming => window.Dispatcher.BeginInvoke(() => window.AcceptBrowserRequest(incoming));
            _bridge.Start();
            if (_coordinator.Settings.BrowserTakeoverEnabled)
            {
                try { BrowserRegistration.Apply(true); } catch { }
            }
            MainWindow = window;
            if (!e.Args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase))) window.Show();
            _coordinator.Start();
            _showListenerStop = new CancellationTokenSource();
            var token = _showListenerStop.Token;
            _ = Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (_showSignal.WaitOne(500)) window.Dispatcher.BeginInvoke(window.ShowFromBackground);
                    }
                    catch { break; }
                }
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show("扶风下载器启动时遇到问题。" + DownloadErrors.Describe(ex), "扶风下载器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _showListenerStop?.Cancel(); _showSignal?.Set(); } catch { }
        try { _coordinator?.ShutdownAndSave(); _coordinator?.Dispose(); } catch { }
        try { _bridge?.Dispose(); } catch { }
        try { _showSignal?.Dispose(); _showListenerStop?.Dispose(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); _instanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
