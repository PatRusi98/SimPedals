using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SimPedals.Core.Model;

namespace SimPedals.Windows.Hid;

/// <summary>"Export device report": a human-readable JSON dump of a device's identity and axes for bug reports.</summary>
public static class DeviceReport
{
    /// <summary>
    /// Indented JSON with the device identity (VID/PID in hex, product name, serial, location path, instance id,
    /// device path, key) and each axis (usage page, usage, default name, logical range). Bit size and report id are
    /// read from the device at <paramref name="devicePath"/> and are null if it cannot be queried.
    /// </summary>
    public static string ToJson(DeviceInfo device, string devicePath)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(devicePath);

        var hidAxes = HidDeviceEnumerator.TryReadAxes(devicePath)?.ToDictionary(a => a.Info.Key, StringComparer.Ordinal);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep '&', '\' and '#' of ids readable; not for HTML
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("productName", device.ProductName);
            writer.WriteString("vendorId", $"0x{device.VendorId:X4}");
            writer.WriteString("productId", $"0x{device.ProductId:X4}");
            writer.WriteString("serialNumber", device.SerialNumber);
            writer.WriteString("locationPath", device.LocationPath);
            writer.WriteString("instanceId", device.InstanceId);
            writer.WriteString("devicePath", devicePath);
            writer.WriteString("key", device.Key);

            writer.WriteStartArray("axes");
            foreach (var axis in device.Axes)
            {
                HidAxis? hid = null;
                hidAxes?.TryGetValue(axis.Key, out hid);

                writer.WriteStartObject();
                writer.WriteString("key", axis.Key);
                writer.WriteString("usagePage", $"0x{axis.UsagePage:X2}");
                writer.WriteString("usage", $"0x{axis.Usage:X2}");
                writer.WriteString("defaultName", axis.DefaultName);
                writer.WriteNumber("logicalMin", axis.LogicalMin);
                writer.WriteNumber("logicalMax", axis.LogicalMax);
                WriteNullableNumber(writer, "bitSize", hid?.BitSize);
                WriteNullableNumber(writer, "reportId", hid?.ReportId);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } v) writer.WriteNumber(name, v);
        else writer.WriteNull(name);
    }
}
