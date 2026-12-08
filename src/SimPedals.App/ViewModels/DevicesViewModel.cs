using System.Collections.Immutable;
using System.Diagnostics;
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimPedals.App.Resources;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Settings;
using SimPedals.Windows.Dependencies;

namespace SimPedals.App.ViewModels;

/// <summary>
/// The Devices window: connected devices (use in games, groups, axis visibility, name, device report) and the
/// dependency section (vJoy / HidHide status, install, configure vJoy, unhide all). Device edits change the session's
/// WORKING settings (they mark it dirty); the main window's Save persists them.
/// </summary>
/// <remarks>
/// UI thread only; hot-plug and session events are re-posted through <see cref="IUiDispatcher.Post"/>. While the main
/// window saves, or an install/configure/unhide runs, edits and those commands are disabled. Call <see cref="Dispose"/>
/// when the window closes.
/// </remarks>
public sealed class DevicesViewModel : ObservableObject, IDisposable
{
    private readonly ConfigurationSession _session;
    private readonly IHidInput _input;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDependencyServices _services;
    private readonly MainViewModel _main;
    private readonly Action _onSessionChanged;
    private readonly Action<DeviceInfo> _onDeviceConnected;
    private readonly Action<string> _onDeviceDisconnected;
    private readonly PropertyChangedEventHandler _onMainChanged;

    private DependencyState _vjoy;
    private DependencyState _hidHide;
    private string? _message;
    private int _rebuildQueued;
    private bool _disposed;

    public DevicesViewModel(
        ConfigurationSession session,
        IHidInput input,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        IDependencyServices services,
        MainViewModel main)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _main = main ?? throw new ArgumentNullException(nameof(main));

        UnhideAllCommand = new AsyncRelayCommand(UnhideAllAsync, CanUnhideAll);
        InstallVJoyCommand = new AsyncRelayCommand(() => InstallAsync(DependencyManifest.VJoy), () => CanInstall(DependencyManifest.VJoy, _vjoy));
        InstallHidHideCommand = new AsyncRelayCommand(() => InstallAsync(DependencyManifest.HidHide), () => CanInstall(DependencyManifest.HidHide, _hidHide));
        ConfigureVJoyCommand = new AsyncRelayCommand(ConfigureVJoyAsync, () => !_main.IsBusy && _vjoy.Status == DependencyStatus.Installed);
        OpenVJoyManualPageCommand = new RelayCommand(() => _services.OpenManualPage(DependencyManifest.VJoy.ManualPage));
        OpenHidHideManualPageCommand = new RelayCommand(() => _services.OpenManualPage(DependencyManifest.HidHide.ManualPage));

        // Until the first probe finishes, show what the main window already knows.
        _vjoy = new DependencyState(main.VJoyStatus, null);
        _hidHide = new DependencyState(main.HidHideStatus, null);
        OnPropertyChanged(nameof(VJoyStatusText));
        OnPropertyChanged(nameof(HidHideStatusText));

