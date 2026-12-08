using System.Collections.Immutable;
using SimPedals.App.Lifetime;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;

namespace SimPedals.App.Tests;

public sealed class VJoyReconfigurationTests
{
    private static readonly VJoyTarget V1X = new(1, VJoyAxis.X);

    private readonly FakeHidInput _input = new();
    private readonly FakeVJoyOutput _vjoy = new();
    private readonly OutputEngine _engine;
    private readonly GlobalSettings _global;
    private readonly Profile _profile;
    private readonly List<string> _steps = [];

    public VJoyReconfigurationTests()
    {
        _engine = new OutputEngine(_input, _vjoy);
        _global = new GlobalSettings
        {
            Devices = ImmutableDictionary<string, DeviceSettings>.Empty
                .Add("DEV", new DeviceSettings(null, true, ImmutableDictionary<string, AxisSettings>.Empty, null, null)),
        };
        _profile = new Profile(Guid.NewGuid(), "P", ImmutableDictionary<string, AxisProfileEntry>.Empty
            .Add(Profile.AxisKey("DEV", "1:48#0"), new AxisProfileEntry(new AxisTuning(0, 100, ResponseCurve.Linear), V1X)));
        _engine.Apply(_global, _profile);
        _vjoy.Clear();
    }

    private Task<bool> Reconfigure(Func<Task<bool>> configure) =>
        DependencyServices.ReconfigureAsync(
            _engine,
            configure,
            () => _steps.Add("reset cache"),
            () => { _steps.Add("apply"); _engine.Apply(_global, _profile); });

    private Func<Task<bool>> Configure(bool result) => () =>
    {
        // vJoyConfig -f recreates the device: by now the engine must have let go of it.
        _steps.Add(_vjoy.RelinquishCalls.Contains(1u) ? "configure (released)" : "configure (still owned)");
        return Task.FromResult(result);
    };

    [Fact]
    public async Task ConfigureDevices_ConfiguresDevicesOneToCount()
    {
        var configured = new List<uint>();

        Assert.True(await DependencyServices.ConfigureDevicesAsync(3, id => { configured.Add(id); return Task.FromResult(true); }));

        Assert.Equal([1u, 2u, 3u], configured);
    }

    [Fact]
    public async Task ConfigureDevices_StopsAtTheFirstFailure()
    {
        var configured = new List<uint>();

        Assert.False(await DependencyServices.ConfigureDevicesAsync(3, id => { configured.Add(id); return Task.FromResult(id != 2); }));

        Assert.Equal([1u, 2u], configured);
    }

    [Fact]
    public async Task Success_ReleasesFirst_ThenResetsTheCache_AndAcquiresAgain()
    {
        Assert.True(await Reconfigure(Configure(true)));

        Assert.Equal(["configure (released)", "reset cache", "apply"], _steps);
        Assert.Equal([1u], _vjoy.AcquireCalls);
        Assert.Equal(0.0, _vjoy.Last(V1X));
        Assert.True(_engine.CurrentSafeValues.ContainsKey(V1X));
    }

    [Fact]
    public async Task Failure_AcquiresTheDevicesAgain()
    {
        Assert.False(await Reconfigure(Configure(false)));

        Assert.Equal(["configure (released)", "apply"], _steps);
        Assert.Equal([1u], _vjoy.AcquireCalls);
    }

    [Fact]
    public async Task Exception_AcquiresTheDevicesAgain_AndPropagates()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reconfigure(() => throw new InvalidOperationException("vJoyConfig failed")));

        Assert.Equal(["apply"], _steps);
        Assert.Equal([1u], _vjoy.AcquireCalls);
    }
}
