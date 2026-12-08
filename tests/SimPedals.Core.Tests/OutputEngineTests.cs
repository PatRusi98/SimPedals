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
    public void Shutdown_ContinuesAfterThrowingCalls_AndReportsErrors()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        engine.Apply(Global((A, true), (B, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y), (B, Ax, Range1000, V2X)));
        _input.RaiseSample(A, Ax, 800);
        _input.RaiseSample(A, Ay, 800);
        _input.RaiseSample(B, Ax, 800);
        _vjoy.Clear();
        _vjoy.ThrowOnSetAxis.Add(V1X);
        _vjoy.ThrowOnRelinquish.Add(1);

        engine.Shutdown();

        Assert.Equal(0.0, _vjoy.Last(V1Y));
        Assert.Equal(0.0, _vjoy.Last(V2X));
        Assert.Equal([1u, 2u], _vjoy.RelinquishCalls.Order());
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Disconnect_ContinuesAfterThrowingSetAxis()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y)));
        _input.RaiseSample(A, Ay, 800);
        _vjoy.ThrowOnSetAxis.Add(V1X);

        _input.Disconnect(A);

        Assert.Equal(0.0, _vjoy.Last(V1Y));
        Assert.Single(errors);
    }

    [Fact]
    public void Sample_ThrowingSetAxis_DoesNotPropagateToRaiser()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        engine.Error += _ => throw new InvalidOperationException("faulty error handler");
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _vjoy.ThrowOnSetAxis.Add(V1X);

        _input.RaiseSample(A, Ax, 500); // must not throw into the reader thread

        Assert.Single(errors);
    }

    [Fact]
    public void Shutdown_RejectedWrite_RaisesError_AndStillRelinquishes()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y)));
        _vjoy.Clear();
        _vjoy.RejectSetAxis.Add(V1X);

        engine.Shutdown();

        Assert.Equal(0.0, _vjoy.Last(V1Y));
        Assert.Equal([1u], _vjoy.RelinquishCalls);
        var error = Assert.IsType<VJoyWriteRejectedException>(Assert.Single(errors));
        Assert.Equal(V1X, error.Target);
    }

    [Fact]
    public void Disconnect_RejectedWrite_RaisesError()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _vjoy.RejectSetAxis.Add(V1X);

        _input.Disconnect(A);

        Assert.IsType<VJoyWriteRejectedException>(Assert.Single(errors));
    }

    [Fact]
    public void Apply_RejectedWrite_RaisesError()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        _vjoy.RejectSetAxis.Add(V1Y);

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y)));

        Assert.Equal(V1Y, Assert.IsType<VJoyWriteRejectedException>(Assert.Single(errors)).Target);
        Assert.Equal(0.0, _vjoy.Last(V1X)); // the other axis is still written
    }

    [Fact]
    public void Apply_RejectedWriteOfAnAxisNoLongerFed_RaisesError()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y)));
        engine.Error += errors.Add;
        _vjoy.RejectSetAxis.Add(V1Y);

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        Assert.Equal(V1Y, Assert.IsType<VJoyWriteRejectedException>(Assert.Single(errors)).Target);
    }

    [Fact]
    public void Sample_RejectedWrite_RaisesError_WithoutPropagatingToRaiser()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        engine.Error += _ => throw new InvalidOperationException("faulty error handler");
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _vjoy.RejectSetAxis.Add(V1X);

        _input.RaiseSample(A, Ax, 500);

        Assert.Equal(V1X, Assert.IsType<VJoyWriteRejectedException>(Assert.Single(errors)).Target);
    }

    [Fact]
    public void Apply_AcquireFails_ListsTheDevice_UntilItIsAcquired()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var profile = ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V2X));
        _vjoy.FailAcquire.Add(2);

        engine.Apply(Global((A, true)), profile);

        Assert.Equal([2u], engine.UnacquiredDevices);
        Assert.Equal([V1X], engine.CurrentSafeValues.Keys);

        _vjoy.FailAcquire.Clear();
        engine.Apply(Global((A, true)), profile);

        Assert.Empty(engine.UnacquiredDevices);
    }

    [Fact]
    public void Release_ClearsUnacquiredDevices()
    {
        var engine = new OutputEngine(_input, _vjoy);
        _vjoy.FailAcquire.Add(1);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        Assert.Equal([1u], engine.UnacquiredDevices);

        engine.Release();

        Assert.Empty(engine.UnacquiredDevices);
    }

    [Fact]
    public void Release_WritesSafeValues_AndRelinquishesEveryDevice()
    {
        var curve = ResponseCurve.Create([new(0, 0.1), new(1, 1)]);
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, new AxisTuning(0, 1000, curve), V1X), (A, Ay, Range1000, V2X)));
        _input.RaiseSample(A, Ax, 800);
        _vjoy.Clear();

        engine.Release();

        Assert.Equal(0.1, _vjoy.Last(V1X)!.Value, 12);
        Assert.Equal(0.0, _vjoy.Last(V2X));
        Assert.Equal([1u, 2u], _vjoy.RelinquishCalls.Order());
        Assert.Empty(engine.CurrentSafeValues);
        var log = _vjoy.Log.ToList();
        Assert.True(log.FindLastIndex(e => e.Target is not null) < log.FindIndex(e => e.Relinquished is not null));
    }

    [Fact]
    public void Release_StopsFeedingSamples_UntilTheNextApply()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var profile = ProfileOf((A, Ax, Range1000, V1X));
        engine.Apply(Global((A, true)), profile);
        engine.Release();
        _vjoy.Clear();

        _input.RaiseSample(A, Ax, 500);
        Assert.Empty(_vjoy.SetAxisCalls);

        engine.Apply(Global((A, true)), profile);

        Assert.Equal([1u], _vjoy.AcquireCalls); // acquired again, although the configuration is the same
        Assert.Equal(0.5, _vjoy.Last(V1X)!.Value, 12);
        Assert.Equal(0.0, engine.CurrentSafeValues[V1X]);
        _input.RaiseSample(A, Ax, 700);
        Assert.Equal(0.7, _vjoy.Last(V1X)!.Value, 12);
    }

    [Fact]
    public void Release_ReportsFailures_AndContinues()
    {
        var engine = new OutputEngine(_input, _vjoy);
        var errors = new List<Exception>();
        engine.Error += errors.Add;
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V1Y)));
        _vjoy.Clear();
        _vjoy.RejectSetAxis.Add(V1X);
        _vjoy.ThrowOnRelinquish.Add(1);

        engine.Release();

        Assert.Equal(0.0, _vjoy.Last(V1Y));
        Assert.Equal(2, errors.Count);
        _vjoy.Clear();
        _vjoy.ThrowOnRelinquish.Clear();
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        Assert.Equal([1u], _vjoy.AcquireCalls); // the device counts as released even though Relinquish threw
    }

    [Fact]
    public void Release_AfterShutdown_DoesNothing()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        engine.Shutdown();
        _vjoy.Clear();

        engine.Release();
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        Assert.Empty(_vjoy.Log);
        Assert.Empty(_vjoy.AcquireCalls);
    }

    [Fact]
    public async Task Stress_ShutdownMidStream_LeavesSafeValues_AndNothingAfterRelinquish()
    {
        var curve = ResponseCurve.Create([new(0, 0.1), new(1, 1)]);
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, new AxisTuning(0, 1000, curve), V1X), (A, Ay, new AxisTuning(0, 1000, curve), V1Y)));

        await FeedWhile(() => engine.Shutdown());

        var log = _vjoy.Log.ToList();
        int firstRelinquish = log.FindIndex(e => e.Relinquished is not null);
        Assert.True(firstRelinquish > 0);
        Assert.DoesNotContain(log.Skip(firstRelinquish), e => e.Target is not null);
        Assert.Equal(0.1, _vjoy.Last(V1X)!.Value, 12);
        Assert.Equal(0.1, _vjoy.Last(V1Y)!.Value, 12);
    }

    [Fact]
    public async Task Stress_DisconnectMidStream_LeavesSafeValues()
    {
        var curve = ResponseCurve.Create([new(0, 0.1), new(1, 1)]);
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, new AxisTuning(0, 1000, curve), V1X), (A, Ay, new AxisTuning(0, 1000, curve), V1Y)));

        await FeedWhile(() => _input.Disconnect(A));

        Assert.True(_vjoy.SetAxisCalls.Count > 2);
        Assert.Equal(0.1, _vjoy.Last(V1X)!.Value, 12);
        Assert.Equal(0.1, _vjoy.Last(V1Y)!.Value, 12);
    }

    /// <summary>Feeds device A (raw 1..1000, i.e. never the safe value) from 4 threads for ~100 ms, runs <paramref name="action"/>, keeps feeding ~100 ms more.</summary>
    private async Task FeedWhile(Action action)
    {
        var errors = new ConcurrentQueue<Exception>();
        using var stop = new CancellationTokenSource();
        var feeders = Enumerable.Range(0, 4).Select(n => Task.Run(() =>
        {
            var random = new Random(n);
            var axis = n % 2 == 0 ? Ax : Ay;
            try
            {
                while (!stop.IsCancellationRequested) _input.RaiseSample(A, axis, random.Next(1, 1001));
            }
            catch (Exception e) { errors.Enqueue(e); }
        })).ToArray();

        await Task.Delay(100, TestContext.Current.CancellationToken);
        action();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        stop.Cancel();
        await Task.WhenAll(feeders);
        Assert.Empty(errors);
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

    // ---- Safe-value publication (watchdog support, ruling R25) ----

    [Fact]
    public void CurrentSafeValues_IsEmptyBeforeApply()
    {
        var engine = new OutputEngine(_input, _vjoy);

        Assert.Empty(engine.CurrentSafeValues);
    }

    [Fact]
    public void CurrentSafeValues_ContainsSafeValueOfEveryFedTarget()
    {
        var curve = ResponseCurve.Create([new(0, 0.1), new(1, 1)]);
        var engine = new OutputEngine(_input, _vjoy);

        engine.Apply(
            Global((A, true), (B, false)),
            ProfileOf(
                (A, Ax, new AxisTuning(0, 1000, curve), V1X),
                (A, Ay, Range1000, V1Y),
                (B, Ax, Range1000, V2X)));   // device not used in games → not fed

        Assert.Equal(2, engine.CurrentSafeValues.Count);
        Assert.Equal(0.1, engine.CurrentSafeValues[V1X], 12);
        Assert.Equal(0.0, engine.CurrentSafeValues[V1Y], 12);
    }

    [Fact]
    public void CurrentSafeValues_LeavesOutDevicesThatCouldNotBeAcquired()
    {
        _vjoy.FailAcquire.Add(2);
        var engine = new OutputEngine(_input, _vjoy);

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X), (A, Ay, Range1000, V2X)));

        Assert.Equal([V1X], engine.CurrentSafeValues.Keys);
    }

    [Fact]
    public void CurrentSafeValues_FollowsTheLatestApply()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V2X)));

        Assert.Equal([V2X], engine.CurrentSafeValues.Keys);
    }

    [Fact]
    public void CurrentSafeValues_IsEmptyAfterShutdown()
    {
        var engine = new OutputEngine(_input, _vjoy);
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        engine.Shutdown();

        Assert.Empty(engine.CurrentSafeValues);
    }

    [Fact]
    public void Applied_IsRaisedAfterApply_WithTheNewSafeValues()
    {
        var engine = new OutputEngine(_input, _vjoy);
        IReadOnlyDictionary<VJoyTarget, double>? seen = null;
        engine.Applied += () => seen = engine.CurrentSafeValues;

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        Assert.NotNull(seen);
        Assert.Equal([V1X], seen.Keys);
    }

    [Fact]
    public void Applied_IsNotRaised_WhenVJoyIsUnavailableOrAfterShutdown()
    {
        var engine = new OutputEngine(_input, _vjoy);
        int raised = 0;
        engine.Applied += () => raised++;

        _vjoy.IsAvailable = false;
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));
        _vjoy.IsAvailable = true;
        engine.Shutdown();
        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        Assert.Equal(0, raised);
        Assert.Empty(engine.CurrentSafeValues);
    }

    [Fact]
    public void Applied_HandlerExceptions_DoNotReachTheCaller_OrOtherHandlers()
    {
        var engine = new OutputEngine(_input, _vjoy);
        bool secondRan = false;
        engine.Applied += () => throw new InvalidOperationException("handler failed");
        engine.Applied += () => secondRan = true;

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        Assert.True(secondRan);
    }

    [Fact]
    public void Applied_IsRaisedOutsideTheEngineLock()
    {
        var engine = new OutputEngine(_input, _vjoy);
        bool otherThreadGotTheLock = false;
        engine.Applied += () =>
        {
            // Shutdown takes the engine lock; if Applied ran inside it, this would time out.
            otherThreadGotTheLock = Task.Run(engine.Shutdown).Wait(TimeSpan.FromSeconds(5));
        };

        engine.Apply(Global((A, true)), ProfileOf((A, Ax, Range1000, V1X)));

        Assert.True(otherThreadGotTheLock);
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
