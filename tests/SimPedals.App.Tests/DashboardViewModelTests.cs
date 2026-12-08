using System.Collections.Immutable;
using SimPedals.App.Tests.Fakes;
using SimPedals.App.ViewModels;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;

namespace SimPedals.App.Tests;

public sealed class DashboardViewModelTests : IDisposable
{
    private const string AxisX = "1:48#0";
    private const string AxisY = "1:49#0";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SimPedalsDashTests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new();
    private readonly FakeHidInput _input = new();
    private IUiDispatcher _dispatcher = new InlineDispatcher();
    private OutputEngine? _engine;

    public void Dispose()
    {
        _engine?.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static DeviceInfo Device(string key, string name = "Pedals") => new(
        key, @"HID\" + key, 0x0EB7, 0x1839, name, null, "loc-" + key,
        [
            new AxisInfo(AxisX, 1, 48, "X axis", 0, 4095),
            new AxisInfo(AxisY, 1, 49, "Y axis", 0, 65535),
        ]);

    private (DashboardViewModel Dashboard, ConfigurationSession Session) Create(params DeviceInfo[] devices)
    {
        Directory.CreateDirectory(_root);
        var store = new SettingsStore(_root, Path.Combine(_root, "localappdata"));
        var profiles = new ProfileManager(store);
        foreach (var d in devices) _input.Connect(d);
        _engine = new OutputEngine(_input, new FakeVJoyOutput());
        var session = new ConfigurationSession(profiles, store, _engine, new FakeDeviceHider(), _input, @"C:\SimPedals\SimPedals.exe");
        return (new DashboardViewModel(session, _input, _dispatcher, _time), session);
    }

    private static void SetDevice(ConfigurationSession session, string key, Func<DeviceSettings, DeviceSettings> update) =>
        session.UpdateGlobal(g =>
        {
            var current = g.Devices.GetValueOrDefault(key) ?? new DeviceSettings(null, false, ImmutableDictionary<string, AxisSettings>.Empty, null, null);
            return g with { Devices = g.Devices.SetItem(key, update(current)) };
        });

    private static AxisBarViewModel Bar(DashboardViewModel d, string deviceKey, string axisKey) =>
        d.Boxes.SelectMany(b => b.Axes).Single(a => a.DeviceKey == deviceKey && a.AxisKey == axisKey);

    // ---- layout ----

    [Fact]
    public void UngroupedDevices_GetOneBoxEach_TitledWithProductNameUnlessRenamed()
    {
        var (dash, session) = Create(Device("A", "Fanatec"), Device("B", "Gamepad"));
        SetDevice(session, "B", s => s with { Name = "My pad" });

        Assert.Equal(["Fanatec", "My pad"], dash.Boxes.Select(b => b.Title));
        Assert.Equal(["X axis", "Y axis"], dash.Boxes[0].Axes.Select(a => a.Name));
    }

    [Fact]
    public void GroupedDevices_LandInOneBox_TitledWithGroupName()
    {
        var (dash, session) = Create(Device("A"), Device("B"), Device("C", "Other"));
        var group = new DeviceGroup(Guid.NewGuid(), "DIY");
        session.UpdateGlobal(g => g with { Groups = g.Groups.Add(group) });
        SetDevice(session, "A", s => s with { GroupId = group.Id });
        SetDevice(session, "B", s => s with { GroupId = group.Id });

        Assert.Equal(["DIY", "Other"], dash.Boxes.Select(b => b.Title));
        Assert.Equal(4, dash.Boxes[0].Axes.Count);
        Assert.Equal(["A", "A", "B", "B"], dash.Boxes[0].Axes.Select(a => a.DeviceKey));
    }

    [Fact]
    public void HiddenAxis_IsOmitted()
    {
        var (dash, session) = Create(Device("A"));
        SetDevice(session, "A", s => s with { Axes = s.Axes.SetItem(AxisY, new AxisSettings(null, true)) });

        Assert.Equal([AxisX], dash.Boxes.Single().Axes.Select(a => a.AxisKey));
    }

    [Fact]
    public void DeviceConnectAndDisconnect_UpdateBoxes()
    {
        var (dash, _) = Create(Device("A"));

        _input.Connect(Device("B", "Second"));
        Assert.Equal(2, dash.Boxes.Count);

        _input.Disconnect("A");
        Assert.Equal(["Second"], dash.Boxes.Select(b => b.Title));
    }

    // ---- values ----

    [Fact]
    public void Percent_UsesWorkingTuning_AndVJoyLabelComesFromWorkingProfile()
    {
        var (dash, session) = Create(Device("A"));
        _input.SetRaw("A", AxisX, 1000);
        _input.SetRaw("A", AxisY, 5000);
        session.UpdateProfile(p => p with
        {
            Axes = p.Axes.SetItem(Profile.AxisKey("A", AxisY),
                new AxisProfileEntry(new AxisTuning(0, 10000, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.Y))),
        });

        dash.Refresh();

        var y = Bar(dash, "A", AxisY);
        Assert.Equal(50, y.Percent, 3);
        Assert.Equal("Y", y.VJoyLabel);
        var x = Bar(dash, "A", AxisX); // no profile entry: logical range, linear
        Assert.Equal(1000 / 4095.0 * 100, x.Percent, 3);
        Assert.Equal("—", x.VJoyLabel);
        Assert.False(x.IsDimmed);
    }

    [Fact]
    public void NoReading_IsZeroAndDimmed()
    {
        var (dash, _) = Create(Device("A"));

        dash.Refresh();

        var x = Bar(dash, "A", AxisX);
        Assert.Equal(0, x.Percent);
        Assert.True(x.IsDimmed);
    }

    [Fact]
    public void IsMoving_TrueRightAfterChange_FalseAfter300Ms()
    {
        var (dash, _) = Create(Device("A"));
        _input.SetRaw("A", AxisY, 1000);
        dash.Refresh();
        var y = Bar(dash, "A", AxisY);
        Assert.False(y.IsMoving);

        _input.SetRaw("A", AxisY, 20000); // far above 1 % of 65535
        dash.Refresh();
        Assert.True(y.IsMoving);

        _time.Advance(TimeSpan.FromMilliseconds(299));
        dash.Refresh();
        Assert.True(y.IsMoving);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        dash.Refresh();
        Assert.False(y.IsMoving);
    }

    [Fact]
    public void IsMoving_IgnoresJitterBelowOnePercent_ButCatchesSlowDrift()
    {
        var (dash, _) = Create(Device("A"));
        _input.SetRaw("A", AxisY, 1000);
        dash.Refresh();
        var y = Bar(dash, "A", AxisY);

        _time.Advance(TimeSpan.FromMilliseconds(16));
        _input.SetRaw("A", AxisY, 1300); // 0.46 % of 65535
        dash.Refresh();
        Assert.False(y.IsMoving);

        _time.Advance(TimeSpan.FromMilliseconds(16));
        _input.SetRaw("A", AxisY, 1700); // 1.07 % away from the baseline of 1000
        dash.Refresh();
        Assert.True(y.IsMoving);

        _time.Advance(TimeSpan.FromMilliseconds(300));
        dash.Refresh();
        Assert.False(y.IsMoving);
    }

    // ---- selection ----

    [Fact]
    public void FirstAxisIsSelectedAutomatically_AndSelectionSurvivesRebuilds()
    {
        var (dash, session) = Create(Device("A"));
        Assert.Equal(AxisX, dash.SelectedAxis?.AxisKey);

        var y = Bar(dash, "A", AxisY);
        y.SelectCommand.Execute(null);
        Assert.Same(y, dash.SelectedAxis);
        Assert.True(y.IsSelected);
        Assert.False(Bar(dash, "A", AxisX).IsSelected);

        _input.Connect(Device("B", "Second"));
        SetDevice(session, "A", s => s with { Name = "Renamed" });

        Assert.Equal(("A", AxisY), (dash.SelectedAxis!.DeviceKey, dash.SelectedAxis.AxisKey));
        Assert.True(dash.SelectedAxis.IsSelected);
    }

    [Fact]
    public void SelectedAxisDisappears_FallsBackToFirst()
    {
        var (dash, _) = Create(Device("A"), Device("B"));
        Bar(dash, "B", AxisY).SelectCommand.Execute(null);

        _input.Disconnect("B");

        Assert.Equal(("A", AxisX), (dash.SelectedAxis!.DeviceKey, dash.SelectedAxis.AxisKey));
    }

    [Fact]
    public void NoDevices_NoSelection()
    {
        var (dash, _) = Create();

        Assert.Null(dash.SelectedAxis);
        Assert.Empty(dash.Boxes);
    }

    // ---- rename ----

    [Fact]
    public void RenameAxis_Commit_StoresNameAndMarksDirty()
    {
        var (dash, session) = Create(Device("A"));
        var x = Bar(dash, "A", AxisX);

        x.RenameCommand.Execute(null);
        Assert.True(x.IsEditing);
        Assert.Equal("X axis", x.EditText);
        x.EditText = "  Throttle ";
        x.CommitRenameCommand.Execute(null);

        Assert.False(x.IsEditing);
        Assert.Equal("Throttle", x.Name);
        Assert.Equal("Throttle", session.WorkingGlobal.Devices["A"].Axes[AxisX].Name);
        Assert.True(session.IsDirty);
    }

    [Fact]
    public void RenameAxis_EmptyResetsToDefaultName()
    {
        var (dash, session) = Create(Device("A"));
        SetDevice(session, "A", s => s with { Axes = s.Axes.SetItem(AxisX, new AxisSettings("Throttle", false)) });
        var x = Bar(dash, "A", AxisX);

        x.RenameCommand.Execute(null);
        x.EditText = "   ";
        x.CommitRenameCommand.Execute(null);

        Assert.Null(session.WorkingGlobal.Devices["A"].Axes[AxisX].Name);
        Assert.Equal("X axis", x.Name);
    }

    [Fact]
    public void RenameAxis_KeepsHiddenFlagOfOtherAxes()
    {
        var (dash, session) = Create(Device("A"));
        SetDevice(session, "A", s => s with { Axes = s.Axes.SetItem(AxisX, new AxisSettings(null, true)) });
        var y = Bar(dash, "A", AxisY);

        y.RenameCommand.Execute(null);
        y.EditText = "Brake";
        y.CommitRenameCommand.Execute(null);

        Assert.True(session.WorkingGlobal.Devices["A"].Axes[AxisX].Hidden);
        Assert.Equal("Brake", session.WorkingGlobal.Devices["A"].Axes[AxisY].Name);
    }

    [Fact]
    public void RenameAxis_Cancel_AndUnchangedCommit_DoNotMarkDirty()
    {
        var (dash, session) = Create(Device("A"));
        var x = Bar(dash, "A", AxisX);

        x.RenameCommand.Execute(null);
        x.EditText = "Throttle";
        x.CancelRenameCommand.Execute(null);
        Assert.False(x.IsEditing);
        Assert.Equal("X axis", x.Name);

        x.RenameCommand.Execute(null);
        x.CommitRenameCommand.Execute(null); // text still the current name
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void RenameAxis_CommitWhenNotEditing_IsIgnored()
    {
        var (dash, session) = Create(Device("A"));
        var x = Bar(dash, "A", AxisX);
        x.EditText = "Sneaky";

        x.CommitRenameCommand.Execute(null);

        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Rename_IsDisabledWhileEditingIsOff()
    {
        var (dash, session) = Create(Device("A"));
        var x = Bar(dash, "A", AxisX);
        Assert.True(x.RenameCommand.CanExecute(null));

        dash.IsEditingEnabled = false;

        Assert.False(x.RenameCommand.CanExecute(null));
        Assert.False(dash.Boxes[0].RenameCommand.CanExecute(null));
        x.RenameCommand.Execute(null);
        Assert.False(x.IsEditing);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void RenameSingleDeviceBox_RenamesTheDevice()
    {
        var (dash, session) = Create(Device("A", "Fanatec"));
        var box = dash.Boxes.Single();

        box.RenameCommand.Execute(null);
        Assert.Equal("Fanatec", box.EditText);
        box.EditText = "Pedals";
        box.CommitRenameCommand.Execute(null);

        Assert.Equal("Pedals", box.Title);
        Assert.Equal("Pedals", session.WorkingGlobal.Devices["A"].Name);
        Assert.True(session.IsDirty);

        box.RenameCommand.Execute(null);
        box.EditText = "";
        box.CommitRenameCommand.Execute(null);
        Assert.Null(session.WorkingGlobal.Devices["A"].Name);
        Assert.Equal("Fanatec", box.Title);
    }

    [Fact]
    public void RenameGroupBox_RenamesTheGroup_AndEmptyKeepsOldName()
    {
        var (dash, session) = Create(Device("A"), Device("B"));
        var group = new DeviceGroup(Guid.NewGuid(), "DIY");
        session.UpdateGlobal(g => g with { Groups = g.Groups.Add(group) });
        SetDevice(session, "A", s => s with { GroupId = group.Id });
        SetDevice(session, "B", s => s with { GroupId = group.Id });
        var box = dash.Boxes.Single();

        box.RenameCommand.Execute(null);
        box.EditText = "Garage";
        box.CommitRenameCommand.Execute(null);
        Assert.Equal("Garage", session.WorkingGlobal.Groups.Single().Name);
        Assert.Equal("Garage", box.Title);

        box.RenameCommand.Execute(null);
        box.EditText = " ";
        box.CommitRenameCommand.Execute(null);
        Assert.Equal("Garage", session.WorkingGlobal.Groups.Single().Name);
    }

    [Fact]
    public void ToggleHidden_UpdatesWorkingGlobalAndRemovesTheBar()
    {
        var (dash, session) = Create(Device("A"));
        var x = Bar(dash, "A", AxisX);

        x.ToggleHiddenCommand.Execute(null);

        Assert.True(session.WorkingGlobal.Devices["A"].Axes[AxisX].Hidden);
        Assert.DoesNotContain(dash.Boxes.SelectMany(b => b.Axes), a => a.AxisKey == AxisX);
    }

    // ---- rebuild: instance reuse, no churn, dispatcher coalescing ----

    [Fact]
    public void InProgressEdit_SurvivesRebuildCausedByAnotherChange()
    {
        var (dash, session) = Create(Device("A"));
        var x = Bar(dash, "A", AxisX);
        var box = dash.Boxes.Single();
        x.RenameCommand.Execute(null);
        x.EditText = "Thro";
        box.RenameCommand.Execute(null);
        box.EditText = "Ped";

        SetDevice(session, "A", s => s with { UseInGames = true });
        _input.Connect(Device("B", "Second"));

        Assert.Same(x, Bar(dash, "A", AxisX));
        Assert.Same(box, dash.Boxes[0]);
        Assert.True(x.IsEditing);
        Assert.Equal("Thro", x.EditText);
        Assert.True(box.IsEditing);
        Assert.Equal("Ped", box.EditText);
    }

    [Fact]
    public void Rebuild_ReusesBoxAndBarInstances()
    {
        var (dash, _) = Create(Device("A"));
        var box = dash.Boxes.Single();
        var bars = box.Axes.ToList();

        _input.Connect(Device("B", "Second"));

        Assert.Same(box, dash.Boxes[0]);
        Assert.Equal(bars, box.Axes);
        Assert.All(bars.Zip(box.Axes), pair => Assert.Same(pair.First, pair.Second));
        Assert.Equal(2, dash.Boxes.Count);
    }

    [Fact]
    public void Rebuild_WithUnchangedData_RaisesNothing()
    {
        var (dash, session) = Create(Device("A"));
        var box = dash.Boxes.Single();
        var raised = new List<string>();
        dash.PropertyChanged += (_, e) => raised.Add("dash." + e.PropertyName);
        dash.Boxes.CollectionChanged += (_, _) => raised.Add("boxes");
        box.PropertyChanged += (_, e) => raised.Add("box." + e.PropertyName);
        box.Axes.CollectionChanged += (_, _) => raised.Add("axes");
        foreach (var bar in box.Axes) bar.PropertyChanged += (_, e) => raised.Add("bar." + e.PropertyName);

        // A change that does not affect anything shown: an entry for a device that is not connected.
        session.UpdateProfile(p => p with
        {
            Axes = p.Axes.SetItem(Profile.AxisKey("GONE", AxisX), new AxisProfileEntry(new AxisTuning(0, 100, ResponseCurve.Linear), null)),
        });

        Assert.Empty(raised);
    }

    [Fact]
    public void EventsOnlyRebuildWhenTheQueueIsPumped()
    {
        var queue = new QueuingDispatcher();
        _dispatcher = queue;
        var (dash, session) = Create(Device("A"));
        Assert.Single(dash.Boxes); // the first build is immediate

        _input.Connect(Device("B", "Second"));
        Assert.Single(dash.Boxes);
        queue.Pump();
        Assert.Equal(2, dash.Boxes.Count);

        _input.Disconnect("B");
        Assert.Equal(2, dash.Boxes.Count);
        queue.Pump();
        Assert.Single(dash.Boxes);

        SetDevice(session, "A", s => s with { Name = "Renamed" });
        Assert.Equal("Pedals", dash.Boxes[0].Title);
        queue.Pump();
        Assert.Equal("Renamed", dash.Boxes[0].Title);
    }

    [Fact]
    public void BurstOfEvents_PostsOnlyOneRebuild_AndANewOneCanBePostedAfterwards()
    {
        var queue = new QueuingDispatcher();
        _dispatcher = queue;
        var (dash, session) = Create(Device("A"));

        for (int i = 0; i < 10; i++) SetDevice(session, "A", s => s with { UseInGames = !s.UseInGames });
        _input.Connect(Device("B", "Second"));
        Assert.Equal(1, queue.Count);

        queue.Pump();
        Assert.Equal(0, queue.Count);
        Assert.Equal(2, dash.Boxes.Count);

        SetDevice(session, "A", s => s with { Name = "Again" });
        Assert.Equal(1, queue.Count);
    }
}
