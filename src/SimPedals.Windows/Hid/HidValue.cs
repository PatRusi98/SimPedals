namespace SimPedals.Windows.Hid;

/// <summary>Conversion of raw HID report values.</summary>
internal static class HidValue
{
    /// <summary>
    /// Interprets the low <paramref name="bitSize"/> bits of <paramref name="value"/> as two's complement when the
    /// field is signed (<paramref name="logicalMin"/> &lt; 0); otherwise returns the value unchanged.
    /// </summary>
    internal static int SignExtend(uint value, int bitSize, int logicalMin)
    {
        if (logicalMin >= 0 || bitSize is <= 0 or >= 32) return unchecked((int)value);

        int shift = 32 - bitSize;
        return unchecked((int)(value << shift)) >> shift;
    }
}
