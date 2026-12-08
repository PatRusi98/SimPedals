using SimPedals.Core.Model;

namespace SimPedals.Core.Tests;

public class DeviceIdentityTests
{
    [Fact] public void UsesSerialWhenUnique() => Assert.Equal("VID_0EB7&PID_6205&SN_ABC", DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(0x0EB7,0x6205,"ABC","PCIROOT(0)#USB(2)") })[0]);
    [Fact] public void FallsBackToLocationWithoutSerial() => Assert.Equal("VID_2341&PID_8036&LOC_PCIROOT(0)#USB(3)", DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(0x2341,0x8036,null,"PCIROOT(0)#USB(3)") })[0]);
    [Fact] public void DuplicateSerials_FallBackToLocation() { var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(0x2341,0x8036,"HIDGF","L3"), new RawDeviceId(0x2341,0x8036,"HIDGF","L4") }); Assert.Equal(new[]{"VID_2341&PID_8036&LOC_L3","VID_2341&PID_8036&LOC_L4"}, k); }
    [Fact] public void KeysAreDistinctForIdenticalBoards() { var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2,"","L3"), new RawDeviceId(1,2,"","L4"), new RawDeviceId(1,2,"","L5") }); Assert.Equal(3, k.Distinct().Count()); }

    [Fact]
    public void IdenticalLocation_GetsOrdinalSuffixFromSecondDeviceOn()
    {
        var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2,null,"L3"), new RawDeviceId(1,2,null,"L3"), new RawDeviceId(1,2,"","L3") });
        Assert.Equal(new[]{"VID_0001&PID_0002&LOC_L3","VID_0001&PID_0002&LOC_L3#2","VID_0001&PID_0002&LOC_L3#3"}, k);
    }

    [Fact]
    public void WhitespaceOnlySerial_IsTreatedAsMissing()
    {
        var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2,"   ","L3") });
        Assert.Equal("VID_0001&PID_0002&LOC_L3", k[0]);
    }

    [Fact]
    public void SerialIsTrimmedBeforeUse()
    {
        var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2," ABC ","L3") });
        Assert.Equal("VID_0001&PID_0002&SN_ABC", k[0]);
    }

    [Fact]
    public void SerialComparison_IsCaseSensitive()
    {
        var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2,"abc","L3"), new RawDeviceId(1,2,"ABC","L4") });
        Assert.Equal(new[]{"VID_0001&PID_0002&SN_abc","VID_0001&PID_0002&SN_ABC"}, k);
    }

    [Fact]
    public void SerialUniqueness_IsScopedToVidPid()
    {
        var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2,"S","L1"), new RawDeviceId(1,3,"S","L2") });
        Assert.Equal(new[]{"VID_0001&PID_0002&SN_S","VID_0001&PID_0003&SN_S"}, k);
    }

    [Fact]
    public void DuplicateSerial_DifferingOnlyByWhitespace_FallsBackToLocation()
    {
        var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2,"HIDGF","L3"), new RawDeviceId(1,2," HIDGF ","L4") });
        Assert.Equal(new[]{"VID_0001&PID_0002&LOC_L3","VID_0001&PID_0002&LOC_L4"}, k);
    }

    [Fact]
    public void EmptyInput_ReturnsEmptyList()
    {
        Assert.Empty(DeviceIdentity.AssignKeys(Array.Empty<RawDeviceId>()));
    }

    [Fact]
    public void VJoyTarget_HidUsage_FollowsHidUsageTable()
    {
        Assert.Equal(0x30, new VJoyTarget(1, VJoyAxis.X).HidUsage);
        Assert.Equal(0x35, new VJoyTarget(1, VJoyAxis.Rz).HidUsage);
        Assert.Equal(0x37, new VJoyTarget(1, VJoyAxis.Sl1).HidUsage);
    }
}
