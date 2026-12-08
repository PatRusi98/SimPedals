using System.Diagnostics;
using System.Text;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Windows.Tests.Fakes;
using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests;

public class VJoyOutputTests
{
    private static readonly VJoyTarget V1X = new(1, VJoyAxis.X);
    private static readonly VJoyTarget V2Rz = new(2, VJoyAxis.Rz);

    private readonly FakeVJoyApi _api = new();

    // ---- TryCreate ----

    [Fact]
    public void TryCreate_DllNotFound_ReturnsNullWithError_AndDoesNotLoad()
    {
        bool loaded = false;

        var output = VJoyOutput.TryCreate(() => null, (string _, out string? e) => { loaded = true; e = null; return null; }, out var error);

        Assert.Null(output);
        Assert.False(loaded);
        Assert.Contains("vJoyInterface.dll", error);
    }

    [Fact]
    public void TryCreate_LoadFails_ReturnsNullWithTheLoaderError()
    {
        var output = VJoyOutput.TryCreate(() => @"C:\x\vJoyInterface.dll", (string _, out string? e) => { e = "bad dll"; return null; }, out var error);

        Assert.Null(output);
        Assert.Contains("bad dll", error);
    }

    [Fact]
    public void TryCreate_FindOrLoadThrows_ReturnsNullWithError()
    {
        var output = VJoyOutput.TryCreate(() => throw new UnauthorizedAccessException("registry denied"), (string _, out string? e) => { e = null; return null; }, out var error);

        Assert.Null(output);
        Assert.Contains("registry denied", error);
    }

    [Fact]
    public void TryCreate_Loaded_ReturnsOutputWithDriverVersion()
    {
        var output = VJoyOutput.TryCreate(() => @"C:\x\vJoyInterface.dll", (string _, out string? e) => { e = null; return _api; }, out var error);

        Assert.NotNull(output);
        Assert.Null(error);
        Assert.Equal(new Version(2, 1, 9), output.DriverVersion);
    }

    [Fact]
    public void TryCreate_OnThisMachineWithoutVJoy_ReturnsNullWithError()
    {
        Assert.SkipWhen(VJoyInstallation.Find(VJoyInstallation.InterfaceDll) is not null, "vJoy is installed.");

        var output = VJoyOutput.TryCreate(out var error);

        Assert.Null(output);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData((short)0x219, "2.1.9")]
    [InlineData((short)0x218, "2.1.8")]
    [InlineData((short)0x200, "2.0.0")]
    public void DecodeVersion_ReadsMajorMinorBuildNibbles(short raw, string expected) =>
        Assert.Equal(Version.Parse(expected), VJoyOutput.DecodeVersion(raw));

    [Fact]
    public void DriverVersion_IsNull_WhenTheDriverReportsNone()
    {
        _api.RawVersion = 0;

        Assert.Null(new VJoyOutput(_api).DriverVersion);
    }

    // ---- Native binding ----

