using System.Collections.Immutable;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;

namespace SimPedals.Core.Tests;

public sealed class ConfigurationSessionTests : IDisposable
{
    private const string A = "VID_0001&PID_0001&SN_A";
    private const string B = "VID_0002&PID_0002&SN_B";
    private const string Ax = "1:48#0";

    private static readonly VJoyTarget V1X = new(1, VJoyAxis.X);
    private static readonly VJoyTarget V1Y = new(1, VJoyAxis.Y);
    private const string AppPath = @"C:\Games\SimPedals\SimPedals.exe";

    private static readonly AxisTuning Range1000 = new(0, 1000, ResponseCurve.Linear);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SimPedalsTests-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly ProfileManager _profiles;
    private readonly FakeHidInput _input = new();
    private readonly FakeVJoyOutput _vjoy = new();
    private readonly FakeDeviceHider _hider = new();

    public ConfigurationSessionTests()
    {
        Directory.CreateDirectory(_root);
        _store = new SettingsStore(_root, Path.Combine(_root, "localappdata"));
        _profiles = new ProfileManager(_store);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Constructor_AppliesSavedConfigFromDisk_WithoutWriting()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var globalWritten = File.GetLastWriteTimeUtc(GlobalPath);
        var profileWritten = File.GetLastWriteTimeUtc(ProfilePath(_profiles.Default.Id));

        var session = NewSession();
        _input.RaiseSample(A, Ax, 250);

        Assert.Equal(0.25, _vjoy.Last(V1X));
        Assert.False(session.IsDirty);
        Assert.Equal(globalWritten, File.GetLastWriteTimeUtc(GlobalPath));
        Assert.Equal(profileWritten, File.GetLastWriteTimeUtc(ProfilePath(_profiles.Default.Id)));
    }

    [Fact]
    public void Edit_SetsDirty_AndDoesNotReachEngine()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var session = NewSession();
        int changed = 0;
        session.Changed += () => changed++;

        session.UpdateProfile(p => WithTuning(p, A, new AxisTuning(500, 1000, ResponseCurve.Linear)));
        _input.RaiseSample(A, Ax, 750);

