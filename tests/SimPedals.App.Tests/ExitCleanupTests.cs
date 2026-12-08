using SimPedals.App.Lifetime;

namespace SimPedals.App.Tests;

public sealed class ExitCleanupTests
{
    [Fact]
    public void RunAll_RunsEveryStepInOrder()
    {
        var ran = new List<int>();

        ExitCleanup.RunAll(() => ran.Add(1), () => ran.Add(2), () => ran.Add(3));

        Assert.Equal([1, 2, 3], ran);
    }

    [Fact]
    public void RunAll_AFailingStep_DoesNotStopTheLaterOnes_AndIsRethrownAtTheEnd()
    {
        var ran = new List<int>();

        var error = Assert.Throws<AggregateException>(() => ExitCleanup.RunAll(
            () => throw new InvalidOperationException("stop output failed"),
            () => ran.Add(2),
            () => throw new IOException("dispose failed"),
            () => ran.Add(4))); // the tray icon: must always be disposed

        Assert.Equal([2, 4], ran);
        Assert.Equal(["stop output failed", "dispose failed"], error.InnerExceptions.Select(e => e.Message));
    }
}
