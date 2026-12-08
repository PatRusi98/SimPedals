using SimPedals.Windows.Hid;

namespace SimPedals.Windows.Tests;

public class HidUsagesTests
{
    [Theory]
    [InlineData(0x01, 0x30, "X")]
    [InlineData(0x01, 0x31, "Y")]
    [InlineData(0x01, 0x32, "Z")]
    [InlineData(0x01, 0x33, "Rx")]
    [InlineData(0x01, 0x34, "Ry")]
    [InlineData(0x01, 0x35, "Rz")]
    [InlineData(0x01, 0x36, "Slider")]
    [InlineData(0x01, 0x37, "Dial")]
    [InlineData(0x01, 0x38, "Wheel")]
    [InlineData(0x02, 0xBA, "Rudder")]
    [InlineData(0x02, 0xBB, "Throttle")]
    [InlineData(0x02, 0xC4, "Accelerator")]
    [InlineData(0x02, 0xC5, "Brake")]
    [InlineData(0x02, 0xC6, "Clutch")]
    [InlineData(0x02, 0xC8, "Steering")]
    public void DefaultName_ForAxisUsages(ushort page, ushort usage, string expected) =>
        Assert.Equal(expected, HidUsages.DefaultName(page, usage));

    [Fact]
    public void DefaultName_ForUnknownUsage_IsHexPair() => Assert.Equal("FF00:01", HidUsages.DefaultName(0xFF00, 0x01));

    [Theory]
    [InlineData(0x01, 0x04, true)]
    [InlineData(0x01, 0x05, true)]
    [InlineData(0x01, 0x08, true)]
    [InlineData(0x02, 0x01, true)]
    [InlineData(0x02, 0x02, true)]
    [InlineData(0x01, 0x02, false)] // mouse
    [InlineData(0x01, 0x06, false)] // keyboard
    [InlineData(0x0C, 0x01, false)] // consumer control
    [InlineData(0xFF00, 0x01, false)] // vendor
    public void IsSupportedCollection(ushort page, ushort usage, bool expected) =>
        Assert.Equal(expected, HidUsages.IsSupportedCollection(page, usage));

    [Theory]
    [InlineData(0x01, 0x30, true)]
    [InlineData(0x01, 0x38, true)]
    [InlineData(0x01, 0x39, false)] // hat switch
    [InlineData(0x01, 0x2F, false)]
    [InlineData(0x02, 0xBA, true)]
    [InlineData(0x02, 0xC8, true)]
    [InlineData(0x02, 0xC7, false)] // shifter
    [InlineData(0x09, 0x01, false)] // button
    [InlineData(0xFF00, 0x30, false)]
    public void IsAxisUsage(ushort page, ushort usage, bool expected) =>
        Assert.Equal(expected, HidUsages.IsAxisUsage(page, usage));

    [Fact]
    public void SelectAxes_KeepsOnlyAxisUsages_WithKeysAndNames()
    {
        var axes = HidUsages.SelectAxes([
            Cap(0x01, 0x30, logicalMax: 65535),
            Cap(0x01, 0x39, logicalMax: 7),          // hat switch
            Cap(0xFF00, 0x01, logicalMax: 255),      // vendor value
            Cap(0x02, 0xC5, logicalMax: 1023, bitSize: 10),
        ]);

        Assert.Equal(["1:48#0", "2:197#0"], axes.Select(a => a.Info.Key));
        Assert.Equal(["X", "Brake"], axes.Select(a => a.Info.DefaultName));
        Assert.Equal((ushort)0x02, axes[1].Info.UsagePage);
        Assert.Equal((ushort)0xC5, axes[1].Info.Usage);
        Assert.Equal(1023, axes[1].Info.LogicalMax);
        Assert.Equal((ushort)10, axes[1].BitSize);
    }

    [Fact]
    public void SelectAxes_ExpandsUsageRanges()
    {
        var axes = HidUsages.SelectAxes([Range(0x01, 0x30, 0x33, logicalMax: 4095, bitSize: 12, reportId: 3, linkCollection: 2)]);

        Assert.Equal(["X", "Y", "Z", "Rx"], axes.Select(a => a.Info.DefaultName));
        Assert.All(axes, a =>
        {
            Assert.Equal(4095, a.Info.LogicalMax);
            Assert.Equal((byte)3, a.ReportId);
            Assert.Equal((ushort)2, a.LinkCollection);
        });
    }

    [Fact]
    public void SelectAxes_RangeSkipsNonAxisUsagesInside()
    {
        var axes = HidUsages.SelectAxes([Range(0x01, 0x37, 0x3A, logicalMax: 255)]);

        Assert.Equal(["Dial", "Wheel"], axes.Select(a => a.Info.DefaultName));
    }

    [Fact]
    public void SelectAxes_DuplicateUsages_GetIncreasingIndex()
    {
        var axes = HidUsages.SelectAxes([
            Cap(0x01, 0x36, logicalMax: 255, linkCollection: 1),
            Cap(0x01, 0x30, logicalMax: 255),
            Cap(0x01, 0x36, logicalMax: 255, linkCollection: 2),
        ]);

        Assert.Equal(["1:54#0", "1:48#0", "1:54#1"], axes.Select(a => a.Info.Key));
        Assert.Equal([(ushort)1, (ushort)0, (ushort)2], axes.Select(a => a.LinkCollection));
    }

    [Fact]
    public void SelectAxes_SkipsUsageValueArrays()
    {
        // A single (non-range) usage with ReportCount > 1 is a value array, not readable with HidP_GetUsageValue.
        var axes = HidUsages.SelectAxes([Cap(0x01, 0x30, logicalMax: 255, reportCount: 4)]);

        Assert.Empty(axes);
    }

    [Fact]
    public void SelectAxes_KeepsSignedLogicalRange()
    {
        var axes = HidUsages.SelectAxes([Cap(0x01, 0x30, logicalMin: -32768, logicalMax: 32767)]);

        Assert.Equal(-32768, axes[0].Info.LogicalMin);
        Assert.Equal(32767, axes[0].Info.LogicalMax);
    }

    [Fact]
    public void SelectAxes_RepairsUnsignedLogicalMaxParsedAsNegative()
    {
        // Descriptor declares 0..65535 in a 2-byte item: the parser reads Logical Maximum 0xFFFF as -1.
        var axes = HidUsages.SelectAxes([Cap(0x01, 0x30, logicalMin: 0, logicalMax: -1, bitSize: 16)]);

        Assert.Equal(0, axes[0].Info.LogicalMin);
        Assert.Equal(65535, axes[0].Info.LogicalMax);
    }

    private static HidValueCap Cap(ushort page, ushort usage, int logicalMax, int logicalMin = 0, ushort bitSize = 16,
        ushort reportCount = 1, byte reportId = 0, ushort linkCollection = 0) =>
        new(page, usage, usage, IsRange: false, linkCollection, reportId, bitSize, reportCount, logicalMin, logicalMax);

    private static HidValueCap Range(ushort page, ushort usageMin, ushort usageMax, int logicalMax, int logicalMin = 0,
        ushort bitSize = 16, byte reportId = 0, ushort linkCollection = 0) =>
        new(page, usageMin, usageMax, IsRange: true, linkCollection, reportId, bitSize, (ushort)(usageMax - usageMin + 1), logicalMin, logicalMax);
}
