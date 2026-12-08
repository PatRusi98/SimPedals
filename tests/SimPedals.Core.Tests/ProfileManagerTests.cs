using System.Collections.Immutable;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Tests;

public sealed class ProfileManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SimPedalsTests-" + Guid.NewGuid().ToString("N"));

    public ProfileManagerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private SettingsStore Store() => new(_root, Path.Combine(_root, "localappdata"));

    [Fact]
    public void FirstRun_CreatesDefaultProfileNamedDefault()
    {
        var pm = new ProfileManager(Store());
        Assert.Single(pm.Profiles);
        Assert.Equal("Default", pm.Default.Name);
        Assert.Equal(pm.Default.Id, Store().LoadGlobal().DefaultProfileId);
    }

    [Fact]
    public void Reload_DoesNotCreateAnotherDefault()
    {
        var first = new ProfileManager(Store()).Default.Id;
        var pm = new ProfileManager(Store());
        Assert.Single(pm.Profiles);
        Assert.Equal(first, pm.Default.Id);
    }

    [Fact]
    public void Create_BasedOnAProfile_CopiesRangeAndTarget_WithALinearCurve()
    {
        var pm = new ProfileManager(Store());
        var source = pm.Default with
        {
            Axes = ImmutableDictionary<string, AxisProfileEntry>.Empty
                .Add("DEV|X", new AxisProfileEntry(new AxisTuning(4000, 100, ResponseCurve.Progressive), new VJoyTarget(1, VJoyAxis.Y)))
                .Add("DEV|Y", new AxisProfileEntry(new AxisTuning(10, 900, ResponseCurve.SCurve), null)),
        };
        pm.Update(source);

        var created = pm.Create("Rain", basedOn: source);

        Assert.Equal(new AxisProfileEntry(new AxisTuning(4000, 100, ResponseCurve.Linear), new VJoyTarget(1, VJoyAxis.Y)), created.Axes["DEV|X"]);
        Assert.Equal(new AxisProfileEntry(new AxisTuning(10, 900, ResponseCurve.Linear), null), created.Axes["DEV|Y"]);
        Assert.Equal(2, created.Axes.Count);
        var reloaded = new ProfileManager(Store()).Profiles.Single(p => p.Id == created.Id).Axes["DEV|X"];
        Assert.Equal((4000, 100, new VJoyTarget(1, VJoyAxis.Y)), (reloaded.Tuning.RawMin, reloaded.Tuning.RawMax, reloaded.Target));
        Assert.Equal(ResponseCurve.Linear.Points, reloaded.Tuning.Curve.Points);
    }

    [Fact]
    public void Create_TrimsNameAndAllowsDuplicates()
    {
        var pm = new ProfileManager(Store());
        var a = pm.Create("  Race  ");
        var b = pm.Create("Race");
        Assert.Equal("Race", a.Name);
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(3, new ProfileManager(Store()).Profiles.Count);
    }

    [Fact]
    public void Duplicate_CopiesAxesWithNewId()
    {
        var pm = new ProfileManager(Store());
        var src = pm.Default with
        {
            Axes = ImmutableDictionary<string, AxisProfileEntry>.Empty.Add(
                "d|Y", new AxisProfileEntry(new AxisTuning(10, 20, ResponseCurve.Progressive), new VJoyTarget(1, VJoyAxis.Z)))
        };
        pm.Update(src);

        var copy = pm.Duplicate(src.Id, "Copy");

        Assert.NotEqual(src.Id, copy.Id);
        Assert.Equal("Copy", copy.Name);
        Assert.Equal(src.Axes["d|Y"], copy.Axes["d|Y"]);
        var reloaded = new ProfileManager(Store()).Profiles.Single(p => p.Id == copy.Id);
        Assert.Equal(ResponseCurve.Progressive.Points, reloaded.Axes["d|Y"].Tuning.Curve.Points);
    }

    [Fact]
    public void Delete_DefaultProfile_MakesAnotherDefault()
    {
        var pm = new ProfileManager(Store());
        var other = pm.Create("Zeta");
        var oldDefault = pm.Default.Id;

        pm.Delete(oldDefault);

        Assert.Equal(other.Id, pm.Default.Id);
        Assert.Equal(other.Id, Store().LoadGlobal().DefaultProfileId);
        Assert.DoesNotContain(pm.Profiles, p => p.Id == oldDefault);
    }

    [Fact]
    public void Delete_LastProfile_Throws()
    {
        var pm = new ProfileManager(Store());
        Assert.Throws<InvalidOperationException>(() => pm.Delete(pm.Default.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rename_EmptyName_Throws(string name)
    {
        var pm = new ProfileManager(Store());
        Assert.Throws<ArgumentException>(() => pm.Rename(pm.Default.Id, name));
        Assert.Throws<ArgumentException>(() => pm.Create(name));
        Assert.Throws<ArgumentException>(() => pm.Duplicate(pm.Default.Id, name));
    }

    [Fact]
    public void Rename_Persists()
    {
        var pm = new ProfileManager(Store());
        pm.Rename(pm.Default.Id, " Street ");
        Assert.Equal("Street", new ProfileManager(Store()).Default.Name);
    }

    [Fact]
    public void SetDefault_PersistsAcrossReload()
    {
        var pm = new ProfileManager(Store());
        var other = pm.Create("Other");
        pm.SetDefault(other.Id);
        Assert.Equal(other.Id, new ProfileManager(Store()).Default.Id);
    }

    [Fact]
    public void SetDefault_KeepsOtherGlobalSettings()
    {
        var store = Store();
        var pm = new ProfileManager(store);
        var other = pm.Create("Other");
        store.SaveGlobal(store.LoadGlobal() with { HiddenByUs = ["x"] });

        pm.SetDefault(other.Id);

        Assert.Equal("x", Assert.Single(store.LoadGlobal().HiddenByUs));
    }

    [Fact]
    public void MissingDefaultProfileId_FallsBackToFirstByNameAndPersists()
    {
        var store = Store();
        var pm = new ProfileManager(store);
        var b = pm.Create("B");
        var a = pm.Create("A");
        store.SaveGlobal(store.LoadGlobal() with { DefaultProfileId = Guid.NewGuid() });

        var reloaded = new ProfileManager(store);

        Assert.Equal(a.Id, reloaded.Default.Id); // "A" < "B" < "Default"
        Assert.Equal(a.Id, store.LoadGlobal().DefaultProfileId);
        Assert.NotEqual(b.Id, reloaded.Default.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Update_EmptyOrNullName_Throws(string? name)
    {
        var pm = new ProfileManager(Store());
        Assert.Throws<ArgumentException>(() => pm.Update(pm.Default with { Name = name! }));
        Assert.Equal("Default", new ProfileManager(Store()).Default.Name);
    }

    [Fact]
    public void Update_TrimsName()
    {
        var pm = new ProfileManager(Store());
        pm.Update(pm.Default with { Name = "  Wet  " });
        Assert.Equal("Wet", new ProfileManager(Store()).Default.Name);
    }

    [Fact]
    public void Update_NullAxes_Throws()
    {
        var pm = new ProfileManager(Store());
        Assert.Throws<ArgumentException>(() => pm.Update(pm.Default with { Axes = null! }));
    }

    [Fact]
    public void Update_UnknownId_Throws()
    {
        var pm = new ProfileManager(Store());
        var ghost = pm.Default with { Id = Guid.NewGuid() };
        Assert.Throws<KeyNotFoundException>(() => pm.Update(ghost));
        Assert.Single(new ProfileManager(Store()).Profiles);
    }

    [Fact]
    public void UnreadableGlobal_CtorThrowsAndGlobalUntouched()
    {
        var store = Store();
        var pm = new ProfileManager(store);
        var other = pm.Create("Other");
        pm.SetDefault(other.Id);
        var globalPath = Path.Combine(store.Directory, "global.json");
        var before = File.ReadAllBytes(globalPath);

        using (new FileStream(globalPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<SettingsUnavailableException>(() => new ProfileManager(Store()));

        Assert.Equal(before, File.ReadAllBytes(globalPath));
    }

    [Fact]
    public void UnreadableProfile_CtorThrowsAndWritesNothing()
    {
        var store = Store();
        var pm = new ProfileManager(store);
        var globalPath = Path.Combine(store.Directory, "global.json");
        var profilePath = Path.Combine(store.Directory, "profiles", pm.Default.Id + ".json");
        var before = File.ReadAllBytes(globalPath);

        using (new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<SettingsUnavailableException>(() => new ProfileManager(Store()));

        Assert.Equal(before, File.ReadAllBytes(globalPath));
        Assert.Single(Directory.GetFiles(Path.Combine(store.Directory, "profiles"), "*.json"));
    }

    [Fact]
    public void CorruptGlobalWithFailedBackup_CtorThrowsAndFileUnchanged()
    {
        var store = Store();
        new ProfileManager(store);
        var globalPath = Path.Combine(store.Directory, "global.json");
        File.WriteAllText(globalPath, "{not json");

        using (new FileStream(globalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<SettingsUnavailableException>(() => new ProfileManager(Store()));

        Assert.Equal("{not json", File.ReadAllText(globalPath));
    }
}