        Rebuild();
        _onSessionChanged = QueueRebuild;
        _onDeviceConnected = _ => QueueRebuild();
        _onDeviceDisconnected = _ => QueueRebuild();
        _onMainChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsBusy)) NotifyCommands();
        };
        _session.Changed += _onSessionChanged;
        _input.DeviceConnected += _onDeviceConnected;
        _input.DeviceDisconnected += _onDeviceDisconnected;
        _main.PropertyChanged += _onMainChanged;
        Initialization = RefreshDependenciesAsync();
    }

    /// <summary>The first dependency probe (off the UI thread); completes when the status texts are up to date.</summary>
    public Task Initialization { get; }

    public ObservableCollection<DeviceRowViewModel> Devices { get; } = [];

    /// <summary>The groups of the working settings.</summary>
    public ObservableCollection<DeviceGroup> Groups { get; } = [];

    /// <summary>"(none)", the groups, "New group…" — the items of every row's group combo.</summary>
    public ObservableCollection<GroupChoice> GroupChoices { get; } = [];

    public IAsyncRelayCommand UnhideAllCommand { get; }
    public IAsyncRelayCommand InstallVJoyCommand { get; }
    public IAsyncRelayCommand InstallHidHideCommand { get; }
    public IAsyncRelayCommand ConfigureVJoyCommand { get; }
    public IRelayCommand OpenVJoyManualPageCommand { get; }
    public IRelayCommand OpenHidHideManualPageCommand { get; }

    /// <summary>"Installed v2.2.2", "Too old" or "Not installed".</summary>
    public string VJoyStatusText => StatusText(_vjoy);

    public string HidHideStatusText => StatusText(_hidHide);

    /// <summary>Last install / configure / unhide / export result (also shown as a banner in the main window where it matters), or null.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => !string.IsNullOrEmpty(_message);

    /// <summary>An exclusive operation (Save, install, configure, unhide, profile change) is running, in either window.</summary>
    public bool IsWorking => _main.IsBusy;

    /// <summary>Device edits are allowed: no exclusive operation is running.</summary>
    internal bool CanEdit => !_main.IsBusy;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Changed -= _onSessionChanged;
        _input.DeviceConnected -= _onDeviceConnected;
        _input.DeviceDisconnected -= _onDeviceDisconnected;
        _main.PropertyChanged -= _onMainChanged;
    }

    // ---- device edits (used by the rows) ----

    internal string? PromptText(string title, string initial) => _dialogs.PromptText(title, initial);

    internal void PostNotify(Action action) => _dispatcher.Post(action);

    internal void UpdateDevice(string key, Func<DeviceSettings, DeviceSettings> change) =>
        _session.UpdateGlobal(g => g with { Devices = g.Devices.SetItem(key, change(g.Devices.GetValueOrDefault(key) ?? NewDevice())) });

    /// <summary>Assigns the device to a group (null = none) and drops groups no device uses any more.</summary>
    internal void AssignGroup(string key, Guid? groupId) =>
        _session.UpdateGlobal(g => PruneGroups(WithDevice(g, key, d => d with { GroupId = groupId })));

    /// <summary>Asks for a name, creates the group and assigns the device to it.</summary>
    internal void CreateGroupFor(string key)
    {
        if (!CanEdit) return;
        var name = _dialogs.PromptText(Strings.PromptNewGroupTitle, Strings.NewGroupDefaultName)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var group = new DeviceGroup(Guid.NewGuid(), name);
        _session.UpdateGlobal(g => PruneGroups(WithDevice(g with { Groups = g.Groups.Add(group) }, key, d => d with { GroupId = group.Id })));
    }

    private static GlobalSettings WithDevice(GlobalSettings g, string key, Func<DeviceSettings, DeviceSettings> change) =>
        g with { Devices = g.Devices.SetItem(key, change(g.Devices.GetValueOrDefault(key) ?? NewDevice())) };

    private static GlobalSettings PruneGroups(GlobalSettings g)
    {
        var used = g.Devices.Values.Select(d => d.GroupId).OfType<Guid>().ToHashSet();
        var kept = g.Groups.RemoveAll(group => !used.Contains(group.Id));
        return ReferenceEquals(kept, g.Groups) ? g : g with { Groups = kept };
    }

    private static DeviceSettings NewDevice() => new(null, false, ImmutableDictionary<string, AxisSettings>.Empty, null, null);

    // ---- device report ----

    internal void ExportReport(DeviceRowViewModel row)
    {
        var fileName = ReportFileName(row.Device);
        var path = _dialogs.PickReportPath(fileName);
        if (path is null) return;
        try
        {
            File.WriteAllText(path, _services.CreateReport(row.Device));
            Message = string.Format(Strings.MessageExportDoneFormat, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = string.Format(Strings.MessageExportFailedFormat, e.Message);
        }
    }

    /// <summary><c>SimPedals-&lt;ProductName&gt;-&lt;VID&gt;_&lt;PID&gt;.json</c> with characters that are invalid in file names replaced.</summary>
    internal static string ReportFileName(DeviceInfo device)
    {
        var product = device.ProductName.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string([.. product.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c)]).Trim('_', '.');
        if (clean.Length == 0) clean = "Device";
        return $"SimPedals-{clean}-{device.VendorId:X4}_{device.ProductId:X4}.json";
    }

    // ---- dependencies ----

    private bool CanUnhideAll() => !_main.IsBusy && HasHiddenDevices();

    private bool HasHiddenDevices() => _hidHide.Status == DependencyStatus.Installed && !_session.SavedGlobal.HiddenByUs.IsEmpty;

    private bool CanInstall(PinnedInstaller installer, DependencyState state) => !_main.IsBusy && NeedsInstall(installer, state);

    private static bool NeedsInstall(PinnedInstaller installer, DependencyState state) =>
        state.Status != DependencyStatus.Installed && !DependencyInstaller.IsAcceptable(state.Version, installer);

    private async Task UnhideAllAsync()
    {
        if (!HasHiddenDevices()) return;
        using var op = _main.TryBeginOperation();
        if (op is null) return;
        {
            HideResult result;
            string? saveError = null;
            try
            {
                result = await Task.Run(_session.UnhideAll); // may show UAC
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SettingsUnavailableException)
            {
                result = HideResult.Applied; // hidden devices were released; only persisting HiddenByUs failed
                saveError = e.Message;
            }

            Notify(result switch
            {
                _ when saveError is not null => string.Format(Strings.MessageUnhideFailedSaveFormat, saveError),
                HideResult.Applied or HideResult.Unchanged => Strings.MessageUnhideDone,
                HideResult.Declined => Strings.MessageUnhideDeclined,
                HideResult.Failed => Strings.MessageUnhideFailed,
                _ => Strings.BannerHidHideNotInstalled,
            });
        }
    }

    private async Task InstallAsync(PinnedInstaller installer)
    {
        if (!NeedsInstall(installer, installer == DependencyManifest.VJoy ? _vjoy : _hidHide)) return;
        using var op = _main.TryBeginOperation();
        if (op is null) return;
        try
        {
            bool finished = false;
            var progress = new Progress<double>(p =>
            {
                if (!finished) Message = string.Format(Strings.MessageInstallProgressFormat, installer.Name, p); // a late report must not overwrite the result
            });
            var outcome = await Task.Run(() => _services.InstallAsync(installer, progress, CancellationToken.None));
            finished = true;
            switch (outcome)
            {
                case InstallOutcome.NotPinned:
                    Message = Strings.MessageInstallNotPinned;
                    break;
                case InstallOutcome.Installed:
                    await RefreshDependenciesAsync();
                    Notify(string.Format(Strings.MessageInstalledRestartFormat, installer.Name));
                    break;
                case InstallOutcome.RebootRequired:
                    await RefreshDependenciesAsync();
                    Notify(string.Format(Strings.MessageRebootRequiredFormat, installer.Name));
                    break;
                case InstallOutcome.Declined:
                    Message = string.Format(Strings.MessageInstallDeclinedFormat, installer.Name);
                    break;
                case InstallOutcome.HashMismatch:
                    Message = string.Format(Strings.MessageInstallHashMismatchFormat, installer.Name);
                    break;
                case InstallOutcome.DownloadFailed:
                    Message = string.Format(Strings.MessageInstallDownloadFailedFormat, installer.Name);
                    break;
                default:
                    Message = string.Format(Strings.MessageInstallFailedFormat, installer.Name);
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Trace.WriteLine($"SimPedals: installing {installer.Name} failed: {e}");
            Message = string.Format(Strings.MessageInstallFailedFormat, installer.Name);
        }
    }

    private async Task ConfigureVJoyAsync()
    {
        if (_vjoy.Status != DependencyStatus.Installed) return;
        using var op = _main.TryBeginOperation();
        if (op is null) return;
        try
        {
            var ok = await Task.Run(_services.ConfigureVJoyAsync);
            Message = !ok ? Strings.MessageVJoyConfigureFailed
                : _services.IsVJoyLive ? Strings.MessageVJoyConfigured
                : Strings.MessageVJoyConfiguredRestart;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Trace.WriteLine($"SimPedals: configuring vJoy failed: {e}");
            Message = Strings.MessageVJoyConfigureFailed;
        }
    }

    /// <summary>Detects both dependencies again and updates the top-bar status.</summary>
    private async Task RefreshDependenciesAsync()
    {
        // Loading vJoyInterface.dll and looking up the installations are blocking calls: keep them off the UI thread.
        (DependencyState VJoy, DependencyState HidHide)? probed = null;
        try
        {
            probed = await Task.Run(() => (_services.DetectVJoy(), _services.DetectHidHide()));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Trace.WriteLine($"SimPedals: probing vJoy / HidHide failed: {e}");
        }
        if (_disposed || probed is not { } state) return;
        _vjoy = state.VJoy;
        _hidHide = state.HidHide;
        PublishStatuses();
        NotifyCommands();
    }

    private void PublishStatuses()
    {
        _main.VJoyStatus = _vjoy.Status;
        _main.HidHideStatus = _hidHide.Status;
        OnPropertyChanged(nameof(VJoyStatusText));
        OnPropertyChanged(nameof(HidHideStatusText));
    }

    /// <summary>Shows a result in this window and as a banner in the main window.</summary>
    private void Notify(string message)
    {
        Message = message;
        _main.ShowBanner(message);
    }

    private static string StatusText(DependencyState state) => state.Status switch
    {
        DependencyStatus.Installed => state.Version is { } v
            ? string.Format(Strings.DependencyInstalledFormat, v.ToString(v.Build >= 0 ? 3 : 2))
            : Strings.DependencyInstalled,
        DependencyStatus.TooOld => Strings.DependencyTooOld,
        _ => Strings.DependencyNotInstalled,
    };

    private void NotifyCommands()
    {
        UnhideAllCommand.NotifyCanExecuteChanged();
        InstallVJoyCommand.NotifyCanExecuteChanged();
        InstallHidHideCommand.NotifyCanExecuteChanged();
        ConfigureVJoyCommand.NotifyCanExecuteChanged();
        NotifyEditingChanged();
    }

    private void NotifyEditingChanged()
    {
        foreach (var row in Devices) row.NotifyEditingChanged();
    }

    // ---- structure ----

    private void QueueRebuild()
    {
        if (Interlocked.Exchange(ref _rebuildQueued, 1) == 1) return;
        _dispatcher.Post(() =>
        {
            Volatile.Write(ref _rebuildQueued, 0);
            if (_disposed) return;
            Rebuild();
            UnhideAllCommand.NotifyCanExecuteChanged(); // HiddenByUs may have changed
        });
    }

    /// <summary>Rebuilds groups and device rows from the connected devices and the working settings, reusing existing rows.</summary>
    private void Rebuild()
    {
        var global = _session.WorkingGlobal;

        SyncList(Groups, global.Groups);
        var choices = new List<GroupChoice> { new(null, Strings.GroupNone) };
        choices.AddRange(global.Groups.Select(g => new GroupChoice(g.Id, g.Name)));
        choices.Add(new GroupChoice(null, Strings.GroupNew, IsNew: true));
        if (!GroupChoices.SequenceEqual(choices))
        {
            GroupChoices.Clear();
            foreach (var c in choices) GroupChoices.Add(c);
        }

        var existing = Devices.ToDictionary(d => d.Key);
        var rows = new List<DeviceRowViewModel>();
        foreach (var device in _input.Devices)
        {
            var row = existing.GetValueOrDefault(device.Key);
            if (row is null || !ReferenceEquals(row.Device, device) && !row.Device.Equals(device)) row = new DeviceRowViewModel(this, device);
            row.Update(global.Devices.GetValueOrDefault(device.Key));
            row.NotifyGroupsChanged();
            rows.Add(row);
        }
        SyncList(Devices, rows);
    }

    private static void SyncList<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        if (target.SequenceEqual(desired)) return;
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && Equals(target[i], desired[i])) continue;
            int existing = target.IndexOf(desired[i]);
            if (existing >= 0) target.Move(existing, i);
            else target.Insert(i, desired[i]);
        }
        while (target.Count > desired.Count) target.RemoveAt(target.Count - 1);
    }
}
