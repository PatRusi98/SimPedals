using System.Text.Json;
using SimPedals.Core.Model;
using SimPedals.Windows.Hid;

namespace SimPedals.Windows.Tests;

public class DeviceReportTests
{
    private static readonly DeviceInfo Device = new(
        "VID_0EB7&PID_6205&LOC_PCIROOT(0)#USBROOT(0)#USB(2)", @"HID\VID_0EB7&PID_6205\6&3A677CF2&0&0000",
        0x0EB7, 0x6205, "FANATEC CSL Pedals LCK", null, "PCIROOT(0)#USBROOT(0)#USB(2)",
        [new AxisInfo("1:48#0", 0x01, 0x30, "X", 0, 65535), new AxisInfo("2:197#0", 0x02, 0xC5, "Brake", -512, 511)]);

    [Fact]
    public void ToJson_ContainsIdentityAndAxes()
    {
        var json = DeviceReport.ToJson(Device, @"\\?\hid#does-not-exist#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        var root = JsonDocument.Parse(json).RootElement;

        Assert.Equal("0x0EB7", root.GetProperty("vendorId").GetString());
        Assert.Equal("0x6205", root.GetProperty("productId").GetString());
        Assert.Equal("FANATEC CSL Pedals LCK", root.GetProperty("productName").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("serialNumber").ValueKind);
        Assert.Equal("PCIROOT(0)#USBROOT(0)#USB(2)", root.GetProperty("locationPath").GetString());
        Assert.Equal(@"HID\VID_0EB7&PID_6205\6&3A677CF2&0&0000", root.GetProperty("instanceId").GetString());
        Assert.Equal(@"\\?\hid#does-not-exist#{4d1e55b2-f16f-11cf-88cb-001111000030}", root.GetProperty("devicePath").GetString());
        Assert.Equal(Device.Key, root.GetProperty("key").GetString());

        var axes = root.GetProperty("axes").EnumerateArray().ToList();
        Assert.Equal(2, axes.Count);
        Assert.Equal("1:48#0", axes[0].GetProperty("key").GetString());
        Assert.Equal("0x01", axes[0].GetProperty("usagePage").GetString());
        Assert.Equal("0x30", axes[0].GetProperty("usage").GetString());
        Assert.Equal("X", axes[0].GetProperty("defaultName").GetString());
        Assert.Equal(0, axes[0].GetProperty("logicalMin").GetInt32());
        Assert.Equal(65535, axes[0].GetProperty("logicalMax").GetInt32());
        Assert.Equal("0xC5", axes[1].GetProperty("usage").GetString());
        Assert.Equal(-512, axes[1].GetProperty("logicalMin").GetInt32());
        // The device path does not exist, so the bit size cannot be read.
        Assert.Equal(JsonValueKind.Null, axes[0].GetProperty("bitSize").ValueKind);
    }

    [Fact]
    public void ToJson_IsIndented_AndKeepsAmpersandsReadable()
    {
        var json = DeviceReport.ToJson(Device, "x");

        Assert.Contains("\n  \"", json);
        Assert.Contains("VID_0EB7&PID_6205", json);
    }
}
