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
    public async Task RunElevatedAsync_EmptyExe_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Elevation.RunElevatedAsync("", ""));
    }
}
