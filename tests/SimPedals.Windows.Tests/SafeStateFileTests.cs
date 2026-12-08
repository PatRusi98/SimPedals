using System.Diagnostics;
using SimPedals.Core.Model;
using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests;

public sealed class SafeStateFileTests : IDisposable
{
    private const int Pid = 4242;
    private const int OtherPid = 5353;

    private static readonly VJoyTarget V1X = new(1, VJoyAxis.X);
    private static readonly VJoyTarget V2Sl1 = new(2, VJoyAxis.Sl1);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SimPedalsTests", Guid.NewGuid().ToString("N"));

    private string RuntimeDir => Path.Combine(_dir, "runtime");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Paths_AreInTheRuntimeFolder_KeyedByProcessId()
    {
        var file = new SafeStateFile(_dir, Pid);

        Assert.Equal(Path.Combine(_dir, "runtime", "safe-values.4242.json"), file.SafeValuesPath);
        Assert.Equal(Path.Combine(_dir, "runtime", "clean-shutdown.4242"), file.CleanShutdownMarkerPath);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_InvalidProcessId_Throws(int pid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SafeStateFile(_dir, pid));
    }

    [Fact]
    public void Write_ThenRead_RoundTrips()
    {
        var values = new Dictionary<VJoyTarget, double> { [V1X] = 0.0, [V2Sl1] = 0.125 };

        Assert.True(new SafeStateFile(_dir, Pid).Write(values));

        Assert.Equal(values, SafeStateFile.Read(_dir, Pid));
    }

    [Fact]
    public void Write_ReplacesThePreviousValues_AndLeavesNoTemporaryFile()
    {
        var file = new SafeStateFile(_dir, Pid);
        file.Write(new Dictionary<VJoyTarget, double> { [V1X] = 0.5 });

        file.Write(new Dictionary<VJoyTarget, double> { [V2Sl1] = 0.25 });

        Assert.Equal(new Dictionary<VJoyTarget, double> { [V2Sl1] = 0.25 }, SafeStateFile.Read(_dir, Pid));
        Assert.Equal(["safe-values.4242.json"], Directory.GetFiles(RuntimeDir).Select(Path.GetFileName));
    }

    [Fact]
    public void Write_Empty_ReadsBackEmpty()
    {
        new SafeStateFile(_dir, Pid).Write(new Dictionary<VJoyTarget, double>());

        Assert.Empty(SafeStateFile.Read(_dir, Pid));
    }

    [Fact]
    public void Write_Failure_ReturnsFalseInsteadOfThrowing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(RuntimeDir, "a file where the folder should be");
        var file = new SafeStateFile(_dir, Pid);

