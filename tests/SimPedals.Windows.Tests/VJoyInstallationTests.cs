using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests;

public class VJoyInstallationTests
{
    [Fact]
    public void CandidateDirectories_RegistryInstallLocationFirst_ThenTheDefault()
    {
        var dirs = VJoyInstallation.CandidateDirectories(
        [
            new("Some Other App", @"D:\Other"),
            new("vJoy Device Driver", @"D:\Tools\vJoy\"),
        ]);

        Assert.Equal([@"D:\Tools\vJoy", @"C:\Program Files\vJoy"], dirs);
    }

    [Fact]
    public void CandidateDirectories_MatchesDisplayNamePrefixCaseInsensitively()
    {
        var dirs = VJoyInstallation.CandidateDirectories([new("VJOY 2.1.9", @"E:\vj")]);

        Assert.Equal(@"E:\vj", dirs[0]);
    }

    [Fact]
    public void CandidateDirectories_IgnoresEntriesWithoutLocation_AndDuplicates()
    {
        var dirs = VJoyInstallation.CandidateDirectories(
        [
            new("vJoy", null),
            new("vJoy", "  "),
            new(null, @"D:\x"),
            new("vJoy Device Driver", @"c:\program files\vjoy\"),
        ]);

        Assert.Equal([@"c:\program files\vjoy"], dirs);
    }

    [Fact]
    public void CandidateDirectories_NoEntries_IsTheDefault()
    {
        Assert.Equal([VJoyInstallation.DefaultDirectory], VJoyInstallation.CandidateDirectories([]));
        Assert.Equal(@"C:\Program Files\vJoy", VJoyInstallation.DefaultDirectory);
    }

    [Fact]
    public void Find_ReturnsTheFirstCandidateThatHasTheFile()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Program Files\vJoy\x64\vJoyInterface.dll" };

        var path = VJoyInstallation.Find(
            VJoyInstallation.InterfaceDll,
            [new("vJoy Device Driver", @"D:\Broken\vJoy")],   // registry entry left over, files gone
            existing.Contains);

        Assert.Equal(@"C:\Program Files\vJoy\x64\vJoyInterface.dll", path);
    }

    [Fact]
    public void Find_PrefersTheRegistryLocation()
    {
        var path = VJoyInstallation.Find(VJoyInstallation.ConfigExe, [new("vJoy", @"D:\vJoy")], _ => true);

        Assert.Equal(@"D:\vJoy\x64\vJoyConfig.exe", path);
    }

    [Fact]
    public void Find_NothingFound_ReturnsNull()
    {
        Assert.Null(VJoyInstallation.Find(VJoyInstallation.InterfaceDll, [new("vJoy", @"D:\vJoy")], _ => false));
    }

    [Fact]
    public void ReadUninstallEntries_ReadsTheRealRegistryWithoutThrowing()
    {
        var entries = VJoyInstallation.ReadUninstallEntries();

        Assert.NotEmpty(entries); // every Windows machine has some uninstall entries
    }
}
