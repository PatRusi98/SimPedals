using System.Collections.Immutable;
using SimPedals.App.Tests.Fakes;
using SimPedals.App.ViewModels;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;
using SimPedals.Windows.Dependencies;

namespace SimPedals.App.Tests;

public sealed partial class DevicesViewModelTests : IDisposable
{
    private const string AxisX = "1:48#0";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SimPedalsDevTests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHidInput _input = new();
    private readonly FakeDeviceHider _hider = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeServices _services = new();
    private OutputEngine? _engine;
    private BlockingDeviceHider? _blocking;

    public void Dispose()
    {
        _engine?.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class FakeServices : IDependencyServices
    {
        public DependencyState VJoy { get; set; } = new(DependencyStatus.NotInstalled, null);
        public DependencyState HidHide { get; set; } = new(DependencyStatus.NotInstalled, null);
        public bool IsVJoyLive { get; set; } = true;
        public InstallOutcome Outcome { get; set; } = InstallOutcome.NotPinned;
        public Action? OnInstall { get; set; }
        public TaskCompletionSource<InstallOutcome>? InstallGate { get; set; }
        public Exception? InstallError { get; set; }
        public Exception? ConfigureError { get; set; }
        public List<int> DetectThreads { get; } = [];
        public bool ConfigureResult { get; set; } = true;
        public List<string> Installed { get; } = [];
        public int ConfigureCalls { get; private set; }
        public List<string> OpenedPages { get; } = [];

        public DependencyState DetectVJoy()
        {
            lock (DetectThreads) DetectThreads.Add(Environment.CurrentManagedThreadId);
            return VJoy;
        }

        public DependencyState DetectHidHide() => HidHide;

        public Task<InstallOutcome> InstallAsync(PinnedInstaller installer, IProgress<double>? progress, CancellationToken ct)
        {
            Installed.Add(installer.Name);
            OnInstall?.Invoke();
            if (InstallError is not null) throw InstallError;
            return InstallGate?.Task ?? Task.FromResult(Outcome);
        }

        public Task<bool> ConfigureVJoyAsync()
        {
            ConfigureCalls++;
            if (ConfigureError is not null) throw ConfigureError;
            return Task.FromResult(ConfigureResult);
        }

        public string CreateReport(DeviceInfo device) => "{\"product\":\"" + device.ProductName + "\"}";
        public void OpenManualPage(string url) => OpenedPages.Add(url);
    }

    private static DeviceInfo Device(string key, string name = "CSL Pedals", string? serial = null) => new(
        key, @"HID\" + key, 0x0EB7, 0x1839, name, serial, "loc-" + key,
        [new AxisInfo(AxisX, 1, 48, "X axis", 0, 4095), new AxisInfo("1:49#0", 1, 49, "Y axis", 0, 65535)]);

    private (DevicesViewModel Vm, ConfigurationSession Session, MainViewModel Main) Create(params DeviceInfo[] devices)
    {
        Directory.CreateDirectory(_root);
        var store = new SettingsStore(_root, Path.Combine(_root, "localappdata"));
        var profiles = new ProfileManager(store);
        foreach (var d in devices) _input.Connect(d);
        _engine = new OutputEngine(_input, new FakeVJoyOutput());
        var session = new ConfigurationSession(profiles, store, _engine, _blocking is null ? _hider : _blocking, _input, @"C:\SimPedals\SimPedals.exe");
        var dispatcher = new InlineDispatcher();
        var main = new MainViewModel(session, profiles, _dialogs, dispatcher,
            new DashboardViewModel(session, _input, dispatcher), DependencyStatus.NotInstalled, DependencyStatus.NotInstalled);
        var vm = new DevicesViewModel(session, _input, _dialogs, dispatcher, _services, main);
        vm.Initialization.GetAwaiter().GetResult(); // statuses are probed off the UI thread; wait for them
        return (vm, session, main);
    }

    [Fact]
    public void Rows_ShowIdentityWithSerialOrUsbPort()
    {
        var (vm, _, _) = Create(Device("A", serial: "SN42"), Device("B"));

        Assert.Equal("VID 0EB7 · PID 1839 · serial SN42", vm.Devices[0].Identity);
        Assert.Equal("VID 0EB7 · PID 1839 · USB port loc-B", vm.Devices[1].Identity);
        Assert.Equal(["X axis", "Y axis"], vm.Devices[0].Axes.Select(a => a.Name));
    }

    [Fact]
    public void TogglingUseInGames_MarksDirty()
    {
        var (vm, session, _) = Create(Device("A"));
        Assert.False(session.IsDirty);

        vm.Devices[0].UseInGames = true;

        Assert.True(session.IsDirty);
        Assert.True(session.WorkingGlobal.Devices["A"].UseInGames);
        Assert.True(vm.Devices[0].UseInGames);
    }

    [Fact]
    public void AxisHideToggle_HidesAndShowsTheAxis()
    {
        var (vm, session, _) = Create(Device("A"));

        vm.Devices[0].Axes[0].ToggleHiddenCommand.Execute(null);
        Assert.True(session.WorkingGlobal.Devices["A"].Axes[AxisX].Hidden);
        Assert.True(vm.Devices[0].Axes[0].IsHidden);

        vm.Devices[0].Axes[0].ToggleHiddenCommand.Execute(null);
        Assert.False(session.WorkingGlobal.Devices["A"].Axes[AxisX].Hidden);
    }

    [Fact]
    public void NewGroup_IsCreatedAndAssigned()
    {
        var (vm, session, _) = Create(Device("A"));
        _dialogs.TextAnswers.Enqueue(" DIY ");

        vm.Devices[0].SelectedGroup = vm.GroupChoices.Single(c => c.IsNew);

        var group = Assert.Single(session.WorkingGlobal.Groups);
        Assert.Equal("DIY", group.Name);
        Assert.Equal(group.Id, session.WorkingGlobal.Devices["A"].GroupId);
        Assert.Equal(group.Id, vm.Devices[0].GroupId);
        Assert.Equal(["(none)", "DIY", "New group…"], vm.GroupChoices.Select(c => c.Name));
        Assert.Equal(group.Id, vm.Devices[0].SelectedGroup?.Id);
    }

    [Fact]
    public void NewGroup_CancelledPrompt_ChangesNothing()
    {
        var (vm, session, _) = Create(Device("A"));
        _dialogs.TextAnswers.Enqueue(null);

        vm.Devices[0].SelectedGroup = vm.GroupChoices.Single(c => c.IsNew);

        Assert.Empty(session.WorkingGlobal.Groups);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void EmptyGroups_AreRemovedWhenNoDeviceUsesThem()
    {
        var (vm, session, _) = Create(Device("A"), Device("B"));
        _dialogs.TextAnswers.Enqueue("G");
        vm.Devices[0].SelectedGroup = vm.GroupChoices.Single(c => c.IsNew);
        var id = session.WorkingGlobal.Groups.Single().Id;
        vm.Devices[1].SelectedGroup = vm.GroupChoices.Single(c => c.Id == id);

        vm.Devices[0].SelectedGroup = vm.GroupChoices.First(c => !c.IsNew && c.Id is null);
        Assert.Single(session.WorkingGlobal.Groups); // B still uses it

        vm.Devices[1].GroupId = null;
        Assert.Empty(session.WorkingGlobal.Groups);
        Assert.Empty(vm.Groups);
    }

    [Fact]
    public void Rename_UsesProductNameAsDefault()
    {
        var (vm, session, _) = Create(Device("A"));
        _dialogs.TextAnswers.Enqueue("Brake box");
        vm.Devices[0].RenameCommand.Execute(null);
        Assert.Equal("Brake box", vm.Devices[0].Name);

        _dialogs.TextAnswers.Enqueue("CSL Pedals");
        vm.Devices[0].RenameCommand.Execute(null);
        Assert.Null(session.WorkingGlobal.Devices["A"].Name);
        Assert.Equal("CSL Pedals", vm.Devices[0].Name);
    }

    [Fact]
    public async Task EditsAreIgnoredWhileMainWindowSaves()
    {
        _blocking = new BlockingDeviceHider();
        var (vm, session, main) = Create(Device("A"));
        vm.Devices[0].UseInGames = true;
        var save = main.SaveCommand.ExecuteAsync(null);
        Assert.True(_blocking.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(main.IsBusy);

        vm.Devices[0].UseInGames = false;
        vm.Devices[0].Axes[0].ToggleHiddenCommand.Execute(null);

        Assert.False(vm.Devices[0].RenameCommand.CanExecute(null));
        Assert.True(vm.Devices[0].UseInGames);
        Assert.False(vm.Devices[0].Axes[0].IsHidden);
        _blocking.Release.Set();
        await save;
        Assert.True(session.WorkingGlobal.Devices["A"].UseInGames);
        Assert.True(vm.Devices[0].RenameCommand.CanExecute(null));
    }

    [Fact]
    public async Task UnhideAll_CallsHiderAndShowsBanner()
    {
        _services.HidHide = new(DependencyStatus.Installed, null);
        var (vm, session, main) = Create(Device("A"));
        vm.Devices[0].UseInGames = true;
        await Task.Run(session.Save);
        Assert.False(session.SavedGlobal.HiddenByUs.IsEmpty);
        vm.UnhideAllCommand.NotifyCanExecuteChanged();
        Assert.True(vm.UnhideAllCommand.CanExecute(null));

        await vm.UnhideAllCommand.ExecuteAsync(null);

        Assert.Single(_hider.UnhideAllCalls);
        Assert.Equal(@"HID\A", Assert.Single(_hider.UnhideAllCalls[0]));
        Assert.Equal("Devices are visible to games again.", main.Banner);
        Assert.False(vm.UnhideAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task UnhideAll_Declined_ShowsBanner()
    {
        _services.HidHide = new(DependencyStatus.Installed, null);
        var (vm, session, main) = Create(Device("A"));
        vm.Devices[0].UseInGames = true;
        await Task.Run(session.Save);
        _hider.Result = HideResult.Declined;

        await vm.UnhideAllCommand.ExecuteAsync(null);

        Assert.Equal("Devices were not unhidden (administrator permission was declined).", main.Banner);
        Assert.False(session.SavedGlobal.HiddenByUs.IsEmpty);
    }

    [Fact]
    public void UnhideAll_DisabledWithoutHiddenDevicesOrHidHide()
    {
        var (vm, _, _) = Create(Device("A"));
        Assert.False(vm.UnhideAllCommand.CanExecute(null)); // nothing hidden, HidHide missing
    }

    [Fact]
    public void InstallButtons_DisabledWhenAcceptableVersionPresent()
    {
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));
        _services.HidHide = new(DependencyStatus.NotInstalled, null);
        var (vm, _, _) = Create();

        Assert.False(vm.InstallVJoyCommand.CanExecute(null));
        Assert.True(vm.InstallHidHideCommand.CanExecute(null));
        Assert.Equal("Installed v2.2.2", vm.VJoyStatusText);
        Assert.Equal("Not installed", vm.HidHideStatusText);
    }

    [Fact]
    public void InstallButton_EnabledWhenTooOld()
    {
        _services.VJoy = new(DependencyStatus.TooOld, new Version(2, 0, 5));
        var (vm, _, _) = Create();

        Assert.True(vm.InstallVJoyCommand.CanExecute(null));
        Assert.Equal("Too old", vm.VJoyStatusText);
    }

    [Fact]
    public void TopBarStatus_FollowsDetection()
    {
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));
        var (_, _, main) = Create();

        Assert.Equal(DependencyStatus.Installed, main.VJoyStatus);
        Assert.Equal(DependencyStatus.NotInstalled, main.HidHideStatus);
    }

    [Fact]
    public async Task Install_NotPinned_ShowsDownloadManuallyMessage()
    {
        var (vm, _, _) = Create();
        _services.Outcome = InstallOutcome.NotPinned;

        await vm.InstallVJoyCommand.ExecuteAsync(null);

        Assert.Equal(["vJoy"], _services.Installed);
        Assert.Equal("Automatic install is not available yet — use Download manually.", vm.Message);
        Assert.False(vm.IsWorking);
    }

    [Fact]
    public async Task Install_Success_RedetectsAndUpdatesTopBar()
    {
        var (vm, _, main) = Create();
        _services.Outcome = InstallOutcome.Installed;
        _services.OnInstall = () => _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));

