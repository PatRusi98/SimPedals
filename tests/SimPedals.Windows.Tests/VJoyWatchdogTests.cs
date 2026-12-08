using System.Diagnostics;
using SimPedals.Core.Model;
using SimPedals.Windows.Tests.Fakes;
using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests;

public sealed class VJoyWatchdogTests : IDisposable
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SimPedalsTests", Guid.NewGuid().ToString("N"));
    private readonly RecordingVJoyOutput _vjoy = new();
    private readonly Process _parent;

    public VJoyWatchdogTests()
    {
        // An exited parent; its handle stays open until Dispose so its id cannot be reused meanwhile.
        _parent = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        _parent.WaitForExit();
    }

    private int ParentPid => _parent.Id;

    public void Dispose()
    {
        _parent.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void ParentGone_WritesTheSafeValuesPerDevice()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0), (new(1, VJoyAxis.Y), 0.1), (new(2, VJoyAxis.Z), 0.0));

        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitWritten, exit);
        Assert.Equal(
            ["Acquire 1", "SetAxis 1 X 0", "SetAxis 1 Y 0.1", "Relinquish 1", "Acquire 2", "SetAxis 2 Z 0", "Relinquish 2"],
            _vjoy.Calls);
    }

    [Fact]
    public void CleanShutdown_DoesNothing()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0));
        new SafeStateFile(_dir, ParentPid).MarkCleanShutdown();

        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitNothingToDo, exit);
        Assert.Empty(_vjoy.Calls);
    }

    [Fact]
    public void OnlyTheWatchedProcessesFilesCount()
    {
        const int otherPid = 999_999;
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0));
        SaveSafeValues(otherPid, (new(2, VJoyAxis.Y), 0.5));
        new SafeStateFile(_dir, otherPid).MarkCleanShutdown();   // another instance shut down cleanly

        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitWritten, exit);
        Assert.Equal(["Acquire 1", "SetAxis 1 X 0", "Relinquish 1"], _vjoy.Calls);
    }

    [Fact]
    public void NoSafeValues_DoesNothing()
    {
        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitNothingToDo, exit);
        Assert.Empty(_vjoy.Calls);
    }

    [Fact]
    public void VJoyUnavailable_ReturnsFailure()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0));
        _vjoy.Available = false;

        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitVJoyUnavailable, exit);
        Assert.Empty(_vjoy.Calls);
    }

    [Fact]
    public void DeviceNotAcquirable_IsRetried_OtherDevicesAreStillWritten()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0), (new(2, VJoyAxis.X), 0.0));
        _vjoy.FailAcquire.Add(1);

        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitVJoyUnavailable, exit);
        Assert.Equal(VJoyWatchdog.AcquireAttempts, _vjoy.Calls.Count(c => c == "Acquire 1"));
        Assert.DoesNotContain("SetAxis 1 X 0", _vjoy.Calls);
        Assert.DoesNotContain("Relinquish 1", _vjoy.Calls);
        Assert.Contains("SetAxis 2 X 0", _vjoy.Calls);
    }

    [Fact]
    public void WritesRejectedByTheDriver_ReturnWritesRejected_AndStillRelinquish()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0));
        var api = new FakeVJoyApi { SetAxisResult = false };

        int exit = VJoyWatchdog.Run(ParentPid, _dir, new VJoyOutput(api), Poll);

        Assert.Equal(VJoyWatchdog.ExitWritesRejected, exit);
        Assert.Equal(3, VJoyWatchdog.ExitWritesRejected);
        Assert.Single(api.SetAxisCalls);
        Assert.Equal([1u], api.RelinquishCalls);
    }

    [Fact]
    public void WritesAcceptedByTheDriver_ReturnWritten()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0));
        var api = new FakeVJoyApi();

        Assert.Equal(VJoyWatchdog.ExitWritten, VJoyWatchdog.Run(ParentPid, _dir, new VJoyOutput(api), Poll));
        Assert.Equal((0, 1u, 0x30u), Assert.Single(api.SetAxisCalls));
    }

    [Fact]
    public void AnyOutputRejectingAWrite_ReturnsWritesRejected_AfterWritingTheRest()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0), (new(1, VJoyAxis.Y), 0.0));
        _vjoy.RejectSetAxis.Add(new(1, VJoyAxis.X));

        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitWritesRejected, exit);
        Assert.Equal(["Acquire 1", "SetAxis 1 X 0", "SetAxis 1 Y 0", "Relinquish 1"], _vjoy.Calls);
    }

    [Fact]
    public void SetAxisThrows_ReturnsWritesRejected_AfterWritingTheRest()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0), (new(1, VJoyAxis.Y), 0.0));
        _vjoy.ThrowOnSetAxis.Add(new(1, VJoyAxis.X));

        int exit = VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitWritesRejected, exit);
        Assert.Equal(["Acquire 1", "SetAxis 1 Y 0", "Relinquish 1"], _vjoy.Calls);
    }

    [Fact]
    public void BrokenVJoy_ReturnsFailureWithoutThrowing()
    {
        SaveSafeValues(ParentPid, (new(1, VJoyAxis.X), 0.0));
        _vjoy.ThrowEverywhere = true;

        Assert.Equal(VJoyWatchdog.ExitVJoyUnavailable, VJoyWatchdog.Run(ParentPid, _dir, _vjoy, Poll));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void InvalidParentId_DoesNothing(int pid)
    {
        Assert.Equal(VJoyWatchdog.ExitNothingToDo, VJoyWatchdog.Run(pid, _dir, _vjoy, Poll));
        Assert.Empty(_vjoy.Calls);
    }

    [Fact]
    public void ParentIdNotRunning_IsTreatedAsExited()
    {
        SaveSafeValues(int.MaxValue, (new(1, VJoyAxis.X), 0.0));

        Assert.Equal(VJoyWatchdog.ExitWritten, VJoyWatchdog.Run(int.MaxValue, _dir, _vjoy, Poll));
    }

    [Fact]
    public void InvalidSettingsDirectory_DoesNotThrow()
    {
        Assert.Equal(VJoyWatchdog.ExitNothingToDo, VJoyWatchdog.Run(ParentPid, "\0bad", _vjoy, Poll));
    }

    [Fact]
    public async Task WaitsForTheParent_ThenWritesWhenItIsKilled()
    {
        using var parent = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        try
        {
            SaveSafeValues(parent.Id, (new(1, VJoyAxis.X), 0.0));
            var watchdog = Task.Run(() => VJoyWatchdog.Run(parent.Id, _dir, _vjoy, Poll));

            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.False(watchdog.IsCompleted, "The watchdog must wait while the parent runs.");
            Assert.Empty(_vjoy.Calls);

            parent.Kill();

            Assert.Equal(VJoyWatchdog.ExitWritten, await watchdog.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Equal(["Acquire 1", "SetAxis 1 X 0", "Relinquish 1"], _vjoy.Calls);
        }
        finally
        {
            if (!parent.HasExited) parent.Kill();
        }
    }

    private void SaveSafeValues(int pid, params (VJoyTarget Target, double Value)[] values) =>
        Assert.True(new SafeStateFile(_dir, pid).Write(values.ToDictionary(v => v.Target, v => v.Value)));
}
