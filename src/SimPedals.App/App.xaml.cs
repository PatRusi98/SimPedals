using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using SimPedals.App.Lifetime;
using SimPedals.App.Resources;
using SimPedals.App.Tray;
using SimPedals.App.ViewModels;
using SimPedals.App.Views;
using SimPedals.App.Views.Services;
using SimPedals.Core.Engine;
using SimPedals.Core.Settings;
using SimPedals.Windows.Hid;
using SimPedals.Windows.HidHide;
using SimPedals.Windows.VJoy;

namespace SimPedals.App;

/// <summary>
/// Composition root: settings (Retry / Exit when unreadable), HID input, vJoy, HidHide, output engine, session,
/// safe-state file and watchdog, main window and tray icon; shutdown and crash handling.
/// </summary>
public partial class App : System.Windows.Application
{
    private readonly SingleInstance _instance;
    private HidInput? _input;
    private OutputEngine? _engine;
    private SafeStateFile? _safeState;
    private ShutdownCoordinator? _shutdown;
    private string? _settingsDirectory;
    private MainViewModel? _vm;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private bool _exiting;
    private bool _exitPending;
    private int _crashed;

    internal App(SingleInstance instance)
    {
        _instance = instance ?? throw new ArgumentNullException(nameof(instance));
    }

    private sealed record LoadedSettings(SettingsStore Store, ProfileManager Profiles, ConfigurationSession Session, SafeStateFile SafeState);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var exePath = Environment.ProcessPath ?? throw new InvalidOperationException("The executable path is unknown.");
        var dialogs = new DialogService(ActiveWindow);

        _input = new HidInput(TimeSpan.FromSeconds(1));
        var vjoy = VJoyOutput.TryCreate(out var vjoyError);
        if (vjoyError is not null) Trace.WriteLine($"SimPedals: vJoy unavailable: {vjoyError}");
        var hidHide = HidHideCli.TryCreate(exePath);
        IDeviceHider hider = hidHide is not null ? hidHide : NullDeviceHider.Instance;

        _engine = new OutputEngine(_input, vjoy is not null ? vjoy : NullVJoyOutput.Instance);
        _engine.Applied += () => _safeState?.Write(_engine.CurrentSafeValues);

        var loaded = SettingsLoader.Load(() => LoadSettings(hider, exePath), dialogs);
        if (loaded is null)
        {
            _exiting = true;
            Shutdown(0);
            return;
        }

        _settingsDirectory = loaded.Store.Directory;
        _safeState = loaded.SafeState;
        _safeState.Write(_engine.CurrentSafeValues);
        _shutdown = new ShutdownCoordinator(_engine, _safeState.MarkCleanShutdown);
        WatchdogMode.Start(exePath, loaded.Store.Directory);
        _input.Start();

        var dispatcher = new WpfUiDispatcher(Dispatcher);
        _vm = new MainViewModel(
            loaded.Session,
            loaded.Profiles,
            dialogs,
            dispatcher,
            new DashboardViewModel(loaded.Session, _input, dispatcher),
            DependencyStatuses.ForVJoy(vjoy is not null, vjoy?.IsAvailable == true, vjoy?.DriverVersion),
            DependencyStatuses.ForHidHide(hidHide is not null));
        if (loaded.Store.UsedFallback) _vm.ShowBanner(string.Format(Strings.SettingsFallbackNoticeFormat, loaded.Store.Directory));
        _engine.Error += _vm.ReportOutputError;

        var services = new DependencyServices(exePath, _input, _engine, loaded.Session, vjoy);
        var session = loaded.Session;
        var devicesInput = _input;
        _window = new MainWindow(_vm, () => new DevicesViewModel(session, devicesInput, dialogs, dispatcher, services, _vm));
        _window.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true; // closing the window keeps SimPedals feeding vJoy from the tray
            _window.Hide();
        };
        _tray = new TrayIcon(_vm, ShowMainWindow, () => _ = ExitAsync());
        _instance.ListenForActivation(() => Dispatcher.BeginInvoke(ShowMainWindow));
        _window.Show();
    }

    /// <summary>Settings, profiles, runtime safe-state file and session; repeated on Retry after <see cref="SettingsUnavailableException"/>.</summary>
    private LoadedSettings LoadSettings(IDeviceHider hider, string exePath)
    {
        var store = new SettingsStore(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var profiles = new ProfileManager(store);
        var safeState = new SafeStateFile(store.Directory, Environment.ProcessId);
        safeState.Reset();
        _safeState = safeState; // the session applies the saved configuration on construction: persist those safe values
        var session = new ConfigurationSession(profiles, store, _engine!, hider, _input!, exePath);
        return new LoadedSettings(store, profiles, session, safeState);
    }

    /// <summary>The window a modal dialog should belong to: the active one (main or Devices window), else the main window.</summary>
    private Window? ActiveWindow() =>
        Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible) ?? _window;

    private void ShowMainWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>Tray "Exit": asks Save / Discard / Cancel when there are unsaved changes, then shuts down.</summary>
    private async Task ExitAsync()
    {
        if (_exiting || _exitPending || _vm is null) return;
        _exitPending = true;
        try
        {
            if (_vm.IsDirty || _vm.IsBusy) ShowMainWindow(); // the busy message is a banner in the main window
            if (!await _vm.ConfirmExitAsync()) return;
        }
        finally
        {
            _exitPending = false;
        }
        _exiting = true;
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _exiting = true; // log off / shut down: no questions, unsaved changes are dropped
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            // Every step runs even if an earlier one throws, so the tray icon is always removed.
            ExitCleanup.RunAll(StopOutput, () => _engine?.Dispose(), () => _input?.Dispose(), () => _tray?.Dispose());
        }
        finally
        {
            base.OnExit(e);
        }
    }

    /// <summary>Safe values to every fed axis and relinquish (once); marks a clean shutdown only if that raised no error.</summary>
    private void StopOutput()
    {
        if (_shutdown is not null) _shutdown.Shutdown();
        else _engine?.Shutdown();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        HandleCrash(e.Exception, exitApp: true);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        HandleCrash(e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()), exitApp: false);

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        HandleCrash(e.Exception, exitApp: true);
    }

    /// <summary>
    /// Stops the output first (a game must never keep the last pedal value), then writes the crash log and, unless the
    /// runtime is terminating anyway, tells the user and exits. Runs once.
    /// </summary>
    private void HandleCrash(Exception error, bool exitApp)
    {
        if (Interlocked.Exchange(ref _crashed, 1) == 1) return;
        try
        {
            StopOutput();
        }
        catch (Exception stopError)
        {
            // Crash path: keep going to the log whatever failed here.
            Trace.WriteLine($"SimPedals: stopping the output after a crash failed: {stopError}");
        }

        var logDirectory = _settingsDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimPedals");
        var log = CrashLog.Write(logDirectory, error, DateTime.Now);
        if (!exitApp) return;

        Dispatcher.BeginInvoke(() =>
        {
            _exiting = true;
            System.Windows.MessageBox.Show(
                log is null ? Strings.CrashMessageNoLog : string.Format(Strings.CrashMessageFormat, log),
                Strings.CrashTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        });
    }
}
