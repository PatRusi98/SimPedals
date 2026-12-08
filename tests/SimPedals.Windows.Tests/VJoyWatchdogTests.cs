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
    private readonly List<Process> _exited = [];

    public void Dispose()
    {
        foreach (var process in _exited) process.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void ParentGone_WritesTheSafeValuesPerDevice()
    {
        SaveSafeValues((new(1, VJoyAxis.X), 0.0), (new(1, VJoyAxis.Y), 0.1), (new(2, VJoyAxis.Z), 0.0));

        int exit = VJoyWatchdog.Run(ExitedProcessId(), _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitWritten, exit);
        Assert.Equal(
            ["Acquire 1", "SetAxis 1 X 0", "SetAxis 1 Y 0.1", "Relinquish 1", "Acquire 2", "SetAxis 2 Z 0", "Relinquish 2"],
            _vjoy.Calls);
    }

    [Fact]
    public void CleanShutdown_DoesNothing()
    {
        SaveSafeValues((new(1, VJoyAxis.X), 0.0));
        new SafeStateFile(_dir).MarkCleanShutdown();

        int exit = VJoyWatchdog.Run(ExitedProcessId(), _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitNothingToDo, exit);
        Assert.Empty(_vjoy.Calls);
    }

    [Fact]
    public void NoSafeValues_DoesNothing()
    {
        int exit = VJoyWatchdog.Run(ExitedProcessId(), _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitNothingToDo, exit);
        Assert.Empty(_vjoy.Calls);
    }

    [Fact]
    public void VJoyUnavailable_ReturnsFailure()
    {
        SaveSafeValues((new(1, VJoyAxis.X), 0.0));
        _vjoy.Available = false;

        int exit = VJoyWatchdog.Run(ExitedProcessId(), _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitVJoyUnavailable, exit);
        Assert.Empty(_vjoy.Calls);
    }

    [Fact]
    public void DeviceNotAcquirable_IsRetried_OtherDevicesAreStillWritten()
    {
        SaveSafeValues((new(1, VJoyAxis.X), 0.0), (new(2, VJoyAxis.X), 0.0));
        _vjoy.FailAcquire.Add(1);

        int exit = VJoyWatchdog.Run(ExitedProcessId(), _dir, _vjoy, Poll);

        Assert.Equal(VJoyWatchdog.ExitVJoyUnavailable, exit);
        Assert.Equal(VJoyWatchdog.AcquireAttempts, _vjoy.Calls.Count(c => c == "Acquire 1"));
        Assert.DoesNotContain("SetAxis 1 X 0", _vjoy.Calls);
        Assert.DoesNotContain("Relinquish 1", _vjoy.Calls);
        Assert.Contains("SetAxis 2 X 0", _vjoy.Calls);
    }

    [Fact]
    public void BrokenVJoy_ReturnsFailureWithoutThrowing()
    {
        SaveSafeValues((new(1, VJoyAxis.X), 0.0));
        _vjoy.ThrowEverywhere = true;

        Assert.Equal(VJoyWatchdog.ExitVJoyUnavailable, VJoyWatchdog.Run(ExitedProcessId(), _dir, _vjoy, Poll));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void UnknownParentId_IsTreatedAsExited(int pid)
    {
        SaveSafeValues((new(1, VJoyAxis.X), 0.0));

        Assert.Equal(VJoyWatchdog.ExitWritten, VJoyWatchdog.Run(pid, _dir, _vjoy, Poll));
    }

    [Fact]
    public void InvalidSettingsDirectory_DoesNotThrow()
    {
        Assert.Equal(VJoyWatchdog.ExitNothingToDo, VJoyWatchdog.Run(ExitedProcessId(), "\0bad", _vjoy, Poll));
    }

    [Fact]
    public async Task WaitsForTheParent_ThenWritesWhenItIsKilled()
    {
        SaveSafeValues((new(1, VJoyAxis.X), 0.0));
        using var parent = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        try
        {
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

    private void SaveSafeValues(params (VJoyTarget Target, double Value)[] values) =>
        Assert.True(new SafeStateFile(_dir).Write(values.ToDictionary(v => v.Target, v => v.Value)));

    /// <summary>Id of a process that has exited; its handle stays open until Dispose so the id cannot be reused meanwhile.</summary>
    private int ExitedProcessId()
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        _exited.Add(process);
        process.WaitForExit();
        return process.Id;
    }
}
