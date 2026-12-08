using SimPedals.Core.Model;
using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests;

public class VJoyConfiguratorTests
{
    private const string ConfigExe = @"C:\Program Files\vJoy\x64\vJoyConfig.exe";

    private readonly List<(string Exe, string Args)> _runs = [];

    [Fact]
    public void BuildArguments_AllAxes()
    {
        Assert.Equal("1 -f -a x y z rx ry rz sl0 sl1", VJoyConfigurator.BuildArguments(1, Enum.GetValues<VJoyAxis>()));
    }

    [Fact]
    public void BuildArguments_SortsInHidOrder_AndRemovesDuplicates()
    {
        Assert.Equal("3 -f -a x rz sl1", VJoyConfigurator.BuildArguments(3, [VJoyAxis.Sl1, VJoyAxis.X, VJoyAxis.Rz, VJoyAxis.X]));
    }

    [Fact]
    public async Task Ensure_AllAxesExist_ReturnsTrueWithoutRunningVJoyConfig()
    {
        bool ok = await Ensure(1, [VJoyAxis.X, VJoyAxis.Y], exists: _ => true);

        Assert.True(ok);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Ensure_MissingAxis_ConfiguresWantedPlusExistingAxes()
    {
        bool ok = await Ensure(2, [VJoyAxis.Z], exists: t => t.DeviceId == 2 && t.Axis is VJoyAxis.X or VJoyAxis.Sl0);

        Assert.True(ok);
        Assert.Equal((ConfigExe, "2 -f -a x z sl0"), Assert.Single(_runs));
    }

    [Fact]
    public async Task Ensure_DriverNotLoaded_ConfiguresTheWantedAxes()
    {
        bool ok = await Ensure(1, [VJoyAxis.Y, VJoyAxis.X], exists: null);

        Assert.True(ok);
        Assert.Equal((ConfigExe, "1 -f -a x y"), Assert.Single(_runs));
    }

    [Theory]
    [InlineData(null)]   // UAC declined
    [InlineData(1)]
    [InlineData(-5)]
    public async Task Ensure_VJoyConfigDeclinedOrFailed_ReturnsFalse(int? exitCode)
    {
        Assert.False(await Ensure(1, [VJoyAxis.X], exists: null, exitCode: exitCode));
    }

    [Fact]
    public async Task Ensure_RunnerThrows_ReturnsFalse()
    {
        bool ok = await VJoyConfigurator.EnsureAxesAsync(1, [VJoyAxis.X], () => ConfigExe, null,
            (_, _) => throw new System.ComponentModel.Win32Exception(2));

        Assert.False(ok);
    }

    [Fact]
    public async Task Ensure_VJoyConfigNotFound_ReturnsFalseWithoutRunning()
    {
        bool ok = await VJoyConfigurator.EnsureAxesAsync(1, [VJoyAxis.X], () => null, null, Run(0));

        Assert.False(ok);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Ensure_NoAxes_ReturnsTrueWithoutRunning()
    {
        Assert.True(await Ensure(1, [], exists: null));
        Assert.Empty(_runs);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(17u)]
    public async Task Ensure_InvalidDeviceId_Throws(uint deviceId)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Ensure(deviceId, [VJoyAxis.X], exists: null));
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Ensure_DoesNotBlockTheCallingThreadWhileQueryingTheDriver()
    {
        using var gate = new ManualResetEventSlim();

        var task = VJoyConfigurator.EnsureAxesAsync(1, [VJoyAxis.X], () => ConfigExe,
            _ => { gate.Wait(TimeSpan.FromSeconds(10)); return true; }, Run(0));

        Assert.False(task.IsCompleted);
        gate.Set();
        Assert.True(await task);
    }

    private Task<bool> Ensure(uint deviceId, VJoyAxis[] axes, Func<VJoyTarget, bool>? exists, int? exitCode = 0) =>
        VJoyConfigurator.EnsureAxesAsync(deviceId, axes, () => ConfigExe, exists, Run(exitCode));

    private Func<string, string, Task<int?>> Run(int? exitCode) => (exe, args) =>
    {
        _runs.Add((exe, args));
        return Task.FromResult(exitCode);
    };
}
