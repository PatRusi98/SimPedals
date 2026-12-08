using System.Collections.Immutable;
using SimPedals.Core.Mapping;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Tests;

public sealed class VJoyAssignerTests
{
    private const string Fanatec = "FANATEC";
    private const string Diy1 = "DIY1";
    private const string Diy2 = "DIY2";
    private const string Diy3 = "DIY3";

    [Fact]
    public void UseInGamesOff_AssignsNothing()
    {
        var device = Device(Fanatec, Axis("X"), Axis("Y"));
        var global = Global((Fanatec, Settings(useInGames: false)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, [device]);

        Assert.Empty(result.Axes);
        Assert.Equal(0, VJoyAssigner.RequiredVJoyDevices(result));
    }

    [Fact]
    public void DeviceMissingFromGlobal_CountsAsUseInGamesOff()
    {
        var device = Device(Fanatec, Axis("X"));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), Global(), [device]);

        Assert.Empty(result.Axes);
    }

    [Fact]
    public void AssignsInOrder_XYZ()
    {
        var device = Device(Fanatec, Axis("X"), Axis("Y"), Axis("Z"), Axis("R"));
        var global = Global((Fanatec, Settings(useInGames: true, hidden: "R")));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Fanatec, "X"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), TargetOf(result, Fanatec, "Y"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Z), TargetOf(result, Fanatec, "Z"));
        Assert.Null(TargetOf(result, Fanatec, "R"));
    }

    [Fact]
    public void ThreeDiyBoards_ShareOneVJoyDevice()
    {
        var devices = new[]
        {
            Device(Diy1, Axis("X")),
            Device(Diy2, Axis("X")),
            Device(Diy3, Axis("X")),
        };
        var global = Global(
            (Diy1, Settings(useInGames: true)),
            (Diy2, Settings(useInGames: true)),
            (Diy3, Settings(useInGames: true)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, devices);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Diy1, "X"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), TargetOf(result, Diy2, "X"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Z), TargetOf(result, Diy3, "X"));
    }

    [Fact]
    public void ExistingTargetsArePreserved_AndSkipped()
    {
        var device = Device(Fanatec, Axis("X"), Axis("Y"));
        var global = Global((Fanatec, Settings(useInGames: true)));
        var profile = ProfileOf(
            (Profile.AxisKey(Fanatec, "X"), Entry(new VJoyTarget(1, VJoyAxis.X))));

        var result = VJoyAssigner.AssignMissing(profile, global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Fanatec, "X"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), TargetOf(result, Fanatec, "Y"));
    }

    [Fact]
    public void NinthAxis_GoesToDevice2()
    {
        var axes = Enumerable.Range(0, 9).Select(i => Axis($"A{i}")).ToArray();
        var device = Device(Fanatec, axes);
        var global = Global((Fanatec, Settings(useInGames: true)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.Sl1), TargetOf(result, Fanatec, "A7"));
        Assert.Equal(new VJoyTarget(2, VJoyAxis.X), TargetOf(result, Fanatec, "A8"));
        Assert.Equal(2, VJoyAssigner.RequiredVJoyDevices(result));
    }

    [Fact]
    public void TurningUseInGamesOff_ClearsTargets_KeepsTuning()
    {
        var device = Device(Fanatec, Axis("X"));
        var global = Global((Fanatec, Settings(useInGames: false)));
        var profile = ProfileOf(
            (Profile.AxisKey(Fanatec, "X"), Entry(new VJoyTarget(1, VJoyAxis.X), rawMin: 100, rawMax: 900)));

        var result = VJoyAssigner.AssignMissing(profile, global, [device]);

        var entry = result.Axes[Profile.AxisKey(Fanatec, "X")];
        Assert.Null(entry.Target);
        Assert.Equal(100, entry.Tuning.RawMin);
        Assert.Equal(900, entry.Tuning.RawMax);
        Assert.Equal(0, VJoyAssigner.RequiredVJoyDevices(result));
    }

    [Fact]
    public void NewEntry_DefaultsToLogicalRangeAndLinear()
    {
        var device = Device(Fanatec, Axis("X", logicalMin: 0, logicalMax: 4095));
        var global = Global((Fanatec, Settings(useInGames: true)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, [device]);

        var tuning = result.Axes[Profile.AxisKey(Fanatec, "X")].Tuning;
        Assert.Equal(0, tuning.RawMin);
        Assert.Equal(4095, tuning.RawMax);
        Assert.Equal(ResponseCurve.Linear, tuning.Curve);
    }

    [Fact]
    public void ExistingEntryWithoutTarget_GetsTargetAndKeepsTuning()
    {
        var device = Device(Fanatec, Axis("X"));
        var global = Global((Fanatec, Settings(useInGames: true)));
        var profile = ProfileOf(
            (Profile.AxisKey(Fanatec, "X"), Entry(null, rawMin: 100, rawMax: 900)));

        var result = VJoyAssigner.AssignMissing(profile, global, [device]);

        var entry = result.Axes[Profile.AxisKey(Fanatec, "X")];
        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), entry.Target);
        Assert.Equal(100, entry.Tuning.RawMin);
        Assert.Equal(900, entry.Tuning.RawMax);
    }

    [Fact]
    public void HiddenAxisOnEnabledDevice_ClearsItsTarget()
    {
        var device = Device(Fanatec, Axis("X"), Axis("R"));
        var global = Global((Fanatec, Settings(useInGames: true, hidden: "R")));
        var profile = ProfileOf(
            (Profile.AxisKey(Fanatec, "R"), Entry(new VJoyTarget(1, VJoyAxis.Sl1))));

        var result = VJoyAssigner.AssignMissing(profile, global, [device]);

        Assert.Null(TargetOf(result, Fanatec, "R"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Fanatec, "X"));
    }

    [Fact]
    public void DuplicateTargets_FirstOrdinalKeyKeeps_OtherIsReassigned()
    {
        var device = Device(Fanatec, Axis("A"), Axis("B"));
        var global = Global((Fanatec, Settings(useInGames: true)));
        var profile = ProfileOf(
            (Profile.AxisKey(Fanatec, "B"), Entry(new VJoyTarget(1, VJoyAxis.X))),
            (Profile.AxisKey(Fanatec, "A"), Entry(new VJoyTarget(1, VJoyAxis.X))));

        var result = VJoyAssigner.AssignMissing(profile, global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Fanatec, "A"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), TargetOf(result, Fanatec, "B"));
    }

    [Fact]
    public void DisconnectedEntries_AreUntouched_AndTheirTargetsStayReserved()
    {
        var device = Device(Fanatec, Axis("X"));
        var global = Global((Fanatec, Settings(useInGames: true)));
        var gone = Entry(new VJoyTarget(1, VJoyAxis.X), rawMin: 5, rawMax: 50);
        var profile = ProfileOf(
            (Profile.AxisKey("GONE", "X"), gone),
            (Profile.AxisKey(Fanatec, "X"), Entry(new VJoyTarget(1, VJoyAxis.X))));

        var result = VJoyAssigner.AssignMissing(profile, global, [device]);

        Assert.Equal(gone, result.Axes[Profile.AxisKey("GONE", "X")]);
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), TargetOf(result, Fanatec, "X"));
    }

    [Fact]
    public void AxesWithVJoyUsages_KeepTheirOwnAxis_RegardlessOfOrder()
    {
        // Fanatec CSL Pedals LCK report order: X, Y, Rx, Z.
        var device = Device(Fanatec,
            UsageAxis("X", 0x30), UsageAxis("Y", 0x31), UsageAxis("Rx", 0x33), UsageAxis("Z", 0x32));
        var global = Global((Fanatec, Settings(useInGames: true)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Fanatec, "X"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), TargetOf(result, Fanatec, "Y"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Z), TargetOf(result, Fanatec, "Z"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Rx), TargetOf(result, Fanatec, "Rx"));
    }

    [Fact]
    public void LaterAxisKeepsItsOwnAxis_EarlierUnmatchedAxisTakesTheNextFreeSlot()
    {
        // A Simulation Controls accelerator has no vJoy counterpart; it must not take Z away from the clutch.
        var device = Device(Fanatec, UsageAxis("Acc", 0xC4, usagePage: 0x02), UsageAxis("Z", 0x32), UsageAxis("X", 0x30));
        var global = Global((Fanatec, Settings(useInGames: true)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.Z), TargetOf(result, Fanatec, "Z"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Fanatec, "X"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), TargetOf(result, Fanatec, "Acc"));
    }

    [Fact]
    public void OwnAxisAlreadyClaimed_FallsBackToFirstFreeSlot()
    {
        var device = Device(Fanatec, UsageAxis("X", 0x30), UsageAxis("Z", 0x32));
        var global = Global((Fanatec, Settings(useInGames: true)));
        var profile = ProfileOf(
            (Profile.AxisKey(Fanatec, "X"), Entry(new VJoyTarget(1, VJoyAxis.Z))));

        var result = VJoyAssigner.AssignMissing(profile, global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.Z), TargetOf(result, Fanatec, "X"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Fanatec, "Z"));
    }

    [Fact]
    public void SameUsageOnTwoBoards_FirstConnectedKeepsTheAxis()
    {
        var devices = new[] { Device(Diy1, UsageAxis("Z", 0x32)), Device(Diy2, UsageAxis("Z", 0x32)) };
        var global = Global((Diy1, Settings(useInGames: true)), (Diy2, Settings(useInGames: true)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, devices);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.Z), TargetOf(result, Diy1, "Z"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.X), TargetOf(result, Diy2, "Z"));
    }

    [Fact]
    public void SliderAndDial_MapToSl0AndSl1()
    {
        var device = Device(Fanatec, UsageAxis("Dial", 0x37), UsageAxis("Slider", 0x36));
        var global = Global((Fanatec, Settings(useInGames: true)));

        var result = VJoyAssigner.AssignMissing(ProfileOf(), global, [device]);

        Assert.Equal(new VJoyTarget(1, VJoyAxis.Sl0), TargetOf(result, Fanatec, "Slider"));
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Sl1), TargetOf(result, Fanatec, "Dial"));
    }

    [Fact]
    public void RequiredVJoyDevices_IsZeroForEmptyProfile()
    {
        Assert.Equal(0, VJoyAssigner.RequiredVJoyDevices(ProfileOf()));
    }

    private static AxisInfo Axis(string key, int logicalMin = 0, int logicalMax = 1023) =>
        new(key, 0x01, 0x30, key, logicalMin, logicalMax);

    private static AxisInfo UsageAxis(string key, ushort usage, ushort usagePage = 0x01) =>
        new(key, usagePage, usage, key, 0, 1023);

    private static DeviceInfo Device(string key, params AxisInfo[] axes) =>
        new(key, $"HID\\{key}", 0x1234, 0x5678, $"Device {key}", null, $"loc-{key}", axes);

    private static DeviceSettings Settings(bool useInGames, params string[] hidden) =>
        new(null, useInGames, hidden.ToImmutableDictionary(a => a, a => new AxisSettings(null, true)), null, null);

    private static GlobalSettings Global(params (string Key, DeviceSettings Settings)[] devices) =>
        new() { Devices = devices.ToImmutableDictionary(d => d.Key, d => d.Settings) };

    private static AxisProfileEntry Entry(VJoyTarget? target, int rawMin = 0, int rawMax = 1023) =>
        new(new AxisTuning(rawMin, rawMax, ResponseCurve.Linear), target);

    private static Profile ProfileOf(params (string Key, AxisProfileEntry Entry)[] entries) =>
        new(Guid.NewGuid(), "Test", entries.ToImmutableDictionary(e => e.Key, e => e.Entry));

    private static VJoyTarget? TargetOf(Profile profile, string deviceKey, string axisKey) =>
        profile.Axes.TryGetValue(Profile.AxisKey(deviceKey, axisKey), out var entry) ? entry.Target : null;
}