        Assert.False(file.Write(new Dictionary<VJoyTarget, double> { [V1X] = 0 }));
        Assert.False(file.MarkCleanShutdown());
    }

    [Fact]
    public void TwoProcesses_DoNotInterfere()
    {
        var mine = new SafeStateFile(_dir, Pid);
        var other = new SafeStateFile(_dir, OtherPid);
        mine.Write(new Dictionary<VJoyTarget, double> { [V1X] = 0.1 });
        other.Write(new Dictionary<VJoyTarget, double> { [V2Sl1] = 0.2 });

        other.MarkCleanShutdown();

        Assert.Equal(new Dictionary<VJoyTarget, double> { [V1X] = 0.1 }, SafeStateFile.Read(_dir, Pid));
        Assert.Equal(new Dictionary<VJoyTarget, double> { [V2Sl1] = 0.2 }, SafeStateFile.Read(_dir, OtherPid));
        Assert.False(SafeStateFile.WasCleanShutdown(_dir, Pid));
        Assert.True(SafeStateFile.WasCleanShutdown(_dir, OtherPid));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ReadAndWasCleanShutdown_InvalidProcessId_AreEmptyAndFalse(int pid)
    {
        Assert.Empty(SafeStateFile.Read(_dir, pid));
        Assert.False(SafeStateFile.WasCleanShutdown(_dir, pid));
    }

    [Fact]
    public void Read_MissingFile_IsEmpty()
    {
        Assert.Empty(SafeStateFile.Read(_dir, Pid));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"values\": 5}")]
    [InlineData("{\"values\": [{\"deviceId\": 1, \"axis\": \"X\", \"value\": \"zero\"}]}")]
    public void Read_CorruptFile_IsEmpty(string content)
    {
        Directory.CreateDirectory(RuntimeDir);
        File.WriteAllText(new SafeStateFile(_dir, Pid).SafeValuesPath, content);

        Assert.Empty(SafeStateFile.Read(_dir, Pid));
    }

    [Fact]
    public void Read_SkipsInvalidEntries()
    {
        Directory.CreateDirectory(RuntimeDir);
        File.WriteAllText(new SafeStateFile(_dir, Pid).SafeValuesPath, """
            {"version": 1, "values": [
              {"deviceId": 1, "axis": "X", "value": 0.2},
              {"deviceId": 0, "axis": "Y", "value": 0},
              {"deviceId": 17, "axis": "Y", "value": 0},
              {"deviceId": 2, "axis": "W", "value": 0},
              {"deviceId": 2, "axis": "99", "value": 0},
              {"deviceId": 3, "axis": "Z"}
            ]}
            """);

        Assert.Equal(new Dictionary<VJoyTarget, double> { [V1X] = 0.2 }, SafeStateFile.Read(_dir, Pid));
    }

    [Fact]
    public void MarkCleanShutdown_CreatesTheMarker()
    {
        var file = new SafeStateFile(_dir, Pid);
        Assert.False(SafeStateFile.WasCleanShutdown(_dir, Pid));

        Assert.True(file.MarkCleanShutdown());

        Assert.True(File.Exists(file.CleanShutdownMarkerPath));
        Assert.True(SafeStateFile.WasCleanShutdown(_dir, Pid));
    }

    [Fact]
    public void Reset_RemovesOwnFiles_AndFilesOfDeadProcesses_ButKeepsLiveProcessesAndOtherFiles()
    {
        const int deadPid = 200, livePid = 300;
        Write(Pid);
        Write(deadPid);
        Write(livePid);
        File.WriteAllText(Path.Combine(RuntimeDir, "safe-values.200.json.tmp"), "{}"); // left over by a killed write
        File.WriteAllText(Path.Combine(RuntimeDir, "safe-values.abc.json"), "{}");
        File.WriteAllText(Path.Combine(RuntimeDir, "notes.txt"), "");
        var file = new SafeStateFile(_dir, Pid, isProcessRunning: pid => pid == livePid || pid == Pid);

        Assert.True(file.Reset());

        Assert.Equal(
            ["clean-shutdown.300", "notes.txt", "safe-values.300.json", "safe-values.abc.json"],
            Directory.GetFiles(RuntimeDir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Reset_WithRealProcesses_KeepsTheLiveOnesFiles()
    {
        int live = Environment.ProcessId;
        int dead;
        using (var exited = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            exited.WaitForExit();
            dead = exited.Id;
            Write(live);
            Write(dead);
        }
        Assert.SkipWhen(ProcessLiveness.IsRunning(dead), "The exited process id was already reused.");

        Assert.True(new SafeStateFile(_dir, Pid).Reset());

        Assert.NotEmpty(SafeStateFile.Read(_dir, live));
        Assert.Empty(SafeStateFile.Read(_dir, dead));
    }

    [Fact]
    public void Reset_NothingThere_Succeeds()
    {
        Assert.True(new SafeStateFile(_dir, Pid).Reset());
    }

    private void Write(int pid)
    {
        var file = new SafeStateFile(_dir, pid);
        Assert.True(file.Write(new Dictionary<VJoyTarget, double> { [V1X] = 0 }));
        Assert.True(file.MarkCleanShutdown());
    }
}