        await vm.InstallVJoyCommand.ExecuteAsync(null);

        Assert.Equal(DependencyStatus.Installed, main.VJoyStatus);
        Assert.Equal("Installed v2.2.2", vm.VJoyStatusText);
        Assert.False(vm.InstallVJoyCommand.CanExecute(null));
        Assert.Contains("Restart SimPedals", main.Banner);
    }

    [Fact]
    public async Task Install_RebootRequired_AsksToRestartWindows()
    {
        var (vm, _, main) = Create();
        _services.Outcome = InstallOutcome.RebootRequired;

        await vm.InstallHidHideCommand.ExecuteAsync(null);

        Assert.Contains("Restart Windows", main.Banner);
    }

    [Fact]
    public void ConfigureVJoy_DisabledWhenVJoyMissing()
    {
        var (vm, _, _) = Create();
        Assert.False(vm.ConfigureVJoyCommand.CanExecute(null));
    }

    [Fact]
    public async Task ConfigureVJoy_RunsWhenVJoyInstalled()
    {
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));
        var (vm, _, _) = Create();
        Assert.True(vm.ConfigureVJoyCommand.CanExecute(null));

        await vm.ConfigureVJoyCommand.ExecuteAsync(null);

        Assert.Equal(1, _services.ConfigureCalls);
        Assert.Equal("vJoy is configured.", vm.Message);
    }

    [Fact]
    public async Task ConfigureVJoy_FailureAndRestartHint()
    {
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));
        var (vm, _, _) = Create();

        _services.ConfigureResult = false;
        await vm.ConfigureVJoyCommand.ExecuteAsync(null);
        Assert.StartsWith("vJoy could not be configured", vm.Message);

        _services.ConfigureResult = true;
        _services.IsVJoyLive = false;
        await vm.ConfigureVJoyCommand.ExecuteAsync(null);
        Assert.Contains("Restart SimPedals", vm.Message);
    }

    [Fact]
    public void ManualPageLinks_OpenThePinnedPages()
    {
        var (vm, _, _) = Create();

        vm.OpenVJoyManualPageCommand.Execute(null);
        vm.OpenHidHideManualPageCommand.Execute(null);

        Assert.Equal([DependencyManifest.VJoy.ManualPage, DependencyManifest.HidHide.ManualPage], _services.OpenedPages);
    }

    [Fact]
    public void ExportReport_WritesFileWithSanitizedSuggestedName()
    {
        var (vm, _, _) = Create(Device("A", name: "CSL: Pedals/LC"));
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "report.json");
        _dialogs.ReportPathAnswer = path;

        vm.Devices[0].ExportReportCommand.Execute(null);

        Assert.Equal("SimPedals-CSL__Pedals_LC-0EB7_1839.json", _dialogs.ReportFileNames.Single());
        Assert.Equal("{\"product\":\"CSL: Pedals/LC\"}", File.ReadAllText(path));
    }

    [Fact]
    public void ExportReport_Cancelled_WritesNothing()
    {
        var (vm, _, _) = Create(Device("A"));
        _dialogs.ReportPathAnswer = null;

        vm.Devices[0].ExportReportCommand.Execute(null);

        Assert.Null(vm.Message);
    }

    [Fact]
    public void HotPlug_AddsAndRemovesRows()
    {
        var (vm, _, _) = Create(Device("A"));

        _input.Connect(Device("B", "Other"));
        Assert.Equal(["A", "B"], vm.Devices.Select(d => d.Key));

        _input.Disconnect("A");
        Assert.Equal(["B"], vm.Devices.Select(d => d.Key));
    }

    [Fact]
    public void Dispose_StopsReactingToChanges()
    {
        var (vm, _, _) = Create(Device("A"));
        vm.Dispose();

        _input.Connect(Device("B"));

        Assert.Single(vm.Devices);
    }

    [Fact]
    public void DevicesWindow_XamlLoadsAndBinds()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (vm, _, _) = Create(Device("A", serial: "S1"));
                var window = new SimPedals.App.Views.DevicesWindow(vm);
                window.Show();
                window.UpdateLayout();
                Assert.Equal(vm, window.DataContext);
                window.Close();
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }
}
