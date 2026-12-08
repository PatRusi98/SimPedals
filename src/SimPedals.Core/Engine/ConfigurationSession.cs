using System.Collections.Concurrent;
using System.Collections.Immutable;
using SimPedals.Core.Mapping;
using SimPedals.Core.Model;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Engine;

/// <summary>Outcome of <see cref="ConfigurationSession.Save"/>. <paramref name="Hide"/> is Unchanged when the hider was not called.</summary>
public sealed record SaveResult(bool Saved, HideResult Hide, int RequiredVJoyDevices);

/// <summary>
/// The saved configuration (what games receive) and the working copy the user edits.
/// Edits only change the working copy; <see cref="Save"/> persists it and hands it to the <see cref="OutputEngine"/>.
/// Edits, Save, Discard and SwitchProfile are meant to be called from one (UI) thread; device events may
/// arrive on any thread.
/// </summary>
public sealed class ConfigurationSession
{
    private readonly ProfileManager _profiles;
    private readonly SettingsStore _store;
    private readonly OutputEngine _engine;
    private readonly IDeviceHider _hider;
    private readonly IHidInput _input;
    private readonly string _appPath;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, string> _seenInstanceIds = new(StringComparer.Ordinal);

    private GlobalSettings _savedGlobal;
    private GlobalSettings _workingGlobal;
    private Profile _savedProfile;
    private Profile _workingProfile;
    private bool _isDirty;

    /// <summary>
    /// Hidden set as of the last load/save, computed from the LastInstanceIds stored then (not from the
    /// in-memory ids patched by device events), so a device that reconnects with a new instance id is re-hidden.
    /// </summary>
    private HashSet<string> _hiddenBaseline;

    /// <summary>This session already asked HidHide to register the moved exe (whatever the outcome).</summary>
    private bool _registrationAttempted;

    /// <summary>Loads the default profile and global settings and applies them to the engine as they are on disk.</summary>
    /// <param name="appPath">Full path of the running SimPedals.exe (registered on HidHide's allow-list).</param>
    public ConfigurationSession(ProfileManager profiles, SettingsStore store, OutputEngine engine, IDeviceHider hider, IHidInput input, string appPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(appPath);
        _appPath = appPath;
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _hider = hider ?? throw new ArgumentNullException(nameof(hider));
        _input = input ?? throw new ArgumentNullException(nameof(input));

        _savedProfile = _workingProfile = _profiles.Default;
        _savedGlobal = _workingGlobal = _store.LoadGlobal();
        _hiddenBaseline = DesiredHiddenSet(_savedGlobal, []).ToHashSet(StringComparer.OrdinalIgnoreCase);

        _input.DeviceConnected += OnDeviceSeen;
        foreach (var device in _input.Devices) OnDeviceSeen(device);

        _engine.Apply(_savedGlobal, _savedProfile);
    }

    public GlobalSettings SavedGlobal => Volatile.Read(ref _savedGlobal);
    public GlobalSettings WorkingGlobal => Volatile.Read(ref _workingGlobal);
    public Profile SavedProfile => Volatile.Read(ref _savedProfile);
    public Profile WorkingProfile => Volatile.Read(ref _workingProfile);
    public bool IsDirty => Volatile.Read(ref _isDirty);

    /// <summary>vJoy devices the applied configuration needs but the engine could not acquire (see <see cref="OutputEngine.UnacquiredDevices"/>).</summary>
    public IReadOnlySet<uint> UnavailableVJoyDevices => _engine.UnacquiredDevices;

    /// <summary>Raised after the working or saved configuration changed through this session.</summary>
    public event Action? Changed;

