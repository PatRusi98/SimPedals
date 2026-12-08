using SimPedals.Core.Model;
using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests;

public sealed class SafeStateFileTests : IDisposable
{
    private static readonly VJoyTarget V1X = new(1, VJoyAxis.X);
    private static readonly VJoyTarget V2Sl1 = new(2, VJoyAxis.Sl1);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SimPedalsTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Paths_AreInTheRuntimeFolderOfTheSettingsDirectory()
    {
        var file = new SafeStateFile(_dir);

        Assert.Equal(Path.Combine(_dir, "runtime", "safe-values.json"), file.SafeValuesPath);
        Assert.Equal(Path.Combine(_dir, "runtime", "clean-shutdown"), file.CleanShutdownMarkerPath);
    }

    [Fact]
    public void Write_ThenRead_RoundTrips()
    {
        var values = new Dictionary<VJoyTarget, double> { [V1X] = 0.0, [V2Sl1] = 0.125 };

        Assert.True(new SafeStateFile(_dir).Write(values));

        Assert.Equal(values, SafeStateFile.Read(_dir));
    }

    [Fact]
    public void Write_ReplacesThePreviousValues_AndLeavesNoTemporaryFile()
    {
        var file = new SafeStateFile(_dir);
        file.Write(new Dictionary<VJoyTarget, double> { [V1X] = 0.5 });

        file.Write(new Dictionary<VJoyTarget, double> { [V2Sl1] = 0.25 });

        Assert.Equal(new Dictionary<VJoyTarget, double> { [V2Sl1] = 0.25 }, SafeStateFile.Read(_dir));
        Assert.Equal(["safe-values.json"], Directory.GetFiles(Path.Combine(_dir, "runtime")).Select(Path.GetFileName));
    }

    [Fact]
    public void Write_Empty_ReadsBackEmpty()
    {
        new SafeStateFile(_dir).Write(new Dictionary<VJoyTarget, double>());

        Assert.Empty(SafeStateFile.Read(_dir));
    }

    [Fact]
    public void Write_Failure_ReturnsFalseInsteadOfThrowing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "runtime"), "a file where the folder should be");
        var file = new SafeStateFile(_dir);

        Assert.False(file.Write(new Dictionary<VJoyTarget, double> { [V1X] = 0 }));
        Assert.False(file.MarkCleanShutdown());
    }

    [Fact]
    public void Read_MissingFile_IsEmpty()
    {
        Assert.Empty(SafeStateFile.Read(_dir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"values\": 5}")]
    [InlineData("{\"values\": [{\"deviceId\": 1, \"axis\": \"X\", \"value\": \"zero\"}]}")]
    public void Read_CorruptFile_IsEmpty(string content)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "runtime"));
        File.WriteAllText(new SafeStateFile(_dir).SafeValuesPath, content);

        Assert.Empty(SafeStateFile.Read(_dir));
    }

    [Fact]
    public void Read_SkipsInvalidEntries()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "runtime"));
        File.WriteAllText(new SafeStateFile(_dir).SafeValuesPath, """
            {"version": 1, "values": [
              {"deviceId": 1, "axis": "X", "value": 0.2},
              {"deviceId": 0, "axis": "Y", "value": 0},
              {"deviceId": 17, "axis": "Y", "value": 0},
              {"deviceId": 2, "axis": "W", "value": 0},
              {"deviceId": 2, "axis": "99", "value": 0},
              {"deviceId": 3, "axis": "Z"}
            ]}
            """);

        Assert.Equal(new Dictionary<VJoyTarget, double> { [V1X] = 0.2 }, SafeStateFile.Read(_dir));
    }

    [Fact]
    public void MarkCleanShutdown_CreatesTheMarker()
    {
        var file = new SafeStateFile(_dir);
        Assert.False(SafeStateFile.WasCleanShutdown(_dir));

        Assert.True(file.MarkCleanShutdown());

        Assert.True(File.Exists(file.CleanShutdownMarkerPath));
        Assert.True(SafeStateFile.WasCleanShutdown(_dir));
    }

    [Fact]
    public void Reset_RemovesTheMarkerAndTheValuesOfThePreviousRun()
    {
        var file = new SafeStateFile(_dir);
        file.Write(new Dictionary<VJoyTarget, double> { [V1X] = 0 });
        file.MarkCleanShutdown();

        Assert.True(file.Reset());

        Assert.False(SafeStateFile.WasCleanShutdown(_dir));
        Assert.Empty(SafeStateFile.Read(_dir));
    }

    [Fact]
    public void Reset_NothingThere_Succeeds()
    {
        Assert.True(new SafeStateFile(_dir).Reset());
    }
}
