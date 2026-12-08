using System.ComponentModel;
using System.Diagnostics;

namespace SimPedals.Windows.Tests;

public class ElevationTests
{
    [Fact]
    public void CreateStartInfo_RunsThroughTheShellWithRunAs()
    {
        var info = Elevation.CreateStartInfo(@"C:\x\tool.exe", "1 -f");

        Assert.Equal(@"C:\x\tool.exe", info.FileName);
        Assert.Equal("1 -f", info.Arguments);
        Assert.True(info.UseShellExecute);
        Assert.Equal("runas", info.Verb);
    }

    [Fact]
    public void CreateStartInfo_DefaultsToHiddenWindow()
    {
        Assert.Equal(ProcessWindowStyle.Hidden, Elevation.CreateStartInfo("tool.exe", "").WindowStyle);
    }

    [Fact]
    public void CreateStartInfo_HonoursTheWindowStyle()
    {
        Assert.Equal(ProcessWindowStyle.Normal, Elevation.CreateStartInfo("tool.exe", "", ProcessWindowStyle.Normal).WindowStyle);
    }

    [Fact]
    public async Task RunElevatedAsync_PassesTheWindowStyleToTheStartInfo()
    {
        ProcessStartInfo? seen = null;

        await Elevation.RunElevatedAsync("tool.exe", "", info => { seen = info; return StartExit(0); }, ProcessWindowStyle.Normal);

        Assert.Equal(ProcessWindowStyle.Normal, seen!.WindowStyle);
    }

    [Fact]
    public async Task RunElevatedAsync_EmptyExe_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Elevation.RunElevatedAsync("", ""));
    }

    [Fact]
    public async Task RunElevatedAsync_PassesTheRunAsStartInfo()
    {
        ProcessStartInfo? seen = null;

        await Elevation.RunElevatedAsync(@"C:\x\tool.exe", "1 -f", info => { seen = info; return StartExit(0); });

        Assert.NotNull(seen);
        Assert.Equal("runas", seen.Verb);
        Assert.Equal(@"C:\x\tool.exe", seen.FileName);
        Assert.Equal("1 -f", seen.Arguments);
    }

    [Fact]
    public async Task RunElevatedAsync_UacDeclined_ReturnsNull()
    {
        Assert.Null(await Elevation.RunElevatedAsync("tool.exe", "", _ => throw new Win32Exception(1223)));
    }

    [Fact]
    public async Task RunElevatedAsync_OtherStartFailure_Throws()
    {
        var e = await Assert.ThrowsAsync<Win32Exception>(
            () => Elevation.RunElevatedAsync("tool.exe", "", _ => throw new Win32Exception(2)));

        Assert.Equal(2, e.NativeErrorCode);
    }

    [Fact]
    public async Task RunElevatedAsync_NoProcessStarted_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Elevation.RunElevatedAsync("tool.exe", "", _ => null));
    }

    [Fact]
    public async Task RunElevatedAsync_ReturnsTheExitCode()
    {
        Assert.Equal(7, await Elevation.RunElevatedAsync("tool.exe", "", _ => StartExit(7)));
    }

    [Fact]
    public async Task RunElevatedAsync_DoesNotBlockTheCallingThread()
    {
        using var gate = new ManualResetEventSlim();

        var task = Elevation.RunElevatedAsync("tool.exe", "", _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(10)); // a UAC prompt waiting for the user
            throw new Win32Exception(1223);
        });

        Assert.False(task.IsCompleted);
        gate.Set();
        Assert.Null(await task);
    }

    /// <summary>A real short-lived process (not elevated) that exits with <paramref name="code"/>.</summary>
    private static Process? StartExit(int code) =>
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c exit {code}") { UseShellExecute = false, CreateNoWindow = true });
}
