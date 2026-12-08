using SimPedals.App.Lifetime;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Tests;

public sealed class StartupTests
{
    [Theory]
    [InlineData("--watchdog", WatchdogCommand.Watch)]
    [InlineData("--WATCHDOG", WatchdogCommand.Watch)]
    [InlineData("--watchdog-launch", WatchdogCommand.Launch)]
    public void WatchdogArguments_Parsed(string flag, WatchdogCommand expected)
    {
        using var dir = new TempDirectory("SimPedals Watchdog");

        Assert.True(WatchdogArguments.TryParse([flag, "1234", dir.Path], out var command, out int pid, out var settings));

        Assert.Equal(expected, command);
        Assert.Equal(1234, pid);
        Assert.Equal(dir.Path, settings);
    }

    [Theory]
    [InlineData("Sim Pedals")]
    [InlineData("Šimon ěščřž 日本語 😀")]
    [InlineData("Sim Pedals (x86) & 'quotes'")]
    public void WatchdogArguments_BuildAndParse_RoundTrip_ForAnyFolderName(string folderName)
    {
        using var dir = new TempDirectory(folderName);

        foreach (var path in new[] { dir.Path, dir.Path + @"\" })
        {
            foreach (var command in Enum.GetValues<WatchdogCommand>())
            {
                Assert.True(WatchdogArguments.TryParse(WatchdogArguments.Build(command, 42, path), out var parsed, out int pid, out var settings));
                Assert.Equal((command, 42, path), (parsed, pid, settings));
            }
        }
    }

    [Fact]
    public void WatchdogStartInfo_PassesEachArgumentSeparately_WithoutAWindow()
    {
        using var dir = new TempDirectory("Sim Pedals (x86) & ěšč");

        var start = WatchdogMode.CreateStartInfo(@"C:\Games\Sim Pedals\SimPedals.exe", WatchdogCommand.Launch, 42, dir.Path);

        Assert.Equal(@"C:\Games\Sim Pedals\SimPedals.exe", start.FileName);
        Assert.Equal(["--watchdog-launch", "42", dir.Path], start.ArgumentList);
        Assert.Empty(start.Arguments);
        Assert.True(start.CreateNoWindow);
        Assert.False(start.UseShellExecute);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--watchdog")]
    [InlineData("--watchdog 1234")]                 // the old form without a folder
    [InlineData("--watchdog abc {dir}")]
    [InlineData("--watchdog 0 {dir}")]
    [InlineData("--watchdog -5 {dir}")]
    [InlineData("--watchdog +5 {dir}")]
    [InlineData("--watchdog 12 {dir} extra")]
    [InlineData("--watchdog 12 Settings")]          // relative
    [InlineData(@"--watchdog 12 \Settings")]       // rooted, but not fully qualified
    [InlineData("--watchdog 12 C:Settings")]        // drive-relative
    [InlineData("--watchdog 12 {missing}")]         // does not exist
    [InlineData("--watchdog 12 {file}")]            // a file, not a folder
    [InlineData("12 {dir}")]
    [InlineData("--other 12 {dir}")]
    public void WatchdogArguments_Rejected(string commandLine)
    {
        using var dir = new TempDirectory("SimPedals Watchdog");
        var file = System.IO.Path.Combine(dir.Path, "file.txt");
        File.WriteAllText(file, "");
        var args = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.Replace("{dir}", dir.Path).Replace("{missing}", System.IO.Path.Combine(dir.Path, "missing")).Replace("{file}", file))
            .ToArray();

        Assert.False(WatchdogArguments.TryParse(args, out _, out _, out _));
    }

    [Theory]
    [InlineData("--watchdog")]
    [InlineData("--watchdog 1234")]
    [InlineData("--watchdog-launch 1234 Settings")]
    public void WatchdogMode_InvalidArguments_ExitWithoutDoingAnything(string commandLine)
    {
        Assert.Equal(WatchdogMode.ExitInvalidArguments, WatchdogMode.Run(commandLine.Split(' ')));
    }

    [Theory]
    [InlineData("--watchdog", true)]
    [InlineData("--watchdog-launch 1", true)]
    [InlineData("--Watchdog x y z", true)]
    [InlineData("", false)]
    [InlineData("--other --watchdog", false)]
    public void WatchdogArguments_IsWatchdogCommand(string commandLine, bool expected)
    {
        Assert.Equal(expected, WatchdogArguments.IsWatchdogCommand(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <summary>A new, empty folder under %TEMP% with the given name (and a unique parent); deleted on dispose.</summary>
    private sealed class TempDirectory : IDisposable
    {
        private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SimPedalsStartup-" + Guid.NewGuid().ToString("N"));

        public TempDirectory(string name)
        {
            Path = System.IO.Path.Combine(_root, name);
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        }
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
