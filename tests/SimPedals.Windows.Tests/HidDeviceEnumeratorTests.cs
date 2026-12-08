using SimPedals.Windows.Hid;

namespace SimPedals.Windows.Tests;

public class HidDeviceEnumeratorTests
{
    [Theory]
    [InlineData(0x1234, 0xBEAD, true)]  // vJoy virtual device
    [InlineData(0x1234, 0xBEAE, false)]
    [InlineData(0x1235, 0xBEAD, false)]
    [InlineData(0x0EB7, 0x6205, false)] // Fanatec CSL Pedals LCK
    public void IsExcludedDevice_OnlyVJoy(ushort vid, ushort pid, bool expected) =>
        Assert.Equal(expected, HidDeviceEnumerator.IsExcludedDevice(vid, pid));

    [Fact]
    public void IsComplete_WhenEverythingWasReadFromTheDevice() =>
        Assert.True(HidDeviceEnumerator.IsComplete(productStringRead: true, locationPath: "PCIROOT(0)#USB(2)", instanceIdRead: true));

    [Theory]
    [InlineData(false, "PCIROOT(0)#USB(2)", true)] // product name fell back to "HID device VID_..."
    [InlineData(true, "", true)]                   // no location path and no parent id
    [InlineData(true, "PCIROOT(0)#USB(2)", false)] // instance id fell back to the device path
    public void IsComplete_FalseForAnyFallback(bool productStringRead, string locationPath, bool instanceIdRead) =>
        Assert.False(HidDeviceEnumerator.IsComplete(productStringRead, locationPath, instanceIdRead));
}
