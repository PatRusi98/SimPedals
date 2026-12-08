using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SimPedals.Core.Model;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.HumanInterfaceDevice;
using Windows.Win32.Devices.Properties;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace SimPedals.Windows.Hid;

/// <summary>A HID device interface: its path and the device node it belongs to.</summary>
internal readonly record struct HidInterface(string Path, uint DevInst);

/// <summary>
/// A supported HID game controller collection with at least one axis. <c>IsComplete</c> is false when the product
/// name, location or instance id is a fallback because the device could not tell (yet).
/// </summary>
internal sealed record HidDeviceDescriptor(
    string Path, string InstanceId, ushort VendorId, ushort ProductId, string ProductName, string? SerialNumber,
    string LocationPath, ushort InputReportLength, IReadOnlyList<HidAxis> Axes, bool IsComplete)
{
    public RawDeviceId RawId => new(VendorId, ProductId, SerialNumber, LocationPath);

    public DeviceInfo ToDeviceInfo(string key) =>
        new(key, InstanceId, VendorId, ProductId, ProductName, SerialNumber, LocationPath, [.. Axes.Select(a => a.Info)]);
}

/// <summary>Finds HID game controllers via SetupAPI and reads their identity and axes.</summary>
internal static class HidDeviceEnumerator
{
    private const int MaxDeviceIdLength = 200; // MAX_DEVICE_ID_LEN
    private const int MaxHidStringBytes = 4093; // documented limit for HidD_Get*String buffers
    private const ushort VJoyVendorId = 0x1234;
    private const ushort VJoyProductId = 0xBEAD;

    /// <summary>
    /// Devices never offered as input: vJoy's own virtual joysticks (VID 0x1234, PID 0xBEAD), which carry SimPedals'
    /// output; reading them would let users map the output back into itself.
    /// </summary>
    internal static bool IsExcludedDevice(ushort vendorId, ushort productId) =>
        vendorId == VJoyVendorId && productId == VJoyProductId;

    /// <summary>True when nothing in a description is a fallback (see <see cref="HidDeviceDescriptor.IsComplete"/>).</summary>
    internal static bool IsComplete(bool productStringRead, string locationPath, bool instanceIdRead) =>
        productStringRead && locationPath.Length > 0 && instanceIdRead;

    /// <summary>All supported, describable HID game controllers currently present.</summary>
    internal static IReadOnlyList<HidDeviceDescriptor> Enumerate() =>
        [.. GetInterfaces().Select(i => TryDescribe(i, out _)).OfType<HidDeviceDescriptor>()];

