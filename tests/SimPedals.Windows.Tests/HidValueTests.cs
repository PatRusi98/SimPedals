using SimPedals.Windows.Hid;

namespace SimPedals.Windows.Tests;

public class HidValueTests
{
    [Theory]
    [InlineData(0xFFFFu, 16, -32768, -1)]
    [InlineData(0x7FFFu, 16, -32768, 32767)]
    [InlineData(0x3FFu, 10, 0, 1023)]
    public void SignExtend_Works(uint v, int bits, int min, int expected) => Assert.Equal(expected, HidValue.SignExtend(v, bits, min));

    [Theory]
    [InlineData(0x8000u, 16, -32768, -32768)]
    [InlineData(0x80u, 8, -127, -128)]
    [InlineData(0x200u, 10, -512, -512)]
    [InlineData(0x1FFu, 10, -512, 511)]
    [InlineData(0xFFFFFFFFu, 32, int.MinValue, -1)]
    public void SignExtend_NegativeLogicalMin_UsesTopBitAsSign(uint v, int bits, int min, int expected) =>
        Assert.Equal(expected, HidValue.SignExtend(v, bits, min));

    [Theory]
    [InlineData(0xFFFFu, 16, 0, 65535)]
    [InlineData(0x80u, 8, 0, 128)]
    public void SignExtend_NonNegativeLogicalMin_KeepsValueUnsigned(uint v, int bits, int min, int expected) =>
        Assert.Equal(expected, HidValue.SignExtend(v, bits, min));
}
