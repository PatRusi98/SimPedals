using SimPedals.Core.Model;

namespace SimPedals.Windows.Hid;

/// <summary>An input value capability of a HID collection (managed copy of <c>HIDP_VALUE_CAPS</c>).</summary>
internal readonly record struct HidValueCap(
    ushort UsagePage, ushort UsageMin, ushort UsageMax, bool IsRange, ushort LinkCollection, byte ReportId,
    ushort BitSize, ushort ReportCount, int LogicalMin, int LogicalMax);

/// <summary>An axis of a device plus what is needed to read it from an input report.</summary>
internal sealed record HidAxis(AxisInfo Info, ushort LinkCollection, byte ReportId, ushort BitSize);

/// <summary>Which HID collections and usages SimPedals treats as game controllers and axes.</summary>
internal static class HidUsages
{
    internal const ushort GenericDesktopPage = 0x01;
    internal const ushort SimulationPage = 0x02;

    /// <summary>Top-level collections read by SimPedals: Joystick, Gamepad, Multi-axis controller, or any Simulation control.</summary>
    internal static bool IsSupportedCollection(ushort usagePage, ushort usage) =>
        usagePage == SimulationPage || (usagePage == GenericDesktopPage && usage is 0x04 or 0x05 or 0x08);

    /// <summary>Generic Desktop X..Wheel (0x30–0x38) and the Simulation rudder, throttle, accelerator, brake, clutch and steering.</summary>
    internal static bool IsAxisUsage(ushort usagePage, ushort usage) => usagePage switch
    {
        GenericDesktopPage => usage is >= 0x30 and <= 0x38,
        SimulationPage => usage is 0xBA or 0xBB or 0xC4 or 0xC5 or 0xC6 or 0xC8,
        _ => false,
    };

    internal static string DefaultName(ushort usagePage, ushort usage) => (usagePage, usage) switch
    {
        (GenericDesktopPage, 0x30) => "X",
        (GenericDesktopPage, 0x31) => "Y",
        (GenericDesktopPage, 0x32) => "Z",
        (GenericDesktopPage, 0x33) => "Rx",
        (GenericDesktopPage, 0x34) => "Ry",
        (GenericDesktopPage, 0x35) => "Rz",
        (GenericDesktopPage, 0x36) => "Slider",
        (GenericDesktopPage, 0x37) => "Dial",
        (GenericDesktopPage, 0x38) => "Wheel",
        (SimulationPage, 0xBA) => "Rudder",
        (SimulationPage, 0xBB) => "Throttle",
        (SimulationPage, 0xC4) => "Accelerator",
        (SimulationPage, 0xC5) => "Brake",
        (SimulationPage, 0xC6) => "Clutch",
        (SimulationPage, 0xC8) => "Steering",
        _ => $"{usagePage:X2}:{usage:X2}",
    };

    /// <summary>
    /// The axes among input value caps, in cap order with usage ranges expanded. Axis keys are
    /// <c>UsagePage:Usage#index</c> (decimal), index counting earlier axes with the same usage.
    /// Usage value arrays (one usage with ReportCount &gt; 1) are skipped: they cannot be read as a single value.
    /// </summary>
    internal static IReadOnlyList<HidAxis> SelectAxes(IEnumerable<HidValueCap> caps)
    {
        ArgumentNullException.ThrowIfNull(caps);

        var axes = new List<HidAxis>();
        var occurrences = new Dictionary<(ushort Page, ushort Usage), int>();
        foreach (var cap in caps)
        {
            if (!cap.IsRange && cap.ReportCount > 1) continue;

            int logicalMax = RepairLogicalMax(cap);
            for (int u = cap.UsageMin; u <= cap.UsageMax; u++)
            {
                var usage = (ushort)u;
                if (!IsAxisUsage(cap.UsagePage, usage)) continue;

                int index = occurrences.GetValueOrDefault((cap.UsagePage, usage));
                occurrences[(cap.UsagePage, usage)] = index + 1;
                var info = new AxisInfo($"{cap.UsagePage}:{usage}#{index}", cap.UsagePage, usage,
                    DefaultName(cap.UsagePage, usage), cap.LogicalMin, logicalMax);
                axes.Add(new HidAxis(info, cap.LinkCollection, cap.ReportId, cap.BitSize));
            }
        }
        return axes;
    }

    /// <summary>
    /// HID logical limits are signed, so a descriptor declaring e.g. 0..65535 in a 2-byte item yields
    /// Logical Maximum -1. With a non-negative minimum the field is unsigned: reinterpret the maximum in BitSize bits.
    /// </summary>
    private static int RepairLogicalMax(HidValueCap cap)
    {
        if (cap.LogicalMin < 0 || cap.LogicalMax >= cap.LogicalMin || cap.BitSize is 0 or >= 32) return cap.LogicalMax;
        return (int)((uint)cap.LogicalMax & ((1u << cap.BitSize) - 1));
    }
}
