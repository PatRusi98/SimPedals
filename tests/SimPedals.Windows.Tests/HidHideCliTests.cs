using SimPedals.Core.Engine;
using SimPedals.Windows.HidHide;
using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests;

public class HidHideCliTests
{
    private const string App = @"C:\Apps\SimPedals\SimPedals.exe";
    private const string Cli = @"C:\HidHide\x64\HidHideCLI.exe";

    private static HidHideCli Create(Func<string, string, int?> run) => new(Cli, App, run);

    [Fact]
    public void BuildApplyArguments_HidesAdded_UnhidesRemoved_AlwaysRegistersAppAndCloaks()
    {
        var args = HidHideCli.BuildApplyArguments(["A", "B"], ["B", "C"], App);

        Assert.Equal($"--app-reg \"{App}\" --dev-hide \"C\" --dev-unhide \"A\" --cloak-on", args);
    }

    [Fact]
    public void BuildApplyArguments_NoDevices_StillRegistersAndCloaks()
    {
        Assert.Equal($"--app-reg \"{App}\" --cloak-on", HidHideCli.BuildApplyArguments([], [], App));
    }

    [Fact]
    public void BuildApplyArguments_ComparesIdsIgnoringCase()
    {
        var args = HidHideCli.BuildApplyArguments([@"hid\vid_1"], [@"HID\VID_1"], App);

        Assert.Equal($"--app-reg \"{App}\" --cloak-on", args);
    }

    [Fact]
    public void BuildApplyArguments_PassesSpecialCharactersIntact()
    {
        const string id = @"HID\VID_0EB7&PID_1839&MI_00\8&2A1B3C4D&0&0000 #1";

        var args = HidHideCli.BuildApplyArguments([], [id], @"C:\Program Files\Sim & Pedals\SimPedals.exe");

        Assert.Equal($"--app-reg \"C:\\Program Files\\Sim & Pedals\\SimPedals.exe\" --dev-hide \"{id}\" --cloak-on", args);
    }

    [Theory]
    [InlineData("a\"b")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    public void BuildApplyArguments_RejectsQuotesAndControlCharacters(string bad)
    {
        Assert.Throws<ArgumentException>(() => HidHideCli.BuildApplyArguments([], [bad], App));
        Assert.Throws<ArgumentException>(() => HidHideCli.BuildApplyArguments([bad], [], App));
        Assert.Throws<ArgumentException>(() => HidHideCli.BuildApplyArguments([], [], bad));
        Assert.Throws<ArgumentException>(() => HidHideCli.BuildUnhideArguments([bad]));
    }

    [Fact]
    public void BuildApplyArguments_TrailingBackslashDoesNotEscapeTheClosingQuote()
    {
        Assert.Equal($"--app-reg \"{App}\" --dev-hide \"X\\\\\" --cloak-on", HidHideCli.BuildApplyArguments([], [@"X\"], App));
    }

    [Fact]
    public void BuildUnhideArguments_UnhidesEveryId()
    {
        Assert.Equal("--dev-unhide \"A&B\" --dev-unhide \"C D\"", HidHideCli.BuildUnhideArguments(["A&B", "C D"]));
    }

    [Fact]
    public void ApplyHiddenSet_SameSet_IsUnchangedWithoutRunning()
    {
        var hider = Create((_, _) => throw new InvalidOperationException("must not run"));

        Assert.Equal(HideResult.Unchanged, hider.ApplyHiddenSet(["a", "B"], ["b", "A"], forceRegister: false));
        Assert.Equal(HideResult.Unchanged, hider.ApplyHiddenSet([], [], forceRegister: false));
    }

    [Fact]
    public void ApplyHiddenSet_SameSet_ForceRegister_RegistersTheAppWithoutChangingDevices()
    {
        var calls = new List<(string Exe, string Args)>();
        var hider = Create((exe, args) => { calls.Add((exe, args)); return 0; });

        var result = hider.ApplyHiddenSet(["A"], ["a"], forceRegister: true);

        Assert.Equal(HideResult.Applied, result);
        Assert.Equal([(Cli, $"--app-reg \"{App}\" --cloak-on")], calls);
    }

    [Fact]
    public void ApplyHiddenSet_Change_RunsCliOnceWithBuiltArguments()
    {
        var calls = new List<(string Exe, string Args)>();
        var hider = Create((exe, args) => { calls.Add((exe, args)); return 0; });

        var result = hider.ApplyHiddenSet(["A"], ["B"], forceRegister: false);

        Assert.Equal(HideResult.Applied, result);
        Assert.Equal([(Cli, HidHideCli.BuildApplyArguments(["A"], ["B"], App))], calls);
    }

    [Theory]
    [InlineData(null, HideResult.Declined)]
    [InlineData(0, HideResult.Applied)]
    [InlineData(1, HideResult.Failed)]
    [InlineData(-5, HideResult.Failed)]
    public void ApplyHiddenSet_MapsExitCode(int? exitCode, HideResult expected)
    {
        Assert.Equal(expected, Create((_, _) => exitCode).ApplyHiddenSet([], ["A"], forceRegister: false));
    }

    [Fact]
    public void ApplyHiddenSet_RunnerThrows_IsFailed()
    {
        Assert.Equal(HideResult.Failed, Create((_, _) => throw new System.ComponentModel.Win32Exception(2)).ApplyHiddenSet([], ["A"], forceRegister: false));
    }

    [Fact]
    public void ApplyHiddenSet_InvalidId_IsFailedWithoutRunning()
    {
        var hider = Create((_, _) => throw new InvalidOperationException("must not run"));

        Assert.Equal(HideResult.Failed, hider.ApplyHiddenSet([], ["bad\"id"], forceRegister: false));
    }

    [Fact]
    public void UnhideAll_Empty_IsUnchangedWithoutRunning()
    {
        var hider = Create((_, _) => throw new InvalidOperationException("must not run"));

        Assert.Equal(HideResult.Unchanged, hider.UnhideAll([]));
    }

    [Fact]
    public void UnhideAll_RunsOnceAndMapsResult()
    {
        string? seen = null;
        var hider = Create((_, args) => { seen = args; return 0; });

        Assert.Equal(HideResult.Applied, hider.UnhideAll(["A", "B"]));
        Assert.Equal("--dev-unhide \"A\" --dev-unhide \"B\"", seen);
        Assert.Equal(HideResult.Declined, Create((_, _) => null).UnhideAll(["A"]));
        Assert.Equal(HideResult.Failed, Create((_, _) => 3).UnhideAll(["A"]));
    }

    [Fact]
    public void CandidateDirectories_RegistryFirst_ThenDefault()
    {
        var dirs = HidHideCli.CandidateDirectories(
        [
            new("Other", @"D:\Other"),
            new("HidHide", @"D:\Tools\HidHide\"),
        ]);

        Assert.Equal([@"D:\Tools\HidHide", HidHideCli.DefaultDirectory], dirs);
    }

    [Fact]
    public void Find_ReturnsFirstExistingCli_OrNull()
    {
        var entries = new[] { new UninstallEntry("HidHide", @"D:\HH") };

        Assert.Equal(@"D:\HH\x64\HidHideCLI.exe", HidHideCli.Find(entries, p => p.StartsWith(@"D:\HH")));
        Assert.Null(HidHideCli.Find(entries, _ => false));
    }

    [Fact]
    public void TryCreate_WhenHidHideInstalled_IsAvailable()
    {
        Assert.SkipUnless(HidHideCli.Find() is not null, "HidHide is not installed.");

        var hider = HidHideCli.TryCreate(App);

        Assert.NotNull(hider);
        Assert.True(hider.IsAvailable);
    }
}