    public void UpdateGlobal(Func<GlobalSettings, GlobalSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_sync)
        {
            var next = update(_workingGlobal) ?? throw new InvalidOperationException("Update returned null.");
            if (ReferenceEquals(next, _workingGlobal)) return;
            _workingGlobal = next;
            _isDirty = true;
        }
        Changed?.Invoke();
    }

    public void UpdateProfile(Func<Profile, Profile> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_sync)
        {
            var next = update(_workingProfile) ?? throw new InvalidOperationException("Update returned null.");
            if (next.Id != _workingProfile.Id) throw new InvalidOperationException("Use SwitchProfile to change the profile.");
            if (next.Name != _workingProfile.Name) throw new InvalidOperationException("Use ProfileManager.Rename to rename a profile.");
            if (ReferenceEquals(next, _workingProfile)) return;
            _workingProfile = next;
            _isDirty = true;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Assigns missing vJoy targets, persists profile and global settings, applies them to the engine and,
    /// only if the hidden set changed since the last save (a device's "Use in games" switch changed, or a used
    /// device reconnected with a new instance id), updates the hidden device set. Devices are also re-applied, once
    /// per session, when devices are hidden but this exe is not the one last registered on HidHide's allow-list
    /// (<see cref="GlobalSettings.RegisteredAppPath"/>; the portable exe was moved). If persisting fails or the
    /// profile no longer exists, nothing is applied and the session stays dirty.
    /// </summary>
    public SaveResult Save()
    {
        GlobalSettings global;
        Profile working;
        GlobalSettings savedBefore;
        lock (_sync)
        {
            global = WithSeenInstanceIds(_workingGlobal) with { DefaultProfileId = _profiles.Default.Id };
            working = _workingProfile;
            savedBefore = _savedGlobal;
        }

        // The profile may have been deleted through ProfileManager meanwhile.
        if (_profiles.Profiles.FirstOrDefault(p => p.Id == working.Id) is not { } current)
        {
            return new SaveResult(false, HideResult.Unchanged, 0);
        }

        // Keep a rename done through ProfileManager.Rename while this session held the profile.
        working = working with { Name = current.Name };

        var connected = _input.Devices;
        var profile = VJoyAssigner.AssignMissing(working, global, connected);
        int requiredVJoyDevices = VJoyAssigner.RequiredVJoyDevices(profile);

        try
        {
            _profiles.Update(profile);
            _store.SaveGlobal(global);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SettingsUnavailableException)
        {
            return new SaveResult(false, HideResult.Unchanged, requiredVJoyDevices);
        }
        profile = _profiles.Profiles.First(p => p.Id == profile.Id); // as normalized by ProfileManager

        _engine.Apply(global, profile);

        var hide = HideResult.Unchanged;
        var desired = DesiredHiddenSet(global, connected);
        bool setChanged = !_hiddenBaseline.SetEquals(desired);
        bool register = desired.Count > 0 && !_registrationAttempted && _hider.IsAvailable
            && !string.Equals(savedBefore.RegisteredAppPath, _appPath, StringComparison.OrdinalIgnoreCase);
        if (setChanged || register)
        {
            hide = _hider.ApplyHiddenSet(savedBefore.HiddenByUs, desired, forceRegister: register);
            if (hide is HideResult.Applied or HideResult.Unchanged)
            {
                global = global with
                {
                    HiddenByUs = [.. desired],
                    // Every run of the hider registers this exe; Unchanged means nothing ran.
                    RegisteredAppPath = hide == HideResult.Applied ? _appPath : global.RegisteredAppPath,
                };
                TrySaveGlobal(global);
            }
            // Also after Declined/Failed: the next Save does not ask again unless the set changes again
            // (or, for a moved exe, until SimPedals is started again).
            _hiddenBaseline = desired.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _registrationAttempted |= register;
        }

        lock (_sync)
        {
            _savedGlobal = _workingGlobal = WithSeenInstanceIds(global);
            _savedProfile = _workingProfile = profile;
            _isDirty = false;
        }
        Changed?.Invoke();
        return new SaveResult(true, hide, requiredVJoyDevices);
    }

    /// <summary>Throws away all unsaved edits.</summary>
    public void Discard()
    {
        lock (_sync)
        {
            _workingGlobal = _savedGlobal;
            _workingProfile = _savedProfile;
            _isDirty = false;
        }
        Changed?.Invoke();
    }

    /// <summary>Loads another profile and applies it to the engine immediately. Does not change the default profile.</summary>
    /// <exception cref="InvalidOperationException">There are unsaved changes (the UI must Save or Discard first).</exception>
    public void SwitchProfile(Guid id)
    {
        GlobalSettings global;
        Profile profile;
        lock (_sync)
        {
            if (_isDirty) throw new InvalidOperationException("Save or discard unsaved changes before switching profile.");
            profile = _profiles.Profiles.FirstOrDefault(p => p.Id == id)
                ?? throw new KeyNotFoundException($"Profile {id} not found.");
            _savedProfile = _workingProfile = profile;
            global = _savedGlobal;
        }
        _engine.Apply(global, profile);
        Changed?.Invoke();
    }

    /// <summary>
    /// Unhides every device SimPedals hid (explicit user action, not part of Save). On success HiddenByUs is
    /// cleared in memory and persisted immediately; a persistence error is thrown after the in-memory update.
    /// </summary>
    public HideResult UnhideAll()
    {
        var hiddenByUs = SavedGlobal.HiddenByUs;
        if (hiddenByUs.IsEmpty) return HideResult.Unchanged;

        var result = _hider.UnhideAll(hiddenByUs);
        if (result is not (HideResult.Applied or HideResult.Unchanged)) return result;

        GlobalSettings saved;
        lock (_sync)
        {
            _savedGlobal = saved = _savedGlobal with { HiddenByUs = [] };
            _workingGlobal = _workingGlobal with { HiddenByUs = [] };
        }
        Changed?.Invoke();
        _store.SaveGlobal(saved with { DefaultProfileId = _profiles.Default.Id });
        return result;
    }

    /// <summary>
    /// Instance ids that should be hidden: for every device used in games, its current instance id if
    /// connected, else the last seen one.
    /// </summary>
    private static List<string> DesiredHiddenSet(GlobalSettings global, IReadOnlyList<DeviceInfo> connected)
    {
        var result = new List<string>();
        foreach (var (key, device) in global.Devices.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (!device.UseInGames) continue;
            var instanceId = connected.FirstOrDefault(d => d.Key == key)?.InstanceId ?? device.LastInstanceId;
            if (instanceId is not null) result.Add(instanceId);
        }
        return result;
    }

    /// <summary>Writes the hidden set recorded after a successful hide; on failure it stays in memory and is written by the next Save.</summary>
    private void TrySaveGlobal(GlobalSettings global)
    {
        try
        {
            _store.SaveGlobal(global);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void OnDeviceSeen(DeviceInfo device)
    {
        _seenInstanceIds[device.Key] = device.InstanceId;
        lock (_sync)
        {
            _savedGlobal = WithSeenInstanceIds(_savedGlobal);
            _workingGlobal = WithSeenInstanceIds(_workingGlobal);
        }
    }

    /// <summary>Copies the last seen instance id of every known device into its settings (devices without settings are skipped).</summary>
    private GlobalSettings WithSeenInstanceIds(GlobalSettings global)
    {
        var devices = global.Devices;
        foreach (var (key, instanceId) in _seenInstanceIds)
        {
            if (devices.TryGetValue(key, out var settings) && settings.LastInstanceId != instanceId)
            {
                devices = devices.SetItem(key, settings with { LastInstanceId = instanceId });
            }
        }
        return ReferenceEquals(devices, global.Devices) ? global : global with { Devices = devices };
    }
}
