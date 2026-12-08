using SimPedals.App.Lifetime;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Tests;

public sealed class StartupTests
{
    [Theory]
    [InlineData(new[] { "--watchdog", "1234" }, 1234)]
    [InlineData(new[] { "--WATCHDOG", "7" }, 7)]
    public void WatchdogArguments_Parsed(string[] args, int expectedPid)
    {
        Assert.True(WatchdogArguments.TryParse(args, out int pid));
        Assert.Equal(expectedPid, pid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--watchdog")]
    [InlineData("--watchdog abc")]
    [InlineData("--watchdog 0")]
    [InlineData("--watchdog -5")]
    [InlineData("--watchdog +5")]
    [InlineData("--watchdog 12 extra")]
    [InlineData("12")]
    [InlineData("--other 12")]
    public void WatchdogArguments_Rejected(string commandLine)
    {
        Assert.False(WatchdogArguments.TryParse(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries), out _));
    }

    [Fact]
    public void SingleInstance_Name_IsPerExeDirectory_CaseInsensitive()
    {
        var a = SingleInstance.MutexName(@"C:\Games\SimPedals\");
        var b = SingleInstance.MutexName(@"c:\games\simpedals");
        var c = SingleInstance.MutexName(@"C:\Other\SimPedals");

        Assert.StartsWith(@"Local\SimPedals-", a);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void SingleInstance_SecondAcquire_IsNotFirst()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var first = new SingleInstance(dir);
        using var second = new SingleInstance(dir);

        Assert.True(first.IsFirstInstance);
        Assert.False(second.IsFirstInstance);
    }

    [Fact]
    public void SingleInstance_SecondStart_ActivatesFirst()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var first = new SingleInstance(dir);
        using var activated = new ManualResetEventSlim();
        first.ListenForActivation(activated.Set);

        using var second = new SingleInstance(dir);
        second.ActivateFirstInstance();

        Assert.True(activated.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CrashLog_WritesExceptionToLogsFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SimPedalsCrash-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = CrashLog.Write(dir, new InvalidOperationException("boom"), new DateTime(2026, 12, 8, 13, 4, 5));

            Assert.Equal(Path.Combine(dir, "logs", "crash-20261208-130405.txt"), path);
            Assert.Contains("boom", File.ReadAllText(path!));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CrashLog_Unwritable_ReturnsNull()
    {
        var file = Path.GetTempFileName(); // a file where the directory should be
        try
        {
            Assert.Null(CrashLog.Write(file, new InvalidOperationException("boom"), DateTime.Now));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(false, false, null, DependencyStatus.NotInstalled)]
    [InlineData(true, false, "2.2.2", DependencyStatus.NotInstalled)]
    [InlineData(true, true, "2.1.8", DependencyStatus.TooOld)]
    [InlineData(true, true, "2.1.9", DependencyStatus.Installed)]
    [InlineData(true, true, null, DependencyStatus.Installed)]
    public void VJoyStatus(bool found, bool enabled, string? version, DependencyStatus expected)
    {
        Assert.Equal(expected, DependencyStatuses.ForVJoy(found, enabled, version is null ? null : Version.Parse(version)));
    }
}
