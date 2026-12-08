using SimPedals.Windows.Hid;

namespace SimPedals.Windows.Tests;

/// <summary>Hardware detection for hardware-gated tests.</summary>
internal static class HidInputProbe
{
    /// <summary>True if a supported HID game controller with this vendor id is connected.</summary>
    public static bool HasVid(ushort vendorId) => HidDeviceEnumerator.Enumerate().Any(d => d.VendorId == vendorId);
}
