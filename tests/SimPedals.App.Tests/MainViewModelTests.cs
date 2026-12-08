using System.Collections.Immutable;
using SimPedals.App.Resources;
using SimPedals.App.Tests.Fakes;
using SimPedals.App.ViewModels;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;

namespace SimPedals.App.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SimPedalsAppTests-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly ProfileManager _profiles;
    private readonly FakeHidInput _input = new();
    private readonly FakeVJoyOutput _vjoy = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly ManualTimeProvider _time = new();
    private OutputEngine? _engine;

    public MainViewModelTests()
    {
        Directory.CreateDirectory(_root);
        _store = new SettingsStore(_root, Path.Combine(_root, "localappdata"));
        _profiles = new ProfileManager(_store);
    }

    public void Dispose()
    {
        _engine?.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private (MainViewModel Vm, ConfigurationSession Session) Create(IDeviceHider? hider = null)
    {
        _engine = new OutputEngine(_input, _vjoy);
        var session = new ConfigurationSession(_profiles, _store, _engine, hider ?? new FakeDeviceHider(), _input, @"C:\SimPedals\SimPedals.exe");
        var dispatcher = new InlineDispatcher();
        var vm = new MainViewModel(session, _profiles, _dialogs, dispatcher, new DashboardViewModel(session, _input, dispatcher, _time),
            DependencyStatus.Installed, DependencyStatus.NotInstalled, _time);
        return (vm, session);
    }

    private static void MakeDirty(ConfigurationSession session) =>
        session.UpdateProfile(p => p with
        {
            Axes = p.Axes.SetItem(Profile.AxisKey("DEV", "1:48#0"), new AxisProfileEntry(new AxisTuning(0, 100, ResponseCurve.Linear), null)),
        });

    /// <summary>Turns "Use in games" on for a (disconnected) device, so the next Save calls the hider.</summary>
    private static void MakeHideChange(ConfigurationSession session) =>
        session.UpdateGlobal(g => g with
        {
            Devices = g.Devices.SetItem("DEV", new DeviceSettings(null, true, ImmutableDictionary<string, AxisSettings>.Empty, null, @"HID\VID_0001\1")),
        });

    private static ProfileItemViewModel Item(MainViewModel vm, string name) => vm.Profiles.Single(p => p.Name == name);

    private Profile AddProfile(string name) => _profiles.Create(name);

    // ---- dirty / save ----

    [Fact]
    public void Edit_ThroughSession_MarksDirty()
    {
        var (vm, session) = Create();
        Assert.False(vm.IsDirty);

        MakeDirty(session);

        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task Save_ClearsDirty()
    {
        var (vm, session) = Create();
        MakeDirty(session);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.IsDirty);
        Assert.False(session.IsDirty);
        Assert.Null(vm.Banner);
    }

    [Fact]
    public async Task Save_RunsOffTheCallingThread_AndDisablesSaveWhileRunning()
    {
        var hider = new BlockingDeviceHider();
        var (vm, session) = Create(hider);
        MakeHideChange(session);
        int callingThread = Environment.CurrentManagedThreadId;

        var saving = vm.SaveCommand.ExecuteAsync(null);
        try
        {
            Assert.True(hider.Entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "Save did not reach the hider.");
            Assert.True(vm.IsBusy);
            Assert.False(vm.SaveCommand.CanExecute(null));
            Assert.False(vm.Dashboard.IsEditingEnabled);
        }
        finally
        {
            hider.Release.Set();
        }
        await saving;

        Assert.NotEqual(callingThread, hider.CallingThreadId);
        Assert.False(vm.IsBusy);
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.Dashboard.IsEditingEnabled);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task Save_NotSaved_ShowsBanner_AndStaysDirty()
    {
        var (vm, session) = Create();
        MakeDirty(session);

        // Writing global.json goes through global.json.tmp; holding it open makes the write fail.
        using (new FileStream(Path.Combine(_store.Directory, "global.json.tmp"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            await vm.SaveCommand.ExecuteAsync(null);
        }

        Assert.True(vm.IsDirty);
        Assert.Equal(Strings.BannerSaveFailed, vm.Banner);
    }

    [Theory]
    [InlineData(HideResult.Declined, nameof(Strings.BannerHideDeclined))]
    [InlineData(HideResult.Failed, nameof(Strings.BannerHideFailed))]
    [InlineData(HideResult.NotInstalled, nameof(Strings.BannerHidHideNotInstalled))]
    public async Task Save_HideNotApplied_ShowsBanner(HideResult result, string bannerResource)
    {
        var (vm, session) = Create(new FakeDeviceHider { Result = result });
        MakeHideChange(session);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.IsDirty);
        Assert.Equal(Strings.ResourceManager.GetString(bannerResource), vm.Banner);
    }

    [Fact]
    public async Task Save_Applied_ClearsEarlierBanner()
    {
        var (vm, session) = Create();
        vm.ShowBanner("old");
        MakeHideChange(session);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Null(vm.Banner);
    }

    /// <summary>Feeds axis DEV|X (device used in games, never connected) to <paramref name="target"/>.</summary>
    private static void FeedTo(ConfigurationSession session, VJoyTarget target)
    {
        session.UpdateGlobal(g => g with
        {
            Devices = g.Devices.SetItem("DEV", new DeviceSettings(null, true, ImmutableDictionary<string, AxisSettings>.Empty, null, null)),
        });
        session.UpdateProfile(p => p with
        {
            Axes = p.Axes.SetItem(Profile.AxisKey("DEV", "1:48#0"), new AxisProfileEntry(new AxisTuning(0, 100, ResponseCurve.Linear), target)),
        });
    }

    [Fact]
    public async Task Save_MoreThanEightAxes_ShowsConfigureBanner()
    {
        var (vm, session) = Create();
        FeedTo(session, new VJoyTarget(2, VJoyAxis.X));

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(string.Format(Strings.BannerMoreThanEightAxesFormat, 2), vm.Banner);
    }

    [Fact]
    public async Task Save_VJoyDeviceNotAcquired_ShowsBanner()
    {
        var (vm, session) = Create();
        _vjoy.FailAcquire.Add(1);
        FeedTo(session, new VJoyTarget(1, VJoyAxis.X));

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(string.Format(Strings.BannerVJoyDeviceUnavailableFormat, 1), vm.Banner);
    }

    [Fact]
    public async Task Save_SeveralProblems_ShowsEveryLine()
    {
        var (vm, session) = Create(new FakeDeviceHider { Result = HideResult.Declined });
        _vjoy.FailAcquire.Add(2);
        FeedTo(session, new VJoyTarget(2, VJoyAxis.X));
        MakeHideChange(session); // keeps "Use in games" on and adds an instance id to hide

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            string.Join(Environment.NewLine,
                Strings.BannerHideDeclined,
                string.Format(Strings.BannerMoreThanEightAxesFormat, 2),
                string.Format(Strings.BannerVJoyDeviceUnavailableFormat, 2)),
            vm.Banner);
    }

    [Fact]
    public void Start_VJoyDeviceNotAcquired_ShowsBanner()
    {
        _store.SaveGlobal(_store.LoadGlobal() with
        {
            Devices = ImmutableDictionary<string, DeviceSettings>.Empty
                .Add("DEV", new DeviceSettings(null, true, ImmutableDictionary<string, AxisSettings>.Empty, null, null)),
        });
        _profiles.Update(_profiles.Default with
        {
            Axes = _profiles.Default.Axes.SetItem(Profile.AxisKey("DEV", "1:48#0"),
                new AxisProfileEntry(new AxisTuning(0, 100, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.X))),
        });
        _vjoy.FailAcquire.Add(1);

        var (vm, _) = Create();

        Assert.Equal(string.Format(Strings.BannerVJoyDeviceUnavailableFormat, 1), vm.Banner);
    }

    [Fact]
    public void DismissBanner_ClearsIt()
    {
        var (vm, _) = Create();
        vm.ShowBanner("note");

        vm.DismissBannerCommand.Execute(null);

        Assert.Null(vm.Banner);
    }

    // ---- switching ----

    [Fact]
    public async Task Switch_WhenClean_DoesNotAsk()
    {
        AddProfile("B");
        var (vm, session) = Create();

        await vm.SwitchCommand.ExecuteAsync(Item(vm, "B"));

        Assert.Equal(0, _dialogs.ConfirmUnsavedCalls);
        Assert.Equal("B", vm.ActiveProfile.Name);
        Assert.Equal("B", session.WorkingProfile.Name);
    }

    [Fact]
    public async Task Switch_WhileDirty_Cancel_KeepsProfileAndEdits()
    {
        AddProfile("B");
        var (vm, session) = Create();
        MakeDirty(session);
        _dialogs.UnsavedAnswer = UnsavedChoice.Cancel;

        await vm.SwitchCommand.ExecuteAsync(Item(vm, "B"));

        Assert.Equal(1, _dialogs.ConfirmUnsavedCalls);
        Assert.Equal("Default", vm.ActiveProfile.Name);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task Switch_WhileDirty_Discard_Switches()
    {
        AddProfile("B");
        var (vm, session) = Create();
        MakeDirty(session);
        _dialogs.UnsavedAnswer = UnsavedChoice.Discard;

        await vm.SwitchCommand.ExecuteAsync(Item(vm, "B"));

        Assert.Equal("B", vm.ActiveProfile.Name);
        Assert.False(vm.IsDirty);
        Assert.Empty(_profiles.Default.Axes); // the edit was not saved
    }

    [Fact]
    public async Task Switch_WhileDirty_Save_SavesThenSwitches()
    {
        AddProfile("B");
        var (vm, session) = Create();
        MakeDirty(session);
        _dialogs.UnsavedAnswer = UnsavedChoice.Save;

        await vm.SwitchCommand.ExecuteAsync(Item(vm, "B"));

        Assert.Equal("B", vm.ActiveProfile.Name);
        Assert.Single(_profiles.Profiles.Single(p => p.Name == "Default").Axes);
    }

    [Fact]
    public void ActiveProfile_MarkedInList()
    {
        AddProfile("B");
        var (vm, _) = Create();

        Assert.True(Item(vm, "Default").IsActive);
        Assert.False(Item(vm, "B").IsActive);
    }

    // ---- delete ----

    [Fact]
    public async Task Delete_Asks_AndDeclined_KeepsProfile()
    {
        AddProfile("B");
        var (vm, _) = Create();
        _dialogs.DeleteAnswer = false;

        await vm.DeleteCommand.ExecuteAsync(Item(vm, "B"));

        Assert.Equal(["B"], _dialogs.DeleteQuestions);
        Assert.Contains(_profiles.Profiles, p => p.Name == "B");
        Assert.Contains(vm.Profiles, p => p.Name == "B");
    }

    [Fact]
    public async Task Delete_Confirmed_RemovesProfile()
    {
        AddProfile("B");
        var (vm, _) = Create();
        _dialogs.DeleteAnswer = true;

        await vm.DeleteCommand.ExecuteAsync(Item(vm, "B"));

        Assert.DoesNotContain(_profiles.Profiles, p => p.Name == "B");
        Assert.DoesNotContain(vm.Profiles, p => p.Name == "B");
    }

    [Fact]
    public async Task Delete_ActiveProfile_SwitchesToDefaultFirst()
    {
        AddProfile("B");
        var (vm, session) = Create();
        await vm.SwitchCommand.ExecuteAsync(Item(vm, "B"));
        _dialogs.DeleteAnswer = true;

        await vm.DeleteCommand.ExecuteAsync(Item(vm, "B"));

        Assert.Equal("Default", vm.ActiveProfile.Name);
        Assert.Equal("Default", session.WorkingProfile.Name);
        Assert.DoesNotContain(_profiles.Profiles, p => p.Name == "B");
    }

    [Fact]
    public async Task Delete_ActiveDefaultProfile_SwitchesToAnotherOne()
    {
        AddProfile("B");
        var (vm, session) = Create();
        _dialogs.DeleteAnswer = true;

        await vm.DeleteCommand.ExecuteAsync(Item(vm, "Default"));

        Assert.Equal("B", vm.ActiveProfile.Name);
        Assert.Equal("B", session.WorkingProfile.Name);
        Assert.Equal("B", _profiles.Default.Name);
        Assert.True(vm.ActiveProfile.IsDefault);
    }

    [Fact]
    public async Task Delete_ActiveDirty_Cancel_DeletesNothing()
    {
        AddProfile("B");
        var (vm, session) = Create();
        await vm.SwitchCommand.ExecuteAsync(Item(vm, "B"));
        MakeDirty(session);
        _dialogs.DeleteAnswer = true;
        _dialogs.UnsavedAnswer = UnsavedChoice.Cancel;

        await vm.DeleteCommand.ExecuteAsync(Item(vm, "B"));

        Assert.Contains(_profiles.Profiles, p => p.Name == "B");
        Assert.Equal("B", vm.ActiveProfile.Name);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public void Delete_LastProfile_CannotExecute()
    {
        var (vm, _) = Create();

        Assert.False(vm.DeleteCommand.CanExecute(Item(vm, "Default")));
    }

    // ---- rename / duplicate / new / default ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Rename_EmptyResult_DoesNothing(string? answer)
    {
        var (vm, _) = Create();
        _dialogs.TextAnswers.Enqueue(answer);

        vm.RenameCommand.Execute(Item(vm, "Default"));

        Assert.Single(_dialogs.Prompts);
        Assert.Equal("Default", _dialogs.Prompts[0].Initial);
        Assert.Equal("Default", _profiles.Default.Name);
        Assert.Equal("Default", vm.ActiveProfile.Name);
        Assert.Null(vm.Banner);
    }

    [Fact]
    public async Task Rename_Active_UpdatesHeader_AndSurvivesSave()
    {
        var (vm, session) = Create();
        _dialogs.TextAnswers.Enqueue("  Race  ");

        vm.RenameCommand.Execute(Item(vm, "Default"));
        MakeDirty(session);
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Race", _profiles.Default.Name);
        Assert.Equal("Race", vm.ActiveProfile.Name);
        Assert.Equal(string.Format(Strings.ProfileHeaderFormat, string.Format(Strings.DefaultMarkFormat, "Race")), vm.ProfileHeader);
    }

    [Fact]
    public void Duplicate_CreatesCopy()
    {
        var (vm, _) = Create();

        vm.DuplicateCommand.Execute(Item(vm, "Default"));

        var copyName = string.Format(Strings.DuplicateNameFormat, "Default");
        Assert.Contains(_profiles.Profiles, p => p.Name == copyName);
        Assert.Contains(vm.Profiles, p => p.Name == copyName);
        Assert.Equal("Default", vm.ActiveProfile.Name);
    }

    [Fact]
    public void NewProfile_CreatesProfileWithPromptedName_WithoutSwitching()
    {
        var (vm, _) = Create();
        _dialogs.TextAnswers.Enqueue("Rain");

        vm.NewProfileCommand.Execute(null);

        Assert.Equal((Strings.PromptNewProfileTitle, Strings.NewProfileDefaultName), _dialogs.Prompts.Single());
        Assert.Contains(vm.Profiles, p => p.Name == "Rain");
        Assert.Equal("Default", vm.ActiveProfile.Name);
    }

    [Fact]
    public async Task NewProfile_DrivesTheSameAxes_AsTheActiveProfile()
    {
        var (vm, session) = Create();
        session.UpdateProfile(p => p with
        {
            Axes = p.Axes.SetItem(Profile.AxisKey("DEV", "1:48#0"),
                new AxisProfileEntry(new AxisTuning(100, 900, ResponseCurve.Progressive), new VJoyTarget(1, VJoyAxis.Z))),
        });
        await vm.SaveCommand.ExecuteAsync(null);
        _dialogs.TextAnswers.Enqueue("Rain");

        vm.NewProfileCommand.Execute(null);

        var created = _profiles.Profiles.Single(p => p.Name == "Rain");
        Assert.Equal(
            new AxisProfileEntry(new AxisTuning(100, 900, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.Z)),
            Assert.Single(created.Axes).Value);
    }

    [Fact]
    public void NewProfile_Cancelled_CreatesNothing()
    {
        var (vm, _) = Create();
        _dialogs.TextAnswers.Enqueue(null);

        vm.NewProfileCommand.Execute(null);

        Assert.Single(_profiles.Profiles);
    }

    [Fact]
    public void SetDefault_MovesStar()
    {
        AddProfile("B");
        var (vm, _) = Create();
        Assert.True(Item(vm, "Default").IsDefault);

        vm.SetDefaultCommand.Execute(Item(vm, "B"));

        Assert.False(Item(vm, "Default").IsDefault);
        Assert.True(Item(vm, "B").IsDefault);
        Assert.Equal("B ★", Item(vm, "B").DisplayName);
        Assert.Equal("Default", Item(vm, "Default").DisplayName);
        Assert.Equal("B", _profiles.Default.Name);
        Assert.Equal(string.Format(Strings.ProfileHeaderFormat, "Default"), vm.ProfileHeader); // active is no longer the default
    }

    [Fact]
    public void ProfileOperationFailure_ShowsBanner()
    {
        var (vm, _) = Create();
        _dialogs.TextAnswers.Enqueue("Rain");
        var profilePath = Path.Combine(_store.Directory, "profiles", _profiles.Default.Id.ToString("D") + ".json.tmp");

        using (new FileStream(profilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            vm.RenameCommand.Execute(Item(vm, "Default"));
        }

        Assert.Equal(Strings.BannerProfileOperationFailed, vm.Banner);
        Assert.Equal("Default", vm.ActiveProfile.Name);
    }

    // ---- exit ----

    [Fact]
    public async Task ConfirmExit_WhenClean_DoesNotAsk()
    {
        var (vm, _) = Create();

        Assert.True(await vm.ConfirmExitAsync());
        Assert.Equal(0, _dialogs.ConfirmUnsavedCalls);
    }

    [Theory]
    [InlineData(UnsavedChoice.Cancel, false, true)]
    [InlineData(UnsavedChoice.Discard, true, false)]
    [InlineData(UnsavedChoice.Save, true, false)]
    public async Task ConfirmExit_WhenDirty_FollowsChoice(UnsavedChoice choice, bool expectExit, bool expectDirty)
    {
        var (vm, session) = Create();
        MakeDirty(session);
        _dialogs.UnsavedAnswer = choice;

        Assert.Equal(expectExit, await vm.ConfirmExitAsync());
        Assert.Equal(expectDirty, vm.IsDirty);
        Assert.Equal(choice == UnsavedChoice.Save, _profiles.Default.Axes.Count == 1);
    }

    [Fact]
    public async Task ConfirmExit_SaveFails_DoesNotExit()
    {
        var (vm, session) = Create();
        MakeDirty(session);
        _dialogs.UnsavedAnswer = UnsavedChoice.Save;

        bool exit;
        using (new FileStream(Path.Combine(_store.Directory, "global.json.tmp"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            exit = await vm.ConfirmExitAsync();
        }

        Assert.False(exit);
        Assert.Equal(Strings.BannerSaveFailed, vm.Banner);
    }

    // ---- top bar ----

    [Fact]
    public void ProfileHeader_ShowsStarForDefault()
    {
        var (vm, _) = Create();

        Assert.Equal("Profile: Default ★ ▾", vm.ProfileHeader);
    }

    [Fact]
    public void DependencyStatusTexts()
    {
        var (vm, _) = Create();

        Assert.Equal("vJoy ✔", vm.VJoyStatusText);
        Assert.Equal("HidHide ✖", vm.HidHideStatusText);

        vm.VJoyStatus = DependencyStatus.TooOld;
        Assert.Equal("vJoy ✖", vm.VJoyStatusText);
    }

    // ---- output errors ----

    [Fact]
    public void OutputErrors_AreThrottled()
    {
        var (vm, _) = Create();

        vm.ReportOutputError(new InvalidOperationException("first"));
        vm.ReportOutputError(new InvalidOperationException("second"));
        Assert.Equal(string.Format(Strings.BannerOutputErrorFormat, "first"), vm.Banner);

        _time.Advance(TimeSpan.FromSeconds(4.9));
        vm.ReportOutputError(new InvalidOperationException("third"));
        Assert.Equal(string.Format(Strings.BannerOutputErrorFormat, "first"), vm.Banner);

        _time.Advance(TimeSpan.FromSeconds(0.2));
        vm.ReportOutputError(new InvalidOperationException("fourth"));
        Assert.Equal(string.Format(Strings.BannerOutputErrorFormat, "fourth"), vm.Banner);
    }
}