    [Fact]
    public void NativeTryLoad_MissingFile_ReturnsNullWithError()
    {
        var api = VJoyNative.TryLoad(@"C:\does-not-exist\vJoyInterface.dll", out var error);

        Assert.Null(api);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void NativeTryLoad_DllWithoutVJoyExports_ReturnsNullNamingTheMissingFunction()
    {
        var kernel32 = Path.Combine(Environment.SystemDirectory, "kernel32.dll");

        var api = VJoyNative.TryLoad(kernel32, out var error);

        Assert.Null(api);
        Assert.Contains("vJoyEnabled", error);
    }

    // ---- Availability and acquisition ----

    [Fact]
    public void IsAvailable_ReflectsTheDriver()
    {
        var output = new VJoyOutput(_api);
        Assert.True(output.IsAvailable);

        _api.IsEnabled = false;

        Assert.False(output.IsAvailable);
    }

    [Fact]
    public void Acquire_FreeDevice_CallsAcquire()
    {
        Assert.True(new VJoyOutput(_api).Acquire(1));
        Assert.Equal([1u], _api.AcquireCalls);
    }

    [Fact]
    public void Acquire_OwnedDevice_SucceedsWithoutAcquiringAgain()
    {
        _api.Statuses[1] = VjdStatus.Own;

        Assert.True(new VJoyOutput(_api).Acquire(1));
        Assert.Empty(_api.AcquireCalls);
    }

    [Theory]
    [InlineData(2)] // VJD_STAT_BUSY
    [InlineData(3)] // VJD_STAT_MISS
    [InlineData(4)] // VJD_STAT_UNKN
    public void Acquire_UnusableDevice_FailsWithoutAcquiring(int status)
    {
        _api.Statuses[1] = (VjdStatus)status;

        Assert.False(new VJoyOutput(_api).Acquire(1));
        Assert.Empty(_api.AcquireCalls);
    }

    [Fact]
    public void Acquire_DriverRefuses_ReturnsFalse()
    {
        _api.AcquireResult = false;

        Assert.False(new VJoyOutput(_api).Acquire(1));
    }

    [Fact]
    public void Relinquish_CallsTheDriver()
    {
        new VJoyOutput(_api).Relinquish(2);

        Assert.Equal([2u], _api.RelinquishCalls);
    }

    // ---- Value scaling ----

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.5, 16384)]
    [InlineData(1.0, 32768)]
    [InlineData(1.5, 32768)]
    [InlineData(-1.0, 0)]
    [InlineData(double.NaN, 0)]
    public void SetAxis_ScalesWithTheDriverRange_AndUsesTheHidUsageAsAxisId(double output, int expected)
    {
        _api.Ranges[(2, 0x35)] = (0, 0x8000);

        new VJoyOutput(_api).SetAxis(V2Rz, output);

        Assert.Equal((expected, 2u, 0x35u), Assert.Single(_api.SetAxisCalls));
    }

    [Fact]
    public void SetAxis_UsesAnOffsetRangeAsReported()
    {
        _api.Ranges[(1, 0x30)] = (1, 101);

        new VJoyOutput(_api).SetAxis(V1X, 0.25);

        Assert.Equal(AxisTransform.ToVJoy(0.25, 1, 101), Assert.Single(_api.SetAxisCalls).Value);
    }

    [Fact]
    public void SetAxis_FallsBackToTheDocumentedRange_WhenTheRangeIsUnavailable()
    {
        new VJoyOutput(_api).SetAxis(V1X, 1.0);

        Assert.Equal(VJoyOutput.FallbackAxisMax, Assert.Single(_api.SetAxisCalls).Value);
        Assert.Equal(0x7FFF, VJoyOutput.FallbackAxisMax); // one LSB under vJoy's 0x8000: never out of range
        Assert.Equal(0, VJoyOutput.FallbackAxisMin);
    }

    [Fact]
    public void SetAxis_CachesTheRange()
    {
        _api.Ranges[(1, 0x30)] = (0, 0x8000);
        var output = new VJoyOutput(_api);

        output.SetAxis(V1X, 0.1);
        output.SetAxis(V1X, 0.2);
        output.SetAxis(V1X, 0.3);

        Assert.Equal(1, _api.RangeCalls);
    }

    [Fact]
    public void SetAxis_DoesNotCacheAFailedRangeLookup()
    {
        var output = new VJoyOutput(_api);
        output.SetAxis(V1X, 1.0);              // lookup fails → fallback, not cached

        _api.Ranges[(1, 0x30)] = (0, 1000);    // e.g. after vJoy was configured
        output.SetAxis(V1X, 1.0);

        Assert.Equal([VJoyOutput.FallbackAxisMax, 1000], _api.SetAxisCalls.Select(c => c.Value));
    }

    [Fact]
    public void TrySetAxis_ReportsTheDriverResult()
    {
        var output = new VJoyOutput(_api);
        Assert.True(output.TrySetAxis(V1X, 0.5));

        _api.SetAxisResult = false;

        Assert.False(output.TrySetAxis(V1X, 0.5));
    }

    [Fact]
    public void SetAxis_ReportsTheDriverResult()
    {
        IVJoyOutput output = new VJoyOutput(_api);
        Assert.True(output.SetAxis(V1X, 0.5));

        _api.SetAxisResult = false;

        Assert.False(output.SetAxis(V1X, 0.5));
    }

    [Fact]
    public void TrySetAxis_RejectedWrite_IsTraced_OncePerFailureStreak()
    {
        var target = new VJoyTarget(9, VJoyAxis.Sl1); // unique to this test: other tests trace in parallel
        var output = new VJoyOutput(_api);
        var traced = CaptureTrace(() =>
        {
            _api.SetAxisResult = false;
            output.TrySetAxis(target, 0.5);
            output.TrySetAxis(target, 0.6);   // still failing: not traced again
            _api.SetAxisResult = true;
            output.TrySetAxis(target, 0.7);   // recovered
            _api.SetAxisResult = false;
            output.TrySetAxis(target, 0.8);   // new failure streak: traced
        });

        Assert.Equal(2, CountOf(traced, $"rejected SetAxis({target})"));
    }

    [Fact]
    public void SetAxis_RejectedWrite_IsTraced()
    {
        var target = new VJoyTarget(10, VJoyAxis.Sl0);
        _api.SetAxisResult = false;
        var output = new VJoyOutput(_api);

        var traced = CaptureTrace(() => output.SetAxis(target, 0.5));

        Assert.Equal(1, CountOf(traced, $"rejected SetAxis({target})"));
    }

    // ---- Axis existence ----

    [Fact]
    public void AxisExists_AsksTheDriverWithTheHidUsage()
    {
        _api.ExistingAxes = [(2, 0x35)];
        var output = new VJoyOutput(_api);

        Assert.True(output.AxisExists(V2Rz));
        Assert.False(output.AxisExists(V1X));
    }

    [Fact]
    public void AxisExists_IsCached_UntilResetCache()
    {
        _api.ExistingAxes = [];
        var output = new VJoyOutput(_api);
        Assert.False(output.AxisExists(V1X));

        _api.ExistingAxes = [(1, 0x30)];       // vJoy reconfigured
        Assert.False(output.AxisExists(V1X));  // still the cached answer
        Assert.Equal(1, _api.AxisExistsCalls);

        output.ResetCache();

        Assert.True(output.AxisExists(V1X));
        Assert.Equal(2, _api.AxisExistsCalls);
    }

    [Fact]
    public void ResetCache_AlsoForgetsRanges()
    {
        _api.Ranges[(1, 0x30)] = (0, 1000);
        var output = new VJoyOutput(_api);
        output.SetAxis(V1X, 1.0);

        _api.Ranges[(1, 0x30)] = (0, 2000);
        output.ResetCache();
        output.SetAxis(V1X, 1.0);

        Assert.Equal([1000, 2000], _api.SetAxisCalls.Select(c => c.Value));
    }

    // ---- Failure tolerance ----

    [Fact]
    public void NoMemberThrows_WhenTheNativeLayerThrows()
    {
        _api.ThrowEverywhere = true;

        var output = new VJoyOutput(_api);

        Assert.Null(output.DriverVersion);
        Assert.False(output.IsAvailable);
        Assert.False(output.Acquire(1));
        Assert.False(output.TrySetAxis(V1X, 0.5));
        output.SetAxis(V1X, 0.5);
        output.Relinquish(1);
        Assert.False(output.AxisExists(V1X));
        output.ResetCache();
    }

    // ---- Hardware-gated (vJoy installed and enabled, device 1 with an X axis) ----

    [Fact]
    public void Hardware_Device1X_WritesTheScaledValues()
    {
        var dll = VJoyInstallation.Find(VJoyInstallation.InterfaceDll);
        Assert.SkipWhen(dll is null, "vJoy is not installed.");
        var native = VJoyNative.TryLoad(dll, out var loadError);
        Assert.True(native is not null, loadError);
        Assert.SkipUnless(native.Enabled(), "The vJoy driver is not enabled.");

        var recorder = new RecordingVJoyApi(native);
        var output = new VJoyOutput(recorder);
        Assert.SkipUnless(output.AxisExists(V1X), "vJoy device 1 has no X axis.");
        Assert.True(output.Acquire(1), "vJoy device 1 could not be acquired (in use by another feeder?).");
        try
        {
            bool hasRange = native.TryGetAxisRange(1, 0x30, out int min, out int max);
            if (!hasRange) (min, max) = (VJoyOutput.FallbackAxisMin, VJoyOutput.FallbackAxisMax);

            foreach (var value in new[] { 0.0, 0.5, 1.0 })
            {
                Assert.True(output.TrySetAxis(V1X, value), $"SetAxis({value}) failed.");
                Assert.Equal((AxisTransform.ToVJoy(value, min, max), 1u, 0x30u), recorder.LastSetAxis);
            }
        }
        finally
        {
            output.SetAxis(V1X, 0.0);
            output.Relinquish(1);
        }
    }

    private static string CaptureTrace(Action action)
    {
        var text = new StringBuilder();
        using var writer = new StringWriter(text);
        var listener = new TextWriterTraceListener(writer);
        Trace.Listeners.Add(listener);
        try
        {
            action();
        }
        finally
        {
            Trace.Listeners.Remove(listener);
            listener.Flush();
        }
        lock (text) return text.ToString();
    }

    private static int CountOf(string text, string part)
    {
        int count = 0;
        for (int i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.Ordinal)) count++;
        return count;
    }

    /// <summary>Passes calls to the real driver and remembers the last SetAxis arguments.</summary>
    private sealed class RecordingVJoyApi(IVJoyApi inner) : IVJoyApi
    {
        public (int Value, uint DeviceId, uint Axis)? LastSetAxis { get; private set; }

        public bool Enabled() => inner.Enabled();
        public short Version() => inner.Version();
        public VjdStatus Status(uint deviceId) => inner.Status(deviceId);
        public bool Acquire(uint deviceId) => inner.Acquire(deviceId);
        public void Relinquish(uint deviceId) => inner.Relinquish(deviceId);
        public bool AxisExists(uint deviceId, uint axis) => inner.AxisExists(deviceId, axis);

        public bool TryGetAxisRange(uint deviceId, uint axis, out int min, out int max) =>
            inner.TryGetAxisRange(deviceId, axis, out min, out max);

        public bool SetAxis(int value, uint deviceId, uint axis)
        {
            LastSetAxis = (value, deviceId, axis);
            return inner.SetAxis(value, deviceId, axis);
        }
    }
}
