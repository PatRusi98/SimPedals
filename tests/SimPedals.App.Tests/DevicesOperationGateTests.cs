using SimPedals.App.Tests.Fakes;
using SimPedals.App.ViewModels;
using SimPedals.Core.Engine;
using SimPedals.Core.Settings;
using SimPedals.Windows.Dependencies;

namespace SimPedals.App.Tests;

// One app-wide operation gate (MainViewModel.TryBeginOperation): Save, profile changes, Exit, install, unhide-all and
// configure vJoy never overlap, whichever window started them.
public sealed partial class DevicesViewModelTests
{
    private DevicesViewModel Reopen(ConfigurationSession session, MainViewModel main)
    {
        var vm = new DevicesViewModel(session, _input, _dialogs, new InlineDispatcher(), _services, main);
        vm.Initialization.GetAwaiter().GetResult();
        return vm;
    }

    [Fact]
    public async Task DevicesOperations_AreRefusedWhileSaveRuns()
    {
        _blocking = new BlockingDeviceHider();
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));
        _services.HidHide = new(DependencyStatus.Installed, null);
        var (vm, session, main) = Create(Device("A"));
        vm.Devices[0].UseInGames = true;
        var save = main.SaveCommand.ExecuteAsync(null);
        Assert.True(_blocking.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        await vm.InstallVJoyCommand.ExecuteAsync(null);
        await vm.InstallHidHideCommand.ExecuteAsync(null);
        await vm.ConfigureVJoyCommand.ExecuteAsync(null);
        await vm.UnhideAllCommand.ExecuteAsync(null);

        Assert.Empty(_services.Installed);
        Assert.Equal(0, _services.ConfigureCalls);
        _blocking.Release.Set();
        await save;
        Assert.False(session.IsDirty);
    }

    [Fact]
    public async Task Save_IsRefusedWhileADevicesOperationRuns()
    {
        _services.InstallGate = new TaskCompletionSource<InstallOutcome>();
        var (vm, session, main) = Create(Device("A"));
        vm.Devices[0].UseInGames = true;
        var install = vm.InstallVJoyCommand.ExecuteAsync(null);
        Assert.True(main.IsBusy);

        await main.SaveCommand.ExecuteAsync(null);
        Assert.True(session.IsDirty);
        Assert.False(main.SaveCommand.CanExecute(null));
        Assert.Empty(_hider.ApplyCalls);

        _services.InstallGate.SetResult(InstallOutcome.NotPinned);
        await install;
        Assert.False(main.IsBusy);
        Assert.True(main.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task ClosingAndReopeningTheWindowMidOperation_KeepsTheOperationExclusive()
    {
        _services.InstallGate = new TaskCompletionSource<InstallOutcome>();
        var (vm, session, main) = Create();
        var install = vm.InstallVJoyCommand.ExecuteAsync(null);
        vm.Dispose(); // window closed while the installer (UAC) is open

        var reopened = Reopen(session, main);
        Assert.False(reopened.InstallVJoyCommand.CanExecute(null));
        Assert.False(reopened.InstallHidHideCommand.CanExecute(null));
        await reopened.InstallHidHideCommand.ExecuteAsync(null);
        await reopened.InstallVJoyCommand.ExecuteAsync(null);
        Assert.Equal(["vJoy"], _services.Installed);

        _services.InstallGate.SetResult(InstallOutcome.NotPinned);
        await install;
        Assert.True(reopened.InstallHidHideCommand.CanExecute(null));
    }

    [Fact]
    public void AllDevicesCommands_ReevaluateWhenBusyChanges()
    {
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));
        _services.HidHide = new(DependencyStatus.Installed, null);
        var (vm, session, main) = Create(Device("A"));
        vm.Devices[0].UseInGames = true;
        session.Save();
        vm.UnhideAllCommand.NotifyCanExecuteChanged();
        Assert.True(vm.UnhideAllCommand.CanExecute(null));
        Assert.True(vm.ConfigureVJoyCommand.CanExecute(null));

        var raised = new List<string>();
        vm.UnhideAllCommand.CanExecuteChanged += (_, _) => raised.Add("unhide");
        vm.InstallVJoyCommand.CanExecuteChanged += (_, _) => raised.Add("installVJoy");
        vm.InstallHidHideCommand.CanExecuteChanged += (_, _) => raised.Add("installHidHide");
        vm.ConfigureVJoyCommand.CanExecuteChanged += (_, _) => raised.Add("configure");
        vm.Devices[0].RenameCommand.CanExecuteChanged += (_, _) => raised.Add("rename");
        vm.Devices[0].Axes[0].ToggleHiddenCommand.CanExecuteChanged += (_, _) => raised.Add("toggle");

        using var op = main.TryBeginOperation();

        Assert.Equal(["configure", "installHidHide", "installVJoy", "rename", "toggle", "unhide"], raised.Distinct().Order());
        Assert.False(vm.UnhideAllCommand.CanExecute(null));
        Assert.False(vm.ConfigureVJoyCommand.CanExecute(null));
        Assert.False(vm.Devices[0].RenameCommand.CanExecute(null));
    }

    [Fact]
    public void InstallCommands_AreDisabledWhileBusy()
    {
        var (vm, _, main) = Create();
        Assert.True(vm.InstallVJoyCommand.CanExecute(null));

        using (main.TryBeginOperation())
        {
            Assert.False(vm.InstallVJoyCommand.CanExecute(null));
            Assert.False(vm.InstallHidHideCommand.CanExecute(null));
        }

        Assert.True(vm.InstallVJoyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Exit_IsRefusedWhileAnOperationRuns()
    {
        var (_, _, main) = Create();
        using var op = main.TryBeginOperation();

        Assert.False(await main.ConfirmExitAsync());

        Assert.Equal("SimPedals is busy — try again when the current operation finishes.", main.Banner);
        Assert.True(main.IsBusy);
    }

    [Fact]
    public async Task Exit_WhenIdle_AllowsExitAndReleasesTheGate()
    {
        var (_, _, main) = Create();

        Assert.True(await main.ConfirmExitAsync());
        Assert.False(main.IsBusy);
    }

    [Fact]
    public void Detection_RunsOffTheCallingThread()
    {
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));

        Create();

        var thread = Assert.Single(_services.DetectThreads);
        Assert.NotEqual(Environment.CurrentManagedThreadId, thread);
    }

    [Fact]
    public async Task Install_UnexpectedException_ShowsFailureAndReleasesTheGate()
    {
        _services.InstallError = new InvalidOperationException("boom");
        var (vm, _, main) = Create();

        await vm.InstallVJoyCommand.ExecuteAsync(null);

        Assert.Equal("The vJoy installer failed.", vm.Message);
        Assert.False(main.IsBusy);
    }

    [Fact]
    public async Task Configure_UnexpectedException_ShowsFailureAndReleasesTheGate()
    {
        _services.VJoy = new(DependencyStatus.Installed, new Version(2, 2, 2));
        _services.ConfigureError = new InvalidOperationException("boom");
        var (vm, _, main) = Create();

        await vm.ConfigureVJoyCommand.ExecuteAsync(null);

        Assert.StartsWith("vJoy could not be configured", vm.Message);
        Assert.False(main.IsBusy);
    }

    [Fact]
    public async Task ProfileChanges_AreRefusedWhileADevicesOperationRuns()
    {
        _services.InstallGate = new TaskCompletionSource<InstallOutcome>();
        var (vm, _, main) = Create();
        var install = vm.InstallVJoyCommand.ExecuteAsync(null);
        _dialogs.TextAnswers.Enqueue("Another");

        main.NewProfileCommand.Execute(null);

        Assert.Single(main.Profiles);
        Assert.Empty(_dialogs.Prompts);
        _services.InstallGate.SetResult(InstallOutcome.NotPinned);
        await install;
    }
}
