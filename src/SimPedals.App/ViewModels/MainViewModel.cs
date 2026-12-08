using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimPedals.App.Resources;
using SimPedals.Core.Engine;
using SimPedals.Core.Settings;

namespace SimPedals.App.ViewModels;

/// <summary>
/// The main window: top bar (profiles, Save, unsaved indicator, dependency status), a banner for non-modal messages
/// the dashboard and the axis editor. Profile renames, creation, duplication, deletion and the default go through
/// <see cref="ProfileManager"/>; switching, saving and discarding through <see cref="ConfigurationSession"/>.
/// </summary>
/// <remarks>
/// Meant to be used from the UI thread. <see cref="ConfigurationSession.Changed"/> may fire on other threads (Save runs
/// on the thread pool), so the view model reacts to it through <see cref="IUiDispatcher.Post"/>.
/// While <see cref="IsBusy"/> (a Save is running, possibly waiting for a UAC prompt) edits must not be made: the
/// commands here are disabled, and other views should bind their editing state to it.
/// </remarks>
public sealed class MainViewModel : ObservableObject
{
    /// <summary>At most one output error message per interval; the rest are dropped.</summary>
    internal static readonly TimeSpan OutputErrorInterval = TimeSpan.FromSeconds(5);

    private readonly ConfigurationSession _session;
    private readonly ProfileManager _profiles;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeProvider _time;
    private readonly object _errorGate = new();
    private DateTimeOffset? _lastOutputError;

    private ProfileItemViewModel _activeProfile = null!;
    private bool _isDirty;
    private bool _isBusy;
    private string? _banner;
    private DependencyStatus _vjoyStatus;
    private DependencyStatus _hidHideStatus;

    public MainViewModel(
        ConfigurationSession session,
        ProfileManager profiles,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        DashboardViewModel dashboard,
        DependencyStatus vjoyStatus,
        DependencyStatus hidHideStatus,
        TimeProvider? time = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        Dashboard = dashboard ?? throw new ArgumentNullException(nameof(dashboard));
        Editor = new AxisEditorViewModel(dashboard, dispatcher);
        _time = time ?? TimeProvider.System;
        _vjoyStatus = vjoyStatus;
        _hidHideStatus = hidHideStatus;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        NewProfileCommand = new RelayCommand(NewProfile, () => !IsBusy);
        RenameCommand = new RelayCommand<ProfileItemViewModel>(Rename, CanUse);
        DuplicateCommand = new RelayCommand<ProfileItemViewModel>(Duplicate, CanUse);
        SetDefaultCommand = new RelayCommand<ProfileItemViewModel>(SetDefault, p => CanUse(p) && !p.IsDefault);
        DeleteCommand = new AsyncRelayCommand<ProfileItemViewModel>(DeleteAsync, p => CanUse(p) && Profiles.Count > 1);
        SwitchCommand = new AsyncRelayCommand<ProfileItemViewModel>(SwitchAsync, CanUse);
        DismissBannerCommand = new RelayCommand(() => Banner = null);

        RefreshProfiles();
        IsDirty = _session.IsDirty;
        _session.Changed += () => _dispatcher.Post(RefreshFromSession);
        ShowUnavailableVJoyDevices();
    }