    /// <summary>Present HID device interfaces (every HID collection, not only game controllers).</summary>
    internal static unsafe IReadOnlyList<HidInterface> GetInterfaces()
    {
        PInvoke.HidD_GetHidGuid(out var hidGuid);
        using var set = PInvoke.SetupDiGetClassDevs(hidGuid, null, HWND.Null,
            SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_PRESENT | SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_DEVICEINTERFACE);
        if (set.IsInvalid)
        {
            Trace.TraceWarning($"SimPedals HID: SetupDiGetClassDevs failed ({Marshal.GetLastPInvokeError()}).");
            return [];
        }

        var result = new List<HidInterface>();
        var iface = new NativeMethods.SP_DEVICE_INTERFACE_DATA { cbSize = (uint)sizeof(NativeMethods.SP_DEVICE_INTERFACE_DATA) };
        for (uint i = 0; NativeMethods.SetupDiEnumDeviceInterfaces(set, 0, hidGuid, i, ref iface); i++)
        {
            var devInfo = new NativeMethods.SP_DEVINFO_DATA { cbSize = (uint)sizeof(NativeMethods.SP_DEVINFO_DATA) };
            NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref iface, null, 0, out uint required, ref devInfo);
            if (required <= NativeMethods.InterfaceDetailDataSize) continue;

            var buffer = (byte*)NativeMemory.AllocZeroed(required + sizeof(char));
            try
            {
                *(uint*)buffer = NativeMethods.InterfaceDetailDataSize;
                if (!NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref iface, buffer, required, out _, ref devInfo)) continue;
                result.Add(new HidInterface(new string((char*)(buffer + NativeMethods.InterfaceDetailPathOffset)), devInfo.DevInst));
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }
        return result;
    }

    /// <summary>
    /// Describes a HID interface, or returns null if it is not a supported game controller collection, has no axes,
    /// or cannot be queried. <paramref name="queried"/> is false when the device could not be queried (worth retrying
    /// later), true when the answer is final. Opens the device without read access, so it works while another program
    /// reads it.
    /// </summary>
    internal static HidDeviceDescriptor? TryDescribe(HidInterface iface, out bool queried)
    {
        queried = false;
        using var handle = Open(iface.Path, forReading: false);
        if (handle.IsInvalid) return null;
        if (!TryReadCaps(handle, out var caps, out var axes)) return null;
        if (!HidUsages.IsSupportedCollection(caps.UsagePage, caps.Usage) || axes.Count == 0)
        {
            queried = true;
            return null;
        }
        if (!PInvoke.HidD_GetAttributes(handle, out var attributes)) return null;
        queried = true;
        if (IsExcludedDevice(attributes.VendorID, attributes.ProductID)) return null;

        var productString = ReadHidString(handle, product: true);
        var serial = ReadHidString(handle, product: false);
        var deviceId = GetDeviceId(iface.DevInst);
        var location = GetParentLocation(iface.DevInst);
        return new HidDeviceDescriptor(iface.Path, deviceId ?? iface.Path, attributes.VendorID, attributes.ProductID,
            productString ?? $"HID device VID_{attributes.VendorID:X4}&PID_{attributes.ProductID:X4}",
            serial, location, caps.InputReportByteLength, axes,
            IsComplete(productString is not null, location, deviceId is not null));
    }

    /// <summary>The axes of the HID collection at <paramref name="devicePath"/>, or null if it cannot be queried.</summary>
    internal static IReadOnlyList<HidAxis>? TryReadAxes(string devicePath)
    {
        using var handle = Open(devicePath, forReading: false);
        return !handle.IsInvalid && TryReadCaps(handle, out _, out var axes) ? axes : null;
    }

    /// <summary>
    /// Opens a HID collection, shared for read and write. For reading: <c>GENERIC_READ</c> and overlapped I/O;
    /// otherwise no access rights (attributes, strings and caps only). Check <see cref="SafeHandle.IsInvalid"/>.
    /// </summary>
    internal static SafeFileHandle Open(string path, bool forReading) =>
        PInvoke.CreateFile(path,
            forReading ? (uint)GENERIC_ACCESS_RIGHTS.GENERIC_READ : 0u,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            forReading ? FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED : 0,
            null);

    private static bool TryReadCaps(SafeFileHandle handle, out HIDP_CAPS caps, out IReadOnlyList<HidAxis> axes)
    {
        caps = default;
        axes = [];
        if (!PInvoke.HidD_GetPreparsedData(handle, out var preparsedHandle)) return false;
        using (preparsedHandle)
        {
            var preparsed = (PHIDP_PREPARSED_DATA)preparsedHandle.DangerousGetHandle();
            if (PInvoke.HidP_GetCaps(preparsed, out caps) != NTSTATUS.HIDP_STATUS_SUCCESS) return false;
            if (caps.NumberInputValueCaps == 0) return true;

            var valueCaps = new HIDP_VALUE_CAPS[caps.NumberInputValueCaps];
            ushort count = caps.NumberInputValueCaps;
            if (PInvoke.HidP_GetValueCaps(HIDP_REPORT_TYPE.HidP_Input, valueCaps, ref count, preparsed) != NTSTATUS.HIDP_STATUS_SUCCESS)
                return false;

            axes = HidUsages.SelectAxes(valueCaps.Take(count).Select(ToValueCap));
            return true;
        }
    }

    private static HidValueCap ToValueCap(HIDP_VALUE_CAPS c)
    {
        bool isRange = c.IsRange;
        ushort usageMin = isRange ? c.Anonymous.Range.UsageMin : c.Anonymous.NotRange.Usage;
        ushort usageMax = isRange ? c.Anonymous.Range.UsageMax : c.Anonymous.NotRange.Usage;
        return new HidValueCap(c.UsagePage, usageMin, usageMax, isRange, c.LinkCollection, c.ReportID, c.BitSize,
            c.ReportCount, c.LogicalMin, c.LogicalMax);
    }

    /// <summary>Product (or serial number) string; null if missing, empty or not readable.</summary>
    private static string? ReadHidString(SafeFileHandle handle, bool product)
    {
        Span<byte> buffer = stackalloc byte[MaxHidStringBytes + 1];
        buffer.Clear();
        bool ok = product
            ? PInvoke.HidD_GetProductString(handle, buffer[..MaxHidStringBytes])
            : PInvoke.HidD_GetSerialNumberString(handle, buffer[..MaxHidStringBytes]);
        if (!ok) return null;

        var chars = MemoryMarshal.Cast<byte, char>(buffer[..(MaxHidStringBytes & ~1)]);
        int end = chars.IndexOf('\0');
        var text = new string(end < 0 ? chars : chars[..end]).Trim();
        return text.Length == 0 ? null : text;
    }

    private static string? GetDeviceId(uint devInst)
    {
        Span<char> buffer = stackalloc char[MaxDeviceIdLength + 1];
        buffer.Clear();
        if (PInvoke.CM_Get_Device_IDW(devInst, buffer, 0) != CONFIGRET.CR_SUCCESS) return null;
        int end = buffer.IndexOf('\0');
        return new string(end < 0 ? buffer : buffer[..end]);
    }

    /// <summary>First <c>DEVPKEY_Device_LocationPaths</c> entry of the parent (USB) node; else the parent's instance id; else "".</summary>
    private static string GetParentLocation(uint devInst)
    {
        if (PInvoke.CM_Get_Parent(out uint parent, devInst, 0) != CONFIGRET.CR_SUCCESS) return "";
        return GetFirstLocationPath(parent) ?? GetDeviceId(parent) ?? "";
    }

    private static string? GetFirstLocationPath(uint devInst)
    {
        uint size = 0;
        var result = PInvoke.CM_Get_DevNode_Property(devInst, PInvoke.DEVPKEY_Device_LocationPaths, out _, [], ref size, 0);
        if (result != CONFIGRET.CR_BUFFER_SMALL || size == 0) return null;

        var buffer = new byte[size];
        if (PInvoke.CM_Get_DevNode_Property(devInst, PInvoke.DEVPKEY_Device_LocationPaths, out var type, buffer, ref size, 0)
                != CONFIGRET.CR_SUCCESS
            || type != DEVPROPTYPE.DEVPROP_TYPE_STRING_LIST)
            return null;

        var chars = MemoryMarshal.Cast<byte, char>(buffer.AsSpan(0, (int)size & ~1));
        int end = chars.IndexOf('\0');
        var first = new string(end < 0 ? chars : chars[..end]);
        return first.Length == 0 ? null : first;
    }
}
