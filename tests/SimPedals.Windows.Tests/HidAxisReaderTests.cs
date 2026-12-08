using SimPedals.Windows.Hid;

namespace SimPedals.Windows.Tests;

public class HidAxisReaderTests
{
    [Theory]
    [InlineData(65u, 65, true)]
    [InlineData(0u, 65, false)]   // empty answer must not publish zeros as real values
    [InlineData(64u, 65, false)]  // short answer
    [InlineData(66u, 65, false)]
    [InlineData(0u, 0, false)]
    public void IsCompleteReport_OnlyTheFullInputReportLength(uint bytes, int reportLength, bool expected) =>
        Assert.Equal(expected, HidAxisReader.IsCompleteReport(bytes, reportLength));
}
