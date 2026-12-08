using System.Collections.Immutable;
using SimPedals.App.Tests.Fakes;
using SimPedals.App.ViewModels;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;

namespace SimPedals.App.Tests;

public sealed class AxisEditorViewModelTests : IDisposable
{
    private const string AxisX = "1:48#0";
    private const string AxisY = "1:49#0";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SimPedalsEditorTests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new();
    private readonly FakeHidInput _input = new();
    private readonly FakeVJoyOutput _vjoy = new();
    private OutputEngine? _engine;

    public void Dispose()
    {
        _engine?.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static DeviceInfo Device(string key, string name = "Pedals") => new(
        key, @"HID\" + key, 0x0EB7, 0x1839, name, null, "loc-" + key,
        [
            new AxisInfo(AxisX, 1, 48, "X", 0, 4095),
            new AxisInfo(AxisY, 1, 49, "Y", 0, 65535),
        ]);

    private (AxisEditorViewModel Editor, DashboardViewModel Dashboard, ConfigurationSession Session) Create(params DeviceInfo[] devices)
    {
        Directory.CreateDirectory(_root);
        var store = new SettingsStore(_root, Path.Combine(_root, "localappdata"));
        var profiles = new ProfileManager(store);
        foreach (var d in devices) _input.Connect(d);
        _engine = new OutputEngine(_input, _vjoy);
        var session = new ConfigurationSession(profiles, store, _engine, new FakeDeviceHider(), _input, @"C:\SimPedals\SimPedals.exe");
        var dispatcher = new InlineDispatcher();
        var dashboard = new DashboardViewModel(session, _input, dispatcher, _time);
        return (new AxisEditorViewModel(dashboard, dispatcher), dashboard, session);
    }

    private static void SetDevice(ConfigurationSession session, string key, Func<DeviceSettings, DeviceSettings> update) =>
        session.UpdateGlobal(g =>
        {
            var current = g.Devices.GetValueOrDefault(key) ?? new DeviceSettings(null, false, ImmutableDictionary<string, AxisSettings>.Empty, null, null);
            return g with { Devices = g.Devices.SetItem(key, update(current)) };
        });

    private static void SetEntry(ConfigurationSession session, string device, string axis, AxisProfileEntry entry) =>
        session.UpdateProfile(p => p with { Axes = p.Axes.SetItem(Profile.AxisKey(device, axis), entry) });

    private static void Select(DashboardViewModel dash, string deviceKey, string axisKey) =>
        dash.Boxes.SelectMany(b => b.Axes).Single(a => a.DeviceKey == deviceKey && a.AxisKey == axisKey).SelectCommand.Execute(null);

    private static AxisProfileEntry? Entry(ConfigurationSession session, string device, string axis) =>
        session.WorkingProfile.Axes.GetValueOrDefault(Profile.AxisKey(device, axis));

    // ---- selection and header ----

    [Fact]
    public void FollowsSelectedAxis_WithHeaderOfAxisDeviceAndHidAxis()
    {
        var (editor, dash, session) = Create(Device("A", "FANATEC CSL Pedals LCK"));
        Assert.True(editor.HasAxis);
        Assert.Equal("X — FANATEC CSL Pedals LCK / X → output", editor.Header);

        SetDevice(session, "A", d => d with { Axes = d.Axes.SetItem(AxisY, new AxisSettings("Brake", false)) });
        Select(dash, "A", AxisY);

        Assert.Equal("Brake — FANATEC CSL Pedals LCK / Y → output", editor.Header);
        Assert.Equal(0, editor.RawMin);
        Assert.Equal(65535, editor.RawMax);
    }

    [Fact]
    public void Header_UsesTheUsersDeviceName_AndFollowsRenames()
    {
        var (editor, _, session) = Create(Device("A", "Fanatec"));

        SetDevice(session, "A", d => d with { Name = "My pedals" });

        Assert.Equal("X — My pedals / X → output", editor.Header);
    }

    [Fact]
    public void NoDevices_NoAxis()
    {
        var (editor, _, _) = Create();

        Assert.False(editor.HasAxis);
        Assert.False(editor.SetMinCommand.CanExecute(null));
    }

    // ---- live values ----

    [Fact]
    public void NoReading_ShowsNoValuesAndNoLivePoint()
    {
        var (editor, dash, _) = Create(Device("A"));

        dash.Refresh();

        Assert.Null(editor.RawNow);
        Assert.Null(editor.OutputNowPercent);
        Assert.True(double.IsNaN(editor.LiveX));
        Assert.True(double.IsNaN(editor.LiveY));
        Assert.False(editor.SetMinCommand.CanExecute(null));
    }

    [Fact]
    public void DashboardRefresh_UpdatesRawNowLivePointAndOutput_FromWorkingTuning()
    {
        var (editor, dash, session) = Create(Device("A"));
        Select(dash, "A", AxisY);
        SetEntry(session, "A", AxisY, new AxisProfileEntry(new AxisTuning(0, 10000, ResponseCurve.Progressive), null));
        _input.SetRaw("A", AxisY, 5000);

        dash.Refresh();

        Assert.Equal(5000, editor.RawNow);
        Assert.Equal(0.5, editor.LiveX, 6);
        Assert.Equal(ResponseCurve.Progressive.Evaluate(0.5), editor.LiveY, 6);
        Assert.Equal(ResponseCurve.Progressive.Evaluate(0.5) * 100, editor.OutputNowPercent!.Value, 6);
        Assert.True(editor.SetMinCommand.CanExecute(null));
    }

    // ---- raw min / max ----

    [Fact]
    public void SetMin_CopiesRawNow_AndMarksDirty()
    {
        var (editor, dash, session) = Create(Device("A"));
        _input.SetRaw("A", AxisX, 1700);
        dash.Refresh();

        editor.SetMinCommand.Execute(null);

        Assert.Equal(1700, editor.RawMin);
        Assert.Equal("1700", editor.RawMinText);
        Assert.True(session.IsDirty);
        Assert.Equal(new AxisTuning(1700, 4095, ResponseCurve.Linear).RawMin, Entry(session, "A", AxisX)!.Tuning.RawMin);
    }

    [Fact]
    public void SetMax_CopiesRawNow()
    {
        var (editor, dash, session) = Create(Device("A"));
        _input.SetRaw("A", AxisX, 3900);
        dash.Refresh();

        editor.SetMaxCommand.Execute(null);

        Assert.Equal(3900, editor.RawMax);
        Assert.Equal("3900", editor.RawMaxText);
        Assert.Equal(3900, Entry(session, "A", AxisX)!.Tuning.RawMax);
    }

    [Fact]
    public void FirstEdit_CreatesEntryWithLogicalRangeLinearCurveAndNoTarget()
    {
        var (editor, _, session) = Create(Device("A"));
        Assert.Null(Entry(session, "A", AxisX));

        editor.RawMaxText = "4000";

        var entry = Entry(session, "A", AxisX)!;
        Assert.Equal(0, entry.Tuning.RawMin);
        Assert.Equal(4000, entry.Tuning.RawMax);
        Assert.Same(ResponseCurve.Linear, entry.Tuning.Curve);
        Assert.Null(entry.Target);
    }

    [Fact]
    public void MinGreaterThanMax_IsAllowed_AndPreviewIsInverted_ButOutputWaitsForSave()
    {
        var (editor, dash, session) = Create(Device("A"));
        _input.SetRaw("A", AxisX, 1000);

        editor.RawMinText = "4095";
        editor.RawMaxText = "0";
        dash.Refresh();

        Assert.Equal(4095, editor.RawMin);
        Assert.Equal(0, editor.RawMax);
        double expected = (1000 - 4095) / (0 - 4095.0);
        Assert.Equal(expected, editor.LiveX, 6);
        Assert.Equal(expected * 100, editor.OutputNowPercent!.Value, 6);
        Assert.Equal(expected * 100, dash.SelectedAxis!.Percent, 6);
        Assert.True(session.IsDirty);
        Assert.False(session.SavedProfile.Axes.ContainsKey(Profile.AxisKey("A", AxisX)));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("4096")]
    [InlineData("-1")]
    [InlineData("12.5")]
    public void InvalidNumber_Reverts(string text)
    {
        var (editor, _, session) = Create(Device("A"));

        editor.RawMinText = text;

        Assert.Equal("0", editor.RawMinText);
        Assert.Equal(0, editor.RawMin);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void SignedLogicalRange_AcceptsNegativeValues()
    {
        var device = new DeviceInfo("S", @"HID\S", 1, 2, "Signed", null, "loc-S", [new AxisInfo(AxisX, 1, 48, "X", -512, 511)]);
        var (editor, _, session) = Create(device);

        editor.RawMinText = " -300 ";
        editor.RawMaxText = "600";

        Assert.Equal(-300, Entry(session, "S", AxisX)!.Tuning.RawMin);
        Assert.Equal("511", editor.RawMaxText);
        Assert.Equal(511, editor.RawMax);
    }

    // ---- curve ----

    [Fact]
    public void ApplyPreset_ReplacesTheCurve_AndMarksDirty()
    {
        var (editor, _, session) = Create(Device("A"));

        editor.ApplyPresetCommand.Execute("Progressive");

        Assert.Same(ResponseCurve.Progressive, editor.Curve);
        Assert.Same(ResponseCurve.Progressive, Entry(session, "A", AxisX)!.Tuning.Curve);
        Assert.True(session.IsDirty);

        editor.ApplyPresetCommand.Execute("SCurve");
        Assert.Same(ResponseCurve.SCurve, editor.Curve);
        editor.ApplyPresetCommand.Execute("Degressive");
        Assert.Same(ResponseCurve.Degressive, editor.Curve);
        editor.ApplyPresetCommand.Execute("Linear");
        Assert.Same(ResponseCurve.Linear, editor.Curve);
    }

    [Fact]
    public void CurveEdit_FromTheControl_UpdatesTheWorkingProfileOnly()
    {
        var (editor, _, session) = Create(Device("A"));
        var curve = ResponseCurve.Linear.WithPointAdded(new CurvePoint(0.5, 0.3));

        editor.CommitCurveCommand.Execute(new CurveEdit(editor.EditToken, editor.Curve, curve));

        Assert.Same(curve, editor.Curve);
        Assert.Same(curve, Entry(session, "A", AxisX)!.Tuning.Curve);
        Assert.True(session.IsDirty);
        Assert.Empty(session.SavedProfile.Axes);
    }

    [Fact]
    public void SuccessiveCurveEdits_OfOneDrag_AreAccepted()
    {
        var (editor, _, session) = Create(Device("A"));
        var token = editor.EditToken;
        var start = ResponseCurve.Linear;
        var first = start.WithPointMoved(1, new CurvePoint(1, 0.9));
        var second = start.WithPointMoved(1, new CurvePoint(1, 0.8));

        editor.CommitCurveCommand.Execute(new CurveEdit(token, start, first));
        editor.CommitCurveCommand.Execute(new CurveEdit(token, first, second));

        Assert.Same(token, editor.EditToken); // edits of the same axis keep the token
        Assert.Same(second, Entry(session, "A", AxisX)!.Tuning.Curve);
    }

    [Fact]
    public void CurveEdit_StartedOnAnotherAxis_IsRejected()
    {
        var (editor, dash, session) = Create(Device("A"));
        var tokenOfX = editor.EditToken;
        var baseOfX = editor.Curve; // Linear, like Y's curve: only the token tells them apart

        Select(dash, "A", AxisY);
        Assert.NotSame(tokenOfX, editor.EditToken);
        editor.CommitCurveCommand.Execute(new CurveEdit(tokenOfX, baseOfX, ResponseCurve.SCurve));

        Assert.Same(ResponseCurve.Linear, editor.Curve);
        Assert.Null(Entry(session, "A", AxisX));
        Assert.Null(Entry(session, "A", AxisY));
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void CurveEdit_AfterTheSelectedAxisDisappeared_IsRejected()
    {
        var (editor, dash, session) = Create(Device("A"), Device("B"));
        Select(dash, "B", AxisY);
        var token = editor.EditToken;
        var start = editor.Curve;

        _input.Disconnect("B"); // the dashboard falls back to A / X

        editor.CommitCurveCommand.Execute(new CurveEdit(token, start, ResponseCurve.SCurve));
        Assert.Equal("A", dash.SelectedAxis!.DeviceKey);
        Assert.Null(Entry(session, "A", AxisX));
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void CurveEdit_FromAStaleBase_IsRejected()
    {
        var (editor, _, session) = Create(Device("A"));
        var token = editor.EditToken;
        editor.ApplyPresetCommand.Execute("Progressive"); // e.g. the curve changed under a drag

        editor.CommitCurveCommand.Execute(new CurveEdit(token, ResponseCurve.Linear, ResponseCurve.SCurve));

        Assert.Same(ResponseCurve.Progressive, editor.Curve);
        Assert.Same(ResponseCurve.Progressive, Entry(session, "A", AxisX)!.Tuning.Curve);
    }

    [Fact]
    public void Discard_ReloadsTheEditor()
    {
        var (editor, _, session) = Create(Device("A"));
        editor.ApplyPresetCommand.Execute("Progressive");
        editor.RawMinText = "100";

        session.Discard();

        Assert.Same(ResponseCurve.Linear, editor.Curve);
        Assert.Equal("0", editor.RawMinText);
    }

    // ---- vJoy target ----

    [Fact]
    public void DeviceNotUsedInGames_TargetIsDashAndCannotBeChosen()
    {
        var (editor, _, session) = Create(Device("A"));
        SetEntry(session, "A", AxisX, new AxisProfileEntry(new AxisTuning(0, 4095, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.X)));

        Assert.False(editor.CanChooseTarget);
        Assert.Equal([null], editor.TargetChoices);
        Assert.Equal(["—"], editor.TargetLabels);
        Assert.Null(editor.Target);
        Assert.Equal(0, editor.TargetIndex);
    }

    [Fact]
    public void DeviceUsedInGames_OffersDashAndEveryAxisOfVJoyDevice1()
    {
        var (editor, _, session) = Create(Device("A"));
        SetDevice(session, "A", d => d with { UseInGames = true });
        SetEntry(session, "A", AxisX, new AxisProfileEntry(new AxisTuning(0, 4095, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.Rz)));

        Assert.True(editor.CanChooseTarget);
        Assert.Equal(9, editor.TargetChoices.Count);
        Assert.Null(editor.TargetChoices[0]);
        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), editor.TargetChoices[1]);
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Sl1), editor.TargetChoices[8]);
        Assert.Equal("—", editor.TargetLabels[0]);
        Assert.Equal("vJoy 1 · X", editor.TargetLabels[1]);
        Assert.Equal("vJoy 1 · Sl1", editor.TargetLabels[8]);
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Rz), editor.Target);
        Assert.Equal(6, editor.TargetIndex);
    }

    [Fact]
    public void VJoyDevice2_IsOfferedWhenTheProfileAlreadyUsesIt()
    {
        var (editor, _, session) = Create(Device("A"));
        SetDevice(session, "A", d => d with { UseInGames = true });
        SetEntry(session, "A", AxisY, new AxisProfileEntry(new AxisTuning(0, 65535, ResponseCurve.Linear), new VJoyTarget(2, VJoyAxis.X)));

        Assert.Equal(17, editor.TargetChoices.Count);
        Assert.Equal(new VJoyTarget(2, VJoyAxis.Sl1), editor.TargetChoices[16]);
        Assert.Equal("vJoy 2 · X", editor.TargetLabels[9]);
    }

    [Fact]
    public void ChoosingAnOccupiedTarget_SwapsTheTwoAxesTargets()
    {
        var (editor, dash, session) = Create(Device("A"));
        SetDevice(session, "A", d => d with { UseInGames = true });
        SetEntry(session, "A", AxisX, new AxisProfileEntry(new AxisTuning(0, 4095, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.X)));
        SetEntry(session, "A", AxisY, new AxisProfileEntry(new AxisTuning(0, 65535, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.Y)));
        Select(dash, "A", AxisY);

        editor.Target = new VJoyTarget(1, VJoyAxis.X);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), Entry(session, "A", AxisY)!.Target);
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), Entry(session, "A", AxisX)!.Target);
        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), editor.Target);
        Assert.Equal(1, editor.TargetIndex);
    }

    [Fact]
    public void ChoosingAFreeTargetByIndex_SetsIt()
    {
        var (editor, _, session) = Create(Device("A"));
        SetDevice(session, "A", d => d with { UseInGames = true });

        editor.TargetIndex = 3; // vJoy 1 · Z

        Assert.Equal(new VJoyTarget(1, VJoyAxis.Z), Entry(session, "A", AxisX)!.Target);
        Assert.Equal(0, Entry(session, "A", AxisX)!.Tuning.RawMin);
        Assert.Equal(4095, Entry(session, "A", AxisX)!.Tuning.RawMax);
    }

    [Fact]
    public void OutOfRangeIndex_IsIgnored()
    {
        var (editor, _, session) = Create(Device("A"));
        SetDevice(session, "A", d => d with { UseInGames = true });
        var before = session.WorkingProfile;

        editor.TargetIndex = -1; // a ComboBox resets to -1 when its items are replaced

        Assert.Same(before, session.WorkingProfile);
        Assert.Equal(0, editor.TargetIndex);
    }

    // ---- busy ----

    [Fact]
    public void WhileEditingIsDisabled_NothingCanBeChanged()
    {
        var (editor, dash, session) = Create(Device("A"));
        SetDevice(session, "A", d => d with { UseInGames = true });
        var before = session.WorkingProfile;
        _input.SetRaw("A", AxisX, 1000);
        dash.Refresh();
        Assert.True(editor.IsEditable);

        dash.IsEditingEnabled = false;

        Assert.False(editor.IsEditable);
        Assert.False(editor.CanChooseTarget);
        Assert.False(editor.SetMinCommand.CanExecute(null));
        Assert.False(editor.SetMaxCommand.CanExecute(null));
        Assert.False(editor.ApplyPresetCommand.CanExecute("Progressive"));
        editor.SetMinCommand.Execute(null);
        editor.ApplyPresetCommand.Execute("Progressive");
        editor.RawMaxText = "100";
        Assert.False(editor.CommitCurveCommand.CanExecute(new CurveEdit(editor.EditToken, editor.Curve, ResponseCurve.SCurve)));
        editor.CommitCurveCommand.Execute(new CurveEdit(editor.EditToken, editor.Curve, ResponseCurve.SCurve));
        editor.TargetIndex = 2;
        Assert.Same(before, session.WorkingProfile);
        Assert.Equal("4095", editor.RawMaxText);
        Assert.Same(ResponseCurve.Linear, editor.Curve);

        dash.IsEditingEnabled = true;
        Assert.True(editor.IsEditable);
        Assert.True(editor.SetMinCommand.CanExecute(null));
    }
}
