using System.Collections.Immutable;
using SimPedals.App.Lifetime;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;

namespace SimPedals.App.Tests;

public sealed class ShutdownCoordinatorTests
{
    private static readonly VJoyTarget V1X = new(1, VJoyAxis.X);

    private readonly FakeHidInput _input = new();
    private readonly FakeVJoyOutput _vjoy = new();
    private readonly OutputEngine _engine;
    private int _marks;

    public ShutdownCoordinatorTests()
    {
        _engine = new OutputEngine(_input, _vjoy);
        var global = new GlobalSettings
        {
            Devices = ImmutableDictionary<string, DeviceSettings>.Empty
                .Add("DEV", new DeviceSettings(null, true, ImmutableDictionary<string, AxisSettings>.Empty, null, null)),
        };
        var profile = new Profile(Guid.NewGuid(), "P", ImmutableDictionary<string, AxisProfileEntry>.Empty
            .Add(Profile.AxisKey("DEV", "1:48#0"), new AxisProfileEntry(new AxisTuning(0, 100, ResponseCurve.Linear), V1X)));
        _engine.Apply(global, profile);
    }

    private ShutdownCoordinator Create() => new(_engine, () => { _marks++; return true; });

    [Fact]
    public void Shutdown_WithoutErrors_MarksCleanShutdown()
    {
        var coordinator = Create();

        Assert.True(coordinator.Shutdown());

        Assert.Equal(1, _marks);
        Assert.Contains(1u, _vjoy.RelinquishCalls);
    }

    [Fact]
    public void Shutdown_WithEngineError_DoesNotMarkCleanShutdown()
    {
        _vjoy.ThrowOnSetAxis.Add(V1X);
        var coordinator = Create();

        Assert.False(coordinator.Shutdown());

        Assert.Equal(0, _marks);
    }

    [Fact]
    public void Shutdown_WithRejectedWrite_DoesNotMarkCleanShutdown()
    {
        _vjoy.RejectSetAxis.Add(V1X); // the driver refuses the safe value: the watchdog must retry it
        var coordinator = Create();

        Assert.False(coordinator.Shutdown());

        Assert.Equal(0, _marks);
        Assert.Contains(1u, _vjoy.RelinquishCalls);
    }

    [Fact]
    public void Shutdown_IsIdempotent()
    {
        var coordinator = Create();

        coordinator.Shutdown();
        Assert.True(coordinator.Shutdown());

        Assert.Equal(1, _marks);
        Assert.Single(_vjoy.RelinquishCalls);
    }

    [Fact]
    public void Shutdown_ErrorsBeforeShutdown_DoNotCount()
    {
        var coordinator = Create();
        _vjoy.ThrowOnSetAxis.Add(V1X);
        _input.RaiseSample("DEV", "1:48#0", 50); // the engine reports an error while running
        _vjoy.ThrowOnSetAxis.Clear();

        Assert.True(coordinator.Shutdown());
        Assert.Equal(1, _marks);
    }
}
