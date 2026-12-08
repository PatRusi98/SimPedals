using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;
using SimPedals.Core.Tests.Fakes;

namespace SimPedals.Core.Tests;

public sealed class OutputEngineTests
{
    private const string A = "DEV_A";
    private const string B = "DEV_B";
    private const string Ax = "1:48#0";
    private const string Ay = "1:49#0";

    private static readonly VJoyTarget V1X = new(1, VJoyAxis.X);
    private static readonly VJoyTarget V1Y = new(1, VJoyAxis.Y);
    private static readonly VJoyTarget V2X = new(2, VJoyAxis.X);

    private static readonly AxisTuning Range1000 = new(0, 1000, ResponseCurve.Linear);

    private readonly FakeHidInput _input = new();
    private readonly FakeVJoyOutput _vjoy = new();

    [Fact]
    public void Sample_FeedsMappedAxis()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ay, Range1000, V1Y)));
        _vjoy.Clear();

        _input.RaiseSample(A, Ay, 500);

        Assert.Equal((V1Y, 0.5), Assert.Single(_vjoy.SetAxisCalls));
    }

    [Fact]
    public void UnmappedOrDisabledDevice_IsNotFed()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(
            Global((A, false), (B, true)),
            ProfileOf(
                (A, Ax, Range1000, V1X),           // device not used in games
                (B, Ax, Range1000, null),          // no target
                ("UNKNOWN", Ax, Range1000, V1Y))); // device not in global settings
        _vjoy.Clear();

        _input.RaiseSample(A, Ax, 500);
        _input.RaiseSample(B, Ax, 500);
        _input.RaiseSample(B, Ay, 500);            // axis not in profile
        _input.RaiseSample("UNKNOWN", Ax, 500);

        Assert.Empty(_vjoy.SetAxisCalls);
    }

    [Fact]
    public void Disconnect_SetsOnlyThatDevicesAxesToSafeValue()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true), (B, true)), ProfileOf((A, Ax, Range1000, V1X), (B, Ax, Range1000, V1Y)));
        _input.RaiseSample(A, Ax, 800);
        _input.RaiseSample(B, Ax, 600);
        _vjoy.Clear();

        _input.Disconnect(A);

        Assert.Equal((V1X, 0.0), Assert.Single(_vjoy.SetAxisCalls));

        _input.RaiseSample(B, Ax, 700);

        Assert.Equal(0.7, _vjoy.Last(V1Y)!.Value, 12);
        Assert.Equal(0.0, _vjoy.Last(V1X));
    }

    [Fact]
    public void Reconnect_ResumesFeeding()
    {
        var device = Device(A, Ax);
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _input.Disconnect(A);
        _vjoy.Clear();

        _input.RaiseSample(A, Ax, 900); // late sample from a reader thread after the disconnect
        Assert.Empty(_vjoy.SetAxisCalls);

        _input.Connect(device);
        _input.RaiseSample(A, Ax, 300);

        Assert.Equal((V1X, 0.3), Assert.Single(_vjoy.SetAxisCalls));
    }

    [Fact]
    public void Shutdown_SetsAllAxesToSafeValue_AndRelinquishes()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true), (B, true)), ProfileOf((A, Ax, Range1000, V1X), (B, Ax, Range1000, V2X)));
        _input.RaiseSample(A, Ax, 800);
        _input.RaiseSample(B, Ax, 600);
        _vjoy.Clear();

        engine.Shutdown();

        Assert.Equal(0.0, _vjoy.Last(V1X));
        Assert.Equal(0.0, _vjoy.Last(V2X));
        Assert.Equal([1u, 2u], _vjoy.RelinquishCalls.Order());

        _vjoy.Clear();
        _input.RaiseSample(A, Ax, 900);
        engine.Shutdown();
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        Assert.Empty(_vjoy.SetAxisCalls);
        Assert.Empty(_vjoy.RelinquishCalls);
        Assert.Empty(_vjoy.AcquireCalls);
    }

    [Fact]
    public void SafeValue_IsCurveAtZero()
    {
        var curve = ResponseCurve.Create([new(0, 0.1), new(1, 1)]);
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(
            Global((A, true)),
            ProfileOf((A, Ax, new AxisTuning(0, 1000, curve), V1X), (A, Ay, new AxisTuning(1000, 0, curve), V1Y)));
        _input.RaiseSample(A, Ax, 1000);
        _input.RaiseSample(A, Ay, 0);
        _vjoy.Clear();

        engine.Shutdown();

        Assert.Equal(0.1, _vjoy.Last(V1X)!.Value, 12);
        Assert.Equal(0.1, _vjoy.Last(V1Y)!.Value, 12); // inverted axis: released = raw at RawMin
    }

    [Fact]
    public void PreviewOutput_UsesGivenTuning_NotSaved()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _input.RaiseSample(A, Ax, 500);
        _vjoy.Clear();

        Assert.Equal(0.25, engine.PreviewOutput(A, Ax, new AxisTuning(0, 2000, ResponseCurve.Linear)));
        Assert.Null(engine.PreviewOutput(A, Ay, Range1000));
        Assert.Empty(_vjoy.SetAxisCalls);
    }

    [Fact]
    public void Apply_AcquiresReferencedDevices()
    {
        var engine = new OutputEngine(_input, _vjoy);

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, new VJoyTarget(3, VJoyAxis.Z))));

        Assert.Equal([1u, 3u], _vjoy.AcquireCalls.Order());
    }

    [Fact]
    public void Apply_SetsLostTargetsToSafeValueOnce_AndRelinquishesUnreferencedDevices()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V2X)));
        _input.RaiseSample(A, Ax, 800);
        _input.RaiseSample(A, Ay, 900);
        _vjoy.Clear();

        var moved = ProfileOf((A, Ax, Range1000, V1Y), (A, Ay, Range1000, null));
        engine.Apply(Global((A, true)), moved);
        engine.Apply(Global((A, true)), moved);

        Assert.Equal([0.0], _vjoy.ValuesOf(V1X));
        Assert.Equal([0.0], _vjoy.ValuesOf(V2X));
        Assert.Equal([2u], _vjoy.RelinquishCalls);
        Assert.Equal(0.8, _vjoy.Last(V1Y));
    }

    [Fact]
    public void Apply_RefreshesFedAxesFromLatestRaw()
    {
        var engine = new OutputEngine(_input, _vjoy);
        _input.SetRaw(A, Ax, 500);

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y)));
        Assert.Equal(0.5, _vjoy.Last(V1X));
        Assert.Equal(0.0, _vjoy.Last(V1Y)); // no value read yet → safe value

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, new AxisTuning(0, 2000, ResponseCurve.Linear), V1X)));
        Assert.Equal(0.25, _vjoy.Last(V1X));
    }

    [Fact]
    public void Apply_WhileDisconnected_WritesSafeValue()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _input.RaiseSample(A, Ax, 800);
        _input.Disconnect(A);
        _vjoy.Clear();

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, new AxisTuning(0, 2000, ResponseCurve.Linear), V1X)));

        Assert.Equal(0.0, _vjoy.Last(V1X));
    }

    [Fact]
    public void HiddenAxisWithStaleTarget_IsNotFed()
    {
        var engine = new OutputEngine(_input, _vjoy);
        _input.SetRaw(A, Ax, 500);

        engine.Apply(Hiding(Global((A, true)), A, Ax), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y)));
        _input.RaiseSample(A, Ax, 700);
        _input.Disconnect(A);
        engine.Shutdown();

        Assert.Empty(_vjoy.ValuesOf(V1X));
        Assert.NotEmpty(_vjoy.ValuesOf(V1Y));
    }

    [Fact]
    public void HidingAnAxis_WritesItsSafeValueOnce_ThenIgnoresSamples()
    {
        var curve = ResponseCurve.Create([new(0, 0.1), new(1, 1)]);
        var profile = ProfileOf((A, Ax, new AxisTuning(0, 1000, curve), V1X));
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), profile);
        _input.RaiseSample(A, Ax, 800);
        _vjoy.Clear();

        var hidden = Hiding(Global((A, true)), A, Ax);
        engine.Apply(hidden, profile);
        engine.Apply(hidden, profile);
        _input.RaiseSample(A, Ax, 900);

        Assert.Equal(0.1, Assert.Single(_vjoy.ValuesOf(V1X)), 12);
        Assert.Equal([1u], _vjoy.RelinquishCalls);
    }

    [Fact]
    public void AcquireFailure_TargetsOnThatDeviceAreNotFed()
    {
        _vjoy.FailAcquire.Add(2);
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V2X)));
        _vjoy.Clear();

        _input.RaiseSample(A, Ax, 500);
        _input.RaiseSample(A, Ay, 500);
        engine.Shutdown();

        Assert.Empty(_vjoy.ValuesOf(V2X));
        Assert.Equal([1u], _vjoy.RelinquishCalls);
    }

    [Fact]
    public void VJoyUnavailable_DoesNothing()
    {
        _vjoy.IsAvailable = false;
        var engine = new OutputEngine(_input, _vjoy);

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _input.RaiseSample(A, Ax, 500);
        _input.Disconnect(A);
        engine.Shutdown();

        Assert.Empty(_vjoy.SetAxisCalls);
        Assert.Empty(_vjoy.AcquireCalls);
        Assert.Empty(_vjoy.RelinquishCalls);
    }

    [Fact]
    public async Task ConcurrentSamplesAndApply_NoExceptions_AndOutputsInRange()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var first = ProfileOf((A, Ax, Range1000, V1X), (A, Ay, new AxisTuning(1000, 0, ResponseCurve.SCurve), V1Y));
        var second = ProfileOf((A, Ax, new AxisTuning(200, 800, ResponseCurve.Progressive), V2X), (A, Ay, Range1000, null));
        var global = Global((A, true));
        engine.Apply(global, first);

        var errors = new ConcurrentQueue<Exception>();
        using var stop = new CancellationTokenSource();
        var feeders = Enumerable.Range(0, 4).Select(n => Task.Run(() =>
        {
            var random = new Random(n);
            var axis = n % 2 == 0 ? Ax : Ay;
            try
            {
                while (!stop.IsCancellationRequested) _input.RaiseSample(A, axis, random.Next(-200, 1200));
            }
            catch (Exception e) { errors.Enqueue(e); }
        })).ToArray();

        var clock = Stopwatch.StartNew();
        for (int i = 0; clock.ElapsedMilliseconds < 200; i++) engine.Apply(global, i % 2 == 0 ? second : first);
        stop.Cancel();
        await Task.WhenAll(feeders);
        engine.Shutdown();

        Assert.Empty(errors);
        Assert.NotEmpty(_vjoy.SetAxisCalls);
        Assert.All(_vjoy.SetAxisCalls, c => Assert.InRange(c.Output, 0.0, 1.0));
    }

    internal static DeviceInfo Device(string key, params string[] axisKeys) =>
        new(key, $@"HID\{key}\1", 1, 1, key, null, "loc", [.. axisKeys.Select(a => new AxisInfo(a, 1, 0x30, a, 0, 1000))]);

    internal static GlobalSettings Global(params (string Key, bool UseInGames)[] devices) => new()
    {
        Devices = devices.ToImmutableDictionary(
            d => d.Key,
            d => new DeviceSettings(null, d.UseInGames, ImmutableDictionary<string, AxisSettings>.Empty, null, null)),
    };

    internal static GlobalSettings Hiding(GlobalSettings global, string deviceKey, string axisKey) => global with
    {
        Devices = global.Devices.SetItem(deviceKey, global.Devices[deviceKey] with
        {
            Axes = global.Devices[deviceKey].Axes.SetItem(axisKey, new AxisSettings(null, Hidden: true)),
        }),
    };

    internal static Profile ProfileOf(params (string Device, string Axis, AxisTuning Tuning, VJoyTarget? Target)[] axes) =>
        new(Guid.NewGuid(), "Test", axes.ToImmutableDictionary(
            a => Profile.AxisKey(a.Device, a.Axis),
            a => new AxisProfileEntry(a.Tuning, a.Target)));
}