    /// <summary>All profiles, sorted by name.</summary>
    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];

    /// <summary>The profile being fed to vJoy and edited.</summary>
    public ProfileItemViewModel ActiveProfile
    {
        get => _activeProfile;
        private set
        {
            SetProperty(ref _activeProfile, value);
            OnPropertyChanged(nameof(ProfileHeader));
        }
    }

    /// <summary><c>Profile: &lt;name&gt; ★ ▾</c> (★ only when the active profile is the default).</summary>
    public string ProfileHeader => string.Format(Strings.ProfileHeaderFormat, ActiveProfile.DisplayName);

    /// <summary>There are unsaved changes ("● unsaved changes").</summary>
    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    /// <summary>
    /// An exclusive operation is running (see <see cref="TryBeginOperation"/>): a Save, profile change, install, unhide-all
    /// or vJoy configuration, possibly waiting for a UAC prompt.
    /// </summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            Dashboard.IsEditingEnabled = !value;
            NotifyCommands();
        }
    }

    /// <summary>Non-modal message under the top bar, or null.</summary>
    public string? Banner
    {
        get => _banner;
        private set => SetProperty(ref _banner, value);
    }

    public DependencyStatus VJoyStatus
    {
        get => _vjoyStatus;
        set
        {
            if (!SetProperty(ref _vjoyStatus, value)) return;
            OnPropertyChanged(nameof(VJoyStatusText));
            OnPropertyChanged(nameof(VJoyStatusToolTip));
        }
    }

    public DependencyStatus HidHideStatus
    {
        get => _hidHideStatus;
        set
        {
            if (!SetProperty(ref _hidHideStatus, value)) return;
            OnPropertyChanged(nameof(HidHideStatusText));
            OnPropertyChanged(nameof(HidHideStatusToolTip));
        }
    }

    public string VJoyStatusText => VJoyStatus == DependencyStatus.Installed ? Strings.VJoyInstalled : Strings.VJoyMissing;

    public string HidHideStatusText => HidHideStatus == DependencyStatus.Installed ? Strings.HidHideInstalled : Strings.HidHideMissing;

    public string VJoyStatusToolTip => StatusToolTip(VJoyStatus);

    public string HidHideStatusToolTip => StatusToolTip(HidHideStatus);

    public DashboardViewModel Dashboard { get; }

    /// <summary>Editor of the dashboard's selected axis; disabled with the dashboard while a Save runs.</summary>
    public AxisEditorViewModel Editor { get; }

    public IAsyncRelayCommand SaveCommand { get; }
    public IRelayCommand NewProfileCommand { get; }
    public IRelayCommand<ProfileItemViewModel> RenameCommand { get; }
    public IRelayCommand<ProfileItemViewModel> DuplicateCommand { get; }
    public IRelayCommand<ProfileItemViewModel> SetDefaultCommand { get; }
    public IAsyncRelayCommand<ProfileItemViewModel> DeleteCommand { get; }
    public IAsyncRelayCommand<ProfileItemViewModel> SwitchCommand { get; }
    public IRelayCommand DismissBannerCommand { get; }

    /// <summary>
    /// The app-wide operation gate. Returns a scope that holds <see cref="IsBusy"/> until disposed, or null when another
    /// operation is already running (the caller must then do nothing). Everything that changes the session or the
    /// machine (Save, Discard, profile changes, Exit, install, unhide-all, configure vJoy) goes through it, so they never
    /// overlap, whichever window started them. UI thread only.
    /// </summary>
    public IDisposable? TryBeginOperation()
    {
        if (IsBusy) return null;
        IsBusy = true;
        return new OperationScope(this);
    }

    private sealed class OperationScope(MainViewModel owner) : IDisposable
    {
        private MainViewModel? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } o) o.IsBusy = false;
        }
    }

    /// <summary>Shows a non-modal message under the top bar.</summary>
    public void ShowBanner(string message) => Banner = message;

    /// <summary>
    /// Reports an <see cref="OutputEngine.Error"/>. Safe to call from any thread; at most one message per
    /// <see cref="OutputErrorInterval"/> is shown, later ones within the interval are dropped.
    /// </summary>
    public void ReportOutputError(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var now = _time.GetUtcNow();
        lock (_errorGate)
        {
            if (_lastOutputError is { } last && now - last < OutputErrorInterval) return;
            _lastOutputError = now;
        }
        var message = string.Format(Strings.BannerOutputErrorFormat, error.Message);
        _dispatcher.Post(() => Banner = message);
    }

    /// <summary>Before exiting: asks Save / Discard / Cancel when dirty. False = stay running.</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        using var op = TryBeginOperation();
        if (op is null)
        {
            Banner = Strings.BannerBusy;
            return false;
        }
        return await ResolveUnsavedAsync();
    }

    private async Task SaveAsync()
    {
        using var op = TryBeginOperation();
        if (op is null) return;
        await SaveCoreAsync();
    }

    /// <summary>Saves off the UI thread (Save may wait for UAC) and shows the outcome; true if saved. The caller holds the operation gate.</summary>
    private async Task<bool> SaveCoreAsync()
    {
        var result = await Task.Run(_session.Save);
        RefreshFromSession();
        Banner = BannerFor(result);
        return result.Saved;
    }

    /// <summary>Every problem of a Save, one per line (hiding, vJoy devices to configure, vJoy devices not acquired); null if none.</summary>
    private string? BannerFor(SaveResult result)
    {
        if (!result.Saved) return Strings.BannerSaveFailed;
        var lines = new List<string>();
        var hide = result.Hide switch
        {
            HideResult.Declined => Strings.BannerHideDeclined,
            HideResult.Failed => Strings.BannerHideFailed,
            HideResult.NotInstalled when _session.SavedGlobal.Devices.Values.Any(d => d.UseInGames) => Strings.BannerHidHideNotInstalled,
            _ => null,
        };
        if (hide is not null) lines.Add(hide);
        if (result.RequiredVJoyDevices > 1) lines.Add(string.Format(Strings.BannerMoreThanEightAxesFormat, result.RequiredVJoyDevices));
        lines.AddRange(UnavailableVJoyDeviceLines());
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private IEnumerable<string> UnavailableVJoyDeviceLines() =>
        _session.UnavailableVJoyDevices.Order().Select(id => string.Format(Strings.BannerVJoyDeviceUnavailableFormat, id));

    /// <summary>After the configuration was applied without a Save (start, profile switch): shows vJoy devices that could not be acquired.</summary>
    private void ShowUnavailableVJoyDevices()
    {
        var lines = UnavailableVJoyDeviceLines().ToList();
        if (lines.Count > 0) Banner = string.Join(Environment.NewLine, lines);
    }

    /// <summary>When dirty, asks Save / Discard / Cancel and carries it out. True = go on.</summary>
    private async Task<bool> ResolveUnsavedAsync()
    {
        if (!_session.IsDirty) return true;
        switch (_dialogs.ConfirmUnsaved())
        {
            case UnsavedChoice.Save:
                return await SaveCoreAsync();
            case UnsavedChoice.Discard:
                _session.Discard();
                RefreshFromSession();
                return true;
            default:
                return false;
        }
    }

    private async Task SwitchAsync(ProfileItemViewModel? item)
    {
        if (!CanUse(item) || item.Id == _session.WorkingProfile.Id) return;
        using var op = TryBeginOperation();
        if (op is null) return;
        if (!await ResolveUnsavedAsync()) return;
        SwitchTo(item.Id);
    }

    private void SwitchTo(Guid id)
    {
        try
        {
            _session.SwitchProfile(id);
        }
        catch (KeyNotFoundException)
        {
            // Deleted meanwhile; the refresh below drops it from the list.
        }
        RefreshProfiles();
        RefreshFromSession();
        ShowUnavailableVJoyDevices();
    }

    private async Task DeleteAsync(ProfileItemViewModel? item)
    {
        if (!CanUse(item) || Profiles.Count <= 1) return;
        using var op = TryBeginOperation();
        if (op is null) return;
        if (!_dialogs.ConfirmDelete(item.Name)) return;

        if (item.Id == _session.WorkingProfile.Id)
        {
            // The profile being fed cannot disappear under the session: switch to the default first
            // (or, when deleting the default itself, to the profile that becomes the default).
            var target = _profiles.Default.Id != item.Id ? _profiles.Default : _profiles.Profiles.First(p => p.Id != item.Id);
            if (!await ResolveUnsavedAsync()) return;
            SwitchTo(target.Id);
            if (_session.WorkingProfile.Id == item.Id) return;
        }

        TryProfileOperation(() => _profiles.Delete(item.Id));
    }

    private void Rename(ProfileItemViewModel? item)
    {
        if (!CanUse(item)) return;
        using var op = TryBeginOperation();
        if (op is null) return;
        var name = _dialogs.PromptText(Strings.PromptRenameProfileTitle, item.Name)?.Trim();
        if (string.IsNullOrEmpty(name) || name == item.Name) return;
        TryProfileOperation(() => _profiles.Rename(item.Id, name));
    }

    private void Duplicate(ProfileItemViewModel? item)
    {
        if (!CanUse(item)) return;
        using var op = TryBeginOperation();
        if (op is null) return;
        TryProfileOperation(() => _profiles.Duplicate(item.Id, string.Format(Strings.DuplicateNameFormat, item.Name)));
    }

    private void SetDefault(ProfileItemViewModel? item)
    {
        if (!CanUse(item)) return;
        using var op = TryBeginOperation();
        if (op is null) return;
        TryProfileOperation(() => _profiles.SetDefault(item.Id));
    }

    private void NewProfile()
    {
        using var op = TryBeginOperation();
        if (op is null) return;
        var name = _dialogs.PromptText(Strings.PromptNewProfileTitle, Strings.NewProfileDefaultName)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        // Seeded from the profile being fed, so the new one drives the same axes before its first Save.
        TryProfileOperation(() => _profiles.Create(name, basedOn: _session.SavedProfile));
    }

    /// <summary>Runs a <see cref="ProfileManager"/> change; a failed write shows a banner instead of crashing.</summary>
    private void TryProfileOperation(Action operation)
    {
        try
        {
            operation();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SettingsUnavailableException)
        {
            Banner = Strings.BannerProfileOperationFailed;
        }
        finally
        {
            RefreshProfiles();
        }
    }

    private void RefreshFromSession()
    {
        IsDirty = _session.IsDirty;
        if (ActiveProfile.Id != _session.WorkingProfile.Id) RefreshProfiles();
    }

    /// <summary>Rebuilds <see cref="Profiles"/> from the manager, keeping existing item instances.</summary>
    private void RefreshProfiles()
    {
        var existing = Profiles.ToDictionary(p => p.Id);
        var defaultId = _profiles.Default.Id;
        var activeId = _session.WorkingProfile.Id;

        Profiles.Clear();
        foreach (var profile in _profiles.Profiles)
        {
            var item = existing.GetValueOrDefault(profile.Id) ?? new ProfileItemViewModel(profile.Id, profile.Name);
            item.Name = profile.Name;
            item.IsDefault = profile.Id == defaultId;
            item.IsActive = profile.Id == activeId;
            Profiles.Add(item);
        }

        ActiveProfile = Profiles.FirstOrDefault(p => p.IsActive)
            ?? new ProfileItemViewModel(activeId, _session.WorkingProfile.Name) { IsActive = true };
        NotifyCommands();
    }

    /// <summary>
    /// Profile commands are disabled while a Save runs on the thread pool: <see cref="ProfileManager"/> is not thread-safe
    /// and the session must not change under Save. The bodies check this too, as <c>Execute</c> does not.
    /// </summary>
    private bool CanUse([NotNullWhen(true)] ProfileItemViewModel? item) => item is not null && !IsBusy;

    private void NotifyCommands()
    {
        SaveCommand.NotifyCanExecuteChanged();
        NewProfileCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
        SetDefaultCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        SwitchCommand.NotifyCanExecuteChanged();
    }

    private static string StatusToolTip(DependencyStatus status) => status switch
    {
        DependencyStatus.Installed => Strings.StatusInstalled,
        DependencyStatus.TooOld => Strings.StatusTooOld,
        _ => Strings.StatusNotInstalled,
    };
}