        Assert.True(session.IsDirty);
        Assert.Equal(1, changed);
        Assert.Equal(0.75, _vjoy.Last(V1X)); // computed with the saved min 0, not the edited 500
        Assert.Equal(0, _profiles.Default.Axes[Key(A)].Tuning.RawMin);
    }

    [Fact]
    public void Save_AppliesToEngine_AndClearsDirty()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var session = NewSession();
        session.UpdateProfile(p => WithTuning(p, A, new AxisTuning(500, 1000, ResponseCurve.Linear)));
        int changed = 0;
        session.Changed += () => changed++;

        var result = session.Save();
        _input.RaiseSample(A, Ax, 750);

        Assert.Equal(new SaveResult(true, HideResult.Unchanged, 1), result);
        Assert.False(session.IsDirty);
        Assert.Equal(1, changed);
        Assert.Equal(0.5, _vjoy.Last(V1X));
        Assert.Same(session.SavedProfile, session.WorkingProfile);
        Assert.Equal(500, new ProfileManager(_store).Default.Axes[Key(A)].Tuning.RawMin);
    }

    [Fact]
    public void Save_KeepsRenameDoneThroughProfileManager()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var session = NewSession();
        _profiles.Rename(_profiles.Default.Id, "Renamed");

        session.UpdateProfile(p => WithTuning(p, A, new AxisTuning(500, 1000, ResponseCurve.Linear)));
        session.Save();

        var reloaded = new ProfileManager(_store).Default;
        Assert.Equal("Renamed", reloaded.Name);
        Assert.Equal(500, reloaded.Axes[Key(A)].Tuning.RawMin);
        Assert.Equal("Renamed", session.SavedProfile.Name);
        Assert.Equal("Renamed", session.WorkingProfile.Name);
    }

    [Fact]
    public void SwitchProfile_ReadsProfileFreshFromManager()
    {
        var other = _profiles.Create("Other");
        var session = NewSession();
        _profiles.Rename(other.Id, "Renamed");

        session.SwitchProfile(other.Id);

        Assert.Equal("Renamed", session.SavedProfile.Name);
    }

    [Fact]
    public void HidingAnAxis_ViaSave_WritesItsSafeValueOnce()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var session = NewSession();
        _input.RaiseSample(A, Ax, 800);
        _vjoy.Clear();

        session.UpdateGlobal(g => WithDevice(g, A, d => d with { Axes = d.Axes.SetItem(Ax, new AxisSettings(null, Hidden: true)) }));
        session.Save();
        _input.RaiseSample(A, Ax, 900);

        Assert.Equal([0.0], _vjoy.ValuesOf(V1X));
    }

    [Fact]
    public void Save_RehidesDeviceThatReconnectedWithNewInstanceId()
    {
        const string oldId = @"HID\A\OLD";
        const string newId = @"HID\A\NEW";
        _input.Connect(Device(A, oldId));
        Seed(Devices((A, true)));
        _store.SaveGlobal(_store.LoadGlobal() with
        {
            Devices = _store.LoadGlobal().Devices.SetItem(A, _store.LoadGlobal().Devices[A] with { LastInstanceId = oldId }),
            HiddenByUs = [oldId],
        });
        var session = NewSession();

        session.Save(); // same instance id: nothing to re-hide
        Assert.Empty(_hider.ApplyCalls);

        _input.Disconnect(A);
        _input.Connect(Device(A, newId));
        var result = session.Save();

        var call = Assert.Single(_hider.ApplyCalls);
        Assert.Equal([oldId], call.PreviouslyHidden);
        Assert.Equal([newId], call.Desired);
        Assert.Equal(HideResult.Applied, result.Hide);
        Assert.Equal([newId], _store.LoadGlobal().HiddenByUs);

        session.Save();
        Assert.Single(_hider.ApplyCalls);
    }

    [Fact]
    public void Save_WhenProfileWasDeleted_ReturnsNotSaved_AndStaysDirty()
    {
        var other = _profiles.Create("Other");
        var session = NewSession();
        session.SwitchProfile(other.Id);
        _profiles.Delete(other.Id);
        session.UpdateGlobal(g => g with { Groups = [new DeviceGroup(Guid.NewGuid(), "DIY")] });

        var result = session.Save();

        Assert.Equal(new SaveResult(false, HideResult.Unchanged, 0), result);
        Assert.True(session.IsDirty);
        Assert.Empty(_store.LoadGlobal().Groups);
    }

    [Fact]
    public void UpdateProfile_RejectsNameChange()
    {
        var session = NewSession();

        Assert.Throws<InvalidOperationException>(() => session.UpdateProfile(p => p with { Name = "Other" }));
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void UnhideAll_WithNothingHidden_ReturnsUnchangedWithoutCallingHider()
    {
        var session = NewSession();

        Assert.Equal(HideResult.Unchanged, session.UnhideAll());
        Assert.Empty(_hider.UnhideAllCalls);
    }

    [Fact]
    public void Save_CallsHiderOnlyWhenUseInGamesSetChanges()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false)));
        var session = NewSession();

        session.UpdateGlobal(g => WithDevice(g, A, d => d with { Name = "Pedals" }));
        var renamed = session.Save();

        Assert.Empty(_hider.ApplyCalls);
        Assert.Equal(HideResult.Unchanged, renamed.Hide);

        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = true }));
        var enabled = session.Save();
        session.Save();

        var call = Assert.Single(_hider.ApplyCalls);
        Assert.Empty(call.PreviouslyHidden);
        Assert.Equal([InstanceOf(A)], call.Desired);
        Assert.Equal(HideResult.Applied, enabled.Hide);
    }

    [Fact]
    public void Save_Hiding_RecordsTheRegisteredAppPath()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false)));
        var session = NewSession();

        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = true }));
        session.Save();

        Assert.Equal(AppPath, _store.LoadGlobal().RegisteredAppPath);
        Assert.Equal(AppPath, session.SavedGlobal.RegisteredAppPath);
    }

    [Fact]
    public void Save_ExeMoved_RegistersTheNewPath_EvenIfTheHiddenSetIsUnchanged()
    {
        _input.Connect(Device(A));
        SeedHidden([A], registeredAppPath: @"D:\Old place\SimPedals.exe");
        var session = NewSession();

        var result = session.Save();

        var call = Assert.Single(_hider.ApplyCalls);
        Assert.True(call.ForceRegister);
        Assert.Equal([InstanceOf(A)], call.PreviouslyHidden);
        Assert.Equal([InstanceOf(A)], call.Desired);
        Assert.Equal(HideResult.Applied, result.Hide);
        Assert.Equal(AppPath, _store.LoadGlobal().RegisteredAppPath);

        session.Save();
        Assert.Single(_hider.ApplyCalls);
    }

    [Fact]
    public void Save_SettingsWithoutRegisteredPath_RegistersOnce()
    {
        _input.Connect(Device(A));
        SeedHidden([A], registeredAppPath: null);
        var session = NewSession();

        session.Save();
        session.Save();

        Assert.True(Assert.Single(_hider.ApplyCalls).ForceRegister);
        Assert.Equal(AppPath, _store.LoadGlobal().RegisteredAppPath);
    }

    [Fact]
    public void Save_SamePath_IgnoringCase_DoesNotRegisterAgain()
    {
        _input.Connect(Device(A));
        SeedHidden([A], registeredAppPath: AppPath.ToUpperInvariant());
        var session = NewSession();

        Assert.Equal(HideResult.Unchanged, session.Save().Hide);
        Assert.Empty(_hider.ApplyCalls);
    }

    [Fact]
    public void Save_NothingHidden_DoesNotRegister()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false)));
        var session = NewSession();

        session.Save();

        Assert.Empty(_hider.ApplyCalls);
        Assert.Null(_store.LoadGlobal().RegisteredAppPath);
    }

    [Fact]
    public void Save_HidHideNotInstalled_DoesNotTryToRegister()
    {
        _input.Connect(Device(A));
        SeedHidden([A], registeredAppPath: null);
        _hider.IsAvailable = false;
        _hider.Result = HideResult.NotInstalled;
        var session = NewSession();

        Assert.Equal(HideResult.Unchanged, session.Save().Hide);
        Assert.Empty(_hider.ApplyCalls);
    }

    [Fact]
    public void Save_RegistrationDeclined_IsNotAskedAgainUntilRestart()
    {
        _input.Connect(Device(A));
        SeedHidden([A], registeredAppPath: @"D:\Old place\SimPedals.exe");
        _hider.Result = HideResult.Declined;
        var session = NewSession();

        Assert.Equal(HideResult.Declined, session.Save().Hide);
        session.Save();

        Assert.Single(_hider.ApplyCalls);
        Assert.Equal(@"D:\Old place\SimPedals.exe", _store.LoadGlobal().RegisteredAppPath);

        _hider.Result = HideResult.Applied;
        NewSession().Save(); // next start asks again
        Assert.Equal(2, _hider.ApplyCalls.Count);
        Assert.Equal(AppPath, _store.LoadGlobal().RegisteredAppPath);
    }

    [Fact]
    public void Save_HiderDeclined_StillSavesAndReportsDeclined()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false)));
        _hider.Result = HideResult.Declined;
        var session = NewSession();

        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = true }));
        var result = session.Save();

        Assert.Equal(HideResult.Declined, result.Hide);
        Assert.True(result.Saved);
        Assert.False(session.IsDirty);
        Assert.True(_store.LoadGlobal().Devices[A].UseInGames);
        Assert.Empty(_store.LoadGlobal().HiddenByUs);
        Assert.Empty(session.SavedGlobal.HiddenByUs);
    }

    [Fact]
    public void Save_HiderApplied_PersistsHiddenByUs_AndPassesItAsPreviouslyHidden()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false)));
        var session = NewSession();

        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = true }));
        session.Save();

        Assert.Equal([InstanceOf(A)], _store.LoadGlobal().HiddenByUs);

        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = false }));
        session.Save();

        Assert.Equal(2, _hider.ApplyCalls.Count);
        Assert.Equal([InstanceOf(A)], _hider.ApplyCalls[1].PreviouslyHidden);
        Assert.Empty(_hider.ApplyCalls[1].Desired);
        Assert.Empty(_store.LoadGlobal().HiddenByUs);
    }

    [Fact]
    public void Save_UsesLastInstanceIdForDisconnectedDevices()
    {
        _input.Connect(Device(A));
        _input.Connect(Device(B));
        Seed(Devices((A, false), (B, false)));
        var session = NewSession();
        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = true }));
        session.Save();

        _input.Disconnect(A);
        session.UpdateGlobal(g => WithDevice(g, B, d => d with { UseInGames = true }));
        session.Save();

        Assert.Equal(2, _hider.ApplyCalls.Count);
        Assert.Equal([InstanceOf(A), InstanceOf(B)], _hider.ApplyCalls[1].Desired.Order());
        Assert.Equal(InstanceOf(A), _store.LoadGlobal().Devices[A].LastInstanceId);
    }

    [Fact]
    public void SeenDevice_UpdatesLastInstanceId_WithoutDirty()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false), (B, false)));
        var session = NewSession();

        Assert.Equal(InstanceOf(A), session.SavedGlobal.Devices[A].LastInstanceId);
        Assert.Equal(InstanceOf(A), session.WorkingGlobal.Devices[A].LastInstanceId);

        _input.Connect(Device(B, instanceId: @"HID\NEW\2"));

        Assert.Equal(@"HID\NEW\2", session.SavedGlobal.Devices[B].LastInstanceId);
        Assert.Equal(@"HID\NEW\2", session.WorkingGlobal.Devices[B].LastInstanceId);
        Assert.False(session.IsDirty);
        Assert.Null(_store.LoadGlobal().Devices[B].LastInstanceId);

        session.Save();

        Assert.Equal(@"HID\NEW\2", _store.LoadGlobal().Devices[B].LastInstanceId);
    }

    [Fact]
    public void Save_PersistFailure_ReturnsNotSaved_KeepsDirty_AndAppliesNothing()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var session = NewSession();
        session.UpdateProfile(p => WithTuning(p, A, new AxisTuning(500, 1000, ResponseCurve.Linear)));
        session.UpdateGlobal(g => WithDevice(g, A, d => d with { Name = "Pedals" }));
        Directory.Delete(_store.Directory, recursive: true); // writes now fail with DirectoryNotFoundException

        var result = session.Save();
        _input.RaiseSample(A, Ax, 750);

        Assert.False(result.Saved);
        Assert.Equal(HideResult.Unchanged, result.Hide);
        Assert.True(session.IsDirty);
        Assert.Equal(0.75, _vjoy.Last(V1X)); // engine still runs the old configuration
        Assert.Empty(_hider.ApplyCalls);
        Assert.Equal(0, session.SavedProfile.Axes[Key(A)].Tuning.RawMin);
    }

    [Fact]
    public void Discard_RestoresSaved()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var session = NewSession();
        session.UpdateProfile(p => WithTuning(p, A, new AxisTuning(500, 1000, ResponseCurve.Linear)));
        session.UpdateGlobal(g => WithDevice(g, A, d => d with { Name = "Pedals" }));
        int changed = 0;
        session.Changed += () => changed++;

        session.Discard();

        Assert.False(session.IsDirty);
        Assert.Equal(1, changed);
        Assert.Same(session.SavedProfile, session.WorkingProfile);
        Assert.Same(session.SavedGlobal, session.WorkingGlobal);
        Assert.Equal(0, session.WorkingProfile.Axes[Key(A)].Tuning.RawMin);
        Assert.Null(session.WorkingGlobal.Devices[A].Name);
    }

    [Fact]
    public void SwitchProfile_WhenDirty_Throws()
    {
        var other = _profiles.Create("Other");
        var session = NewSession();
        session.UpdateGlobal(g => g with { Groups = [new DeviceGroup(Guid.NewGuid(), "DIY")] });

        Assert.Throws<InvalidOperationException>(() => session.SwitchProfile(other.Id));
    }

    [Fact]
    public void SwitchProfile_WhenClean_LoadsAndAppliesThatProfile_WithoutChangingDefault()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, true)), (A, Range1000, V1X));
        var defaultId = _profiles.Default.Id;
        var other = _profiles.Create("Other");
        _profiles.Update(other with { Axes = other.Axes.Add(Key(A), new AxisProfileEntry(Range1000, V1Y)) });
        var session = NewSession();
        int changed = 0;
        session.Changed += () => changed++;

        session.SwitchProfile(other.Id);
        _vjoy.Clear();
        _input.RaiseSample(A, Ax, 400);

        Assert.Equal(other.Id, session.SavedProfile.Id);
        Assert.Same(session.SavedProfile, session.WorkingProfile);
        Assert.Equal((V1Y, 0.4), Assert.Single(_vjoy.SetAxisCalls));
        Assert.Equal(1, changed);
        Assert.Equal(defaultId, _profiles.Default.Id);
        Assert.Equal(defaultId, _store.LoadGlobal().DefaultProfileId);
    }

    [Fact]
    public void NewDevice_IsNotFedOrHiddenUntilEnabledAndSaved()
    {
        var session = NewSession();
        var device = Device(B);
        _input.Connect(device);
        _vjoy.Clear();

        _input.RaiseSample(B, Ax, 500);
        var plain = session.Save();
        _input.RaiseSample(B, Ax, 600);

        Assert.Empty(_vjoy.SetAxisCalls);
        Assert.Empty(_hider.ApplyCalls);
        Assert.Equal(0, plain.RequiredVJoyDevices);

        session.UpdateGlobal(g => g with
        {
            Devices = g.Devices.SetItem(B, new DeviceSettings(null, true, ImmutableDictionary<string, AxisSettings>.Empty, null, null)),
        });
        _input.RaiseSample(B, Ax, 700);
        Assert.Empty(_vjoy.SetAxisCalls); // enabled but not saved yet

        var saved = session.Save();
        _input.RaiseSample(B, Ax, 800);

        Assert.Equal(new SaveResult(true, HideResult.Applied, 1), saved);
        Assert.Equal(V1X, session.SavedProfile.Axes[Key(B)].Target);
        Assert.Equal(0.8, _vjoy.Last(V1X));
        Assert.Equal([InstanceOf(B)], Assert.Single(_hider.ApplyCalls).Desired);
    }

    [Fact]
    public void UnhideAll_ClearsAndPersistsHiddenByUs_OnApplied()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false)));
        var session = NewSession();
        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = true }));
        session.Save();

        var result = session.UnhideAll();

        Assert.Equal(HideResult.Applied, result);
        Assert.Equal([InstanceOf(A)], Assert.Single(_hider.UnhideAllCalls));
        Assert.Empty(session.SavedGlobal.HiddenByUs);
        Assert.Empty(session.WorkingGlobal.HiddenByUs);
        Assert.Empty(_store.LoadGlobal().HiddenByUs);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void UnhideAll_Declined_KeepsHiddenByUs()
    {
        _input.Connect(Device(A));
        Seed(Devices((A, false)));
        var session = NewSession();
        session.UpdateGlobal(g => WithDevice(g, A, d => d with { UseInGames = true }));
        session.Save();
        _hider.Result = HideResult.Declined;

        var result = session.UnhideAll();

        Assert.Equal(HideResult.Declined, result);
        Assert.Equal([InstanceOf(A)], session.SavedGlobal.HiddenByUs);
        Assert.Equal([InstanceOf(A)], _store.LoadGlobal().HiddenByUs);
    }

    private ConfigurationSession NewSession() =>
        new(_profiles, _store, new OutputEngine(_input, _vjoy), _hider, _input, AppPath);

    private void Seed(ImmutableDictionary<string, DeviceSettings> devices, params (string Device, AxisTuning Tuning, VJoyTarget? Target)[] axes)
    {
        _profiles.Update(_profiles.Default with
        {
            Axes = axes.ToImmutableDictionary(a => Key(a.Device), a => new AxisProfileEntry(a.Tuning, a.Target)),
        });
        // As a previous Save leaves them: when devices are hidden, this exe was registered with HidHide.
        _store.SaveGlobal(_store.LoadGlobal() with { Devices = devices, RegisteredAppPath = devices.Values.Any(d => d.UseInGames) ? AppPath : null });
    }

    /// <summary>Devices used in games and hidden by an earlier Save, registered with <paramref name="registeredAppPath"/>.</summary>
    private void SeedHidden(string[] keys, string? registeredAppPath)
    {
        Seed(Devices([.. keys.Select(k => (k, true))]));
        _store.SaveGlobal(_store.LoadGlobal() with
        {
            HiddenByUs = [.. keys.Select(InstanceOf)],
            RegisteredAppPath = registeredAppPath,
        });
    }

    private string GlobalPath => Path.Combine(_store.Directory, "global.json");

    private string ProfilePath(Guid id) => Path.Combine(_store.Directory, "profiles", id.ToString("D") + ".json");

    /// <summary>Devices as a previous Save leaves them: used devices have their instance id recorded.</summary>
    private static ImmutableDictionary<string, DeviceSettings> Devices(params (string Key, bool UseInGames)[] devices) =>
        devices.ToImmutableDictionary(
            d => d.Key,
            d => new DeviceSettings(null, d.UseInGames, ImmutableDictionary<string, AxisSettings>.Empty, null, d.UseInGames ? InstanceOf(d.Key) : null));

    private static DeviceInfo Device(string key, string? instanceId = null) =>
        new(key, instanceId ?? InstanceOf(key), 1, 1, key, null, "loc", [new AxisInfo(Ax, 1, 0x30, "X", 0, 1000)]);

    private static string InstanceOf(string key) => $@"HID\{key}\7&1";

    private static string Key(string device) => Profile.AxisKey(device, Ax);

    private static Profile WithTuning(Profile p, string device, AxisTuning tuning) =>
        p with { Axes = p.Axes.SetItem(Key(device), p.Axes[Key(device)] with { Tuning = tuning }) };

    private static GlobalSettings WithDevice(GlobalSettings g, string key, Func<DeviceSettings, DeviceSettings> change) =>
        g with { Devices = g.Devices.SetItem(key, change(g.Devices[key])) };
}
