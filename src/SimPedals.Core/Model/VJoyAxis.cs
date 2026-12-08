namespace SimPedals.Core.Model;

/// <summary>vJoy axes in HID usage order (X = 0x30 ... Sl1 = 0x37).</summary>
public enum VJoyAxis { X, Y, Z, Rx, Ry, Rz, Sl0, Sl1 }

/// <summary>A vJoy device and the axis on it that an input is written to.</summary>
public readonly record struct VJoyTarget(uint DeviceId, VJoyAxis Axis)
{
    /// <summary>HID Generic Desktop usage code of this axis.</summary>
    public int HidUsage => 0x30 + (int)Axis;
}
