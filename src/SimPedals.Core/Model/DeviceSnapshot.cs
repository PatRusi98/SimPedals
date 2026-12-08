namespace SimPedals.Core.Model;

/// <summary>A connected HID device and its axes. <c>InstanceId</c> is the HID device instance id used by HidHide.</summary>
public sealed record DeviceInfo(string Key, string InstanceId, ushort VendorId, ushort ProductId, string ProductName, string? SerialNumber, string LocationPath, IReadOnlyList<AxisInfo> Axes);

/// <summary>A HID axis of a device. <c>Key</c> is <c>UsagePage:Usage#index</c>, index being the 0-based occurrence of that usage.</summary>
public sealed record AxisInfo(string Key, ushort UsagePage, ushort Usage, string DefaultName, int LogicalMin, int LogicalMax);

/// <summary>One raw reading of a device axis.</summary>
public readonly record struct AxisSample(string DeviceKey, string AxisKey, int Raw);
