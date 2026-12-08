using System.Collections.Immutable;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SimPedalsTests-" + Guid.NewGuid().ToString("N"));

    public SettingsStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private SettingsStore Store() => new(_root, Path.Combine(_root, "localappdata"));
    private string SettingsDir => Path.Combine(_root, "Settings");

    private static Profile SampleProfile(string name = "P") => new(
        Guid.NewGuid(), name,
        ImmutableDictionary<string, AxisProfileEntry>.Empty.Add(
            "dev|Y", new AxisProfileEntry(new AxisTuning(1700, 65535, ResponseCurve.SCurve), new VJoyTarget(1, VJoyAxis.Y))));

    [Fact]
    public void RoundTrip_PreservesTuningAndCurve()
    {
        var store = Store();
        var p = SampleProfile();
        store.SaveProfile(p);

        var loaded = Assert.Single(Store().LoadProfiles());
        var entry = loaded.Axes["dev|Y"];
        Assert.Equal(p.Id, loaded.Id);
        Assert.Equal(1700, entry.Tuning.RawMin);
        Assert.Equal(65535, entry.Tuning.RawMax);
        Assert.Equal(ResponseCurve.SCurve.Points, entry.Tuning.Curve.Points);
        Assert.Equal(new VJoyTarget(1, VJoyAxis.Y), entry.Target);
    }

    [Fact]
    public void ProfileFile_IsHumanReadable()
    {
        var store = Store();
        var p = SampleProfile();
        store.SaveProfile(p);
        var text = File.ReadAllText(Path.Combine(SettingsDir, "profiles", p.Id + ".json"));
        Assert.Contains("\"x\":", text);
        Assert.Contains("\"Y\"", text); // enum as string
        Assert.Contains("\"schemaVersion\": 1", text);
        Assert.Contains("\n", text);
    }

    [Fact]
    public void GlobalSettings_RoundTrip()
    {
        var group = new DeviceGroup(Guid.NewGuid(), "Pedals");
        var g = new GlobalSettings
        {
            DefaultProfileId = Guid.NewGuid(),
            Devices = ImmutableDictionary<string, DeviceSettings>.Empty.Add("k",
                new DeviceSettings("Name", true,
                    ImmutableDictionary<string, AxisSettings>.Empty.Add("Y", new AxisSettings("Brake", true)),
                    group.Id, @"HID\VID_1&PID_2\7")),
            Groups = [group],
            HiddenByUs = [@"HID\VID_1&PID_2\7"],
            RegisteredAppPath = @"C:\Sim Pedals\SimPedals.exe",
        };
        var store = Store();
        store.SaveGlobal(g);

        var l = Store().LoadGlobal();
        Assert.Equal(g.DefaultProfileId, l.DefaultProfileId);
        var d = l.Devices["k"];
        Assert.Equal("Name", d.Name);
        Assert.True(d.UseInGames);
        Assert.Equal(group.Id, d.GroupId);
        Assert.Equal(@"HID\VID_1&PID_2\7", d.LastInstanceId);
        Assert.Equal(new AxisSettings("Brake", true), d.Axes["Y"]);
        Assert.Equal(group, Assert.Single(l.Groups));
        Assert.Equal(@"HID\VID_1&PID_2\7", Assert.Single(l.HiddenByUs));
        Assert.Equal(@"C:\Sim Pedals\SimPedals.exe", l.RegisteredAppPath);
    }

    [Fact]
    public void ExeDirNotWritable_UsesLocalAppDataFallback()
    {
        var blocker = Path.Combine(_root, "iamafile");
        File.WriteAllText(blocker, "x");
        var local = Path.Combine(_root, "local");

        var store = new SettingsStore(blocker, local);

        Assert.True(store.UsedFallback);
        Assert.Equal(Path.Combine(local, "SimPedals"), store.Directory);
        store.SaveGlobal(new GlobalSettings());
        Assert.True(File.Exists(Path.Combine(store.Directory, "global.json")));
    }

    [Fact]
    public void WritableExeDir_UsesSettingsFolder()
    {
        var store = Store();
        Assert.False(store.UsedFallback);
        Assert.Equal(SettingsDir, store.Directory);
    }

    [Fact]
    public void Save_LeavesNoTmpFile()
    {
        var store = Store();
        store.SaveGlobal(new GlobalSettings());
        store.SaveProfile(SampleProfile());
        Assert.Empty(Directory.GetFiles(SettingsDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void CorruptGlobalJson_LoadsDefaultsAndKeepsBackup()
    {
        var store = Store();
        File.WriteAllText(Path.Combine(SettingsDir, "global.json"), "{not json");

        var g = store.LoadGlobal();

        Assert.Empty(g.Devices);
        Assert.Single(Directory.GetFiles(SettingsDir, "global.bad-*.json"));
        Assert.False(File.Exists(Path.Combine(SettingsDir, "global.json")));
    }

    [Fact]
    public void NewerSchemaVersion_TreatedAsCorrupt()
    {
        var store = Store();
        File.WriteAllText(Path.Combine(SettingsDir, "global.json"), "{\"schemaVersion\": 99}");

        var g = store.LoadGlobal();

        Assert.Equal(1, g.SchemaVersion);
        Assert.Single(Directory.GetFiles(SettingsDir, "global.bad-*.json"));
    }

    [Fact]
    public void NewerProfileSchemaVersion_IsSkippedAndBackedUp()
    {
        var store = Store();
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(SettingsDir, "profiles", id + ".json"),
            $"{{\"schemaVersion\": 2, \"id\": \"{id}\", \"name\": \"x\", \"axes\": {{}}}}");

        Assert.Empty(store.LoadProfiles());
        Assert.Single(Directory.GetFiles(Path.Combine(SettingsDir, "profiles"), $"{id}.bad-*.json"));
    }

    [Fact]
    public void CorruptProfile_IsSkippedAndBackedUp()
    {
        var store = Store();
        var good = SampleProfile("good");
        store.SaveProfile(good);
        var badId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(SettingsDir, "profiles", badId + ".json"), "garbage");

        var loaded = store.LoadProfiles();

        Assert.Equal(good.Id, Assert.Single(loaded).Id);
        Assert.Single(Directory.GetFiles(Path.Combine(SettingsDir, "profiles"), $"{badId}.bad-*.json"));
        // A second load must not trip over the backup file.
        Assert.Single(store.LoadProfiles());
    }

    [Theory]
    [InlineData("\"rawMin\": 5, \"rawMax\": 10")]                          // missing curve
    [InlineData("\"rawMin\": 5, \"rawMax\": 10, \"curve\": null")]         // null curve
    [InlineData("\"rawMin\": 5, \"rawMax\": 10, \"curve\": []")]           // too few points
    [InlineData("\"rawMin\": 5, \"rawMax\": 10, \"curve\": [{\"x\":0,\"y\":0}]")] // one point
    [InlineData("\"rawMin\": 5, \"rawMax\": 10, \"curve\": \"oops\"")]      // wrong type
    public void MissingOrInvalidCurve_LoadsAsLinear(string tuningBody)
    {
        var store = Store();
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(SettingsDir, "profiles", id + ".json"),
            $"{{\"schemaVersion\": 1, \"id\": \"{id}\", \"name\": \"x\", \"axes\": " +
            $"{{\"d|Y\": {{\"tuning\": {{{tuningBody}}}, \"target\": null}}}}}}");

        var entry = Assert.Single(store.LoadProfiles()).Axes["d|Y"];

        Assert.NotNull(entry.Tuning.Curve);
        Assert.Equal(ResponseCurve.Linear.Points, entry.Tuning.Curve.Points);
        Assert.Equal(5, entry.Tuning.RawMin);
        Assert.Equal(10, entry.Tuning.RawMax);
        Assert.Null(entry.Target);
    }

    [Fact]
    public void DeleteProfile_RemovesFile()
    {
        var store = Store();
        var p = SampleProfile();
        store.SaveProfile(p);
        store.DeleteProfile(p.Id);
        Assert.Empty(store.LoadProfiles());
    }

    private string WriteProfileJson(string axesJson, Guid? id = null)
    {
        var pid = id ?? Guid.NewGuid();
        File.WriteAllText(Path.Combine(SettingsDir, "profiles", pid + ".json"),
            $"{{\"schemaVersion\": 1, \"id\": \"{pid}\", \"name\": \"x\", \"axes\": {axesJson}}}");
        return pid.ToString();
    }

    [Theory]
    [InlineData("1e10")]
    [InlineData("5.5")]
    [InlineData("99999999999")]
    public void NonIntegerOrOutOfRangeNumber_BacksUpProfileAndKeepsOthers(string number)
    {
        var store = Store();
        var good = SampleProfile("good");
        store.SaveProfile(good);
        var badId = WriteProfileJson(
            $"{{\"d|Y\": {{\"tuning\": {{\"rawMin\": {number}, \"rawMax\": 10, \"curve\": null}}, \"target\": null}}}}");

        var loaded = store.LoadProfiles();

        Assert.Equal(good.Id, Assert.Single(loaded).Id);
        Assert.Single(Directory.GetFiles(Path.Combine(SettingsDir, "profiles"), $"{badId}.bad-*.json"));
    }

    [Theory]
    [InlineData("{\"tuning\": null, \"target\": null}")]
    [InlineData("{\"target\": null}")]
    [InlineData("null")]
    public void NullEntryOrTuning_IsDroppedOnLoad(string badEntry)
    {
        var store = Store();
        var id = WriteProfileJson(
            $"{{\"d|Y\": {badEntry}, \"d|Z\": {{\"tuning\": {{\"rawMin\": 1, \"rawMax\": 2}}}}}}");

        var p = store.LoadProfiles().Single(x => x.Id.ToString() == id);

        Assert.False(p.Axes.ContainsKey("d|Y"));
        Assert.True(p.Axes.ContainsKey("d|Z"));
        Assert.All(p.Axes.Values, e => Assert.NotNull(e.Tuning.Curve));
    }

    [Fact]
    public void NullDeviceAxesAndNullDictionaryValues_AreSanitized()
    {
        var store = Store();
        File.WriteAllText(Path.Combine(SettingsDir, "global.json"),
            "{\"devices\": {\"a\": {\"name\": \"A\", \"useInGames\": true, \"axes\": null}, \"b\": null, " +
            "\"c\": {\"axes\": {\"X\": null, \"Y\": {\"name\": \"n\", \"hidden\": false}}}}}");

        var g = store.LoadGlobal();

        Assert.Empty(g.Devices["a"].Axes);
        Assert.False(g.Devices.ContainsKey("b"));
        Assert.Equal("Y", Assert.Single(g.Devices["c"].Axes).Key);
        Assert.Empty(Directory.GetFiles(SettingsDir, "global.bad-*.json"));
    }

    [Fact]
    public void LockedCorruptFile_BackupFails_ThrowsUnavailableAndStaysInPlace()
    {
        var store = Store();
        var path = Path.Combine(SettingsDir, "global.json");
        File.WriteAllText(path, "{not json");

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Assert.Throws<SettingsUnavailableException>(() => store.LoadGlobal());
            Assert.Equal(path, ex.Path);
        }

        Assert.Equal("{not json", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(SettingsDir, "global.bad-*.json"));
    }

    [Fact]
    public void UnreadableGlobal_ThrowsUnavailable()
    {
        var store = Store();
        var path = Path.Combine(SettingsDir, "global.json");
        store.SaveGlobal(new GlobalSettings());

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<SettingsUnavailableException>(() => store.LoadGlobal());
    }

    [Fact]
    public void LockedCorruptProfile_BackupFails_ThrowsUnavailable()
    {
        var store = Store();
        var badPath = Path.Combine(SettingsDir, "profiles", Guid.NewGuid() + ".json");
        File.WriteAllText(badPath, "garbage");

        using (new FileStream(badPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Assert.Throws<SettingsUnavailableException>(() => store.LoadProfiles());
            Assert.Equal(badPath, ex.Path);
        }
        Assert.Equal("garbage", File.ReadAllText(badPath));
    }

    [Fact]
    public void UnreadableProfile_ThrowsUnavailable()
    {
        var store = Store();
        var p = SampleProfile();
        store.SaveProfile(p);
        var path = Path.Combine(SettingsDir, "profiles", p.Id + ".json");

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<SettingsUnavailableException>(() => store.LoadProfiles());
    }

    [Fact]
    public void BackupWithSameTimestamp_DoesNotOverwriteEarlierBackup()
    {
        var fixedNow = new DateTime(2026, 12, 8, 7, 45, 0, 123);
        var store = new SettingsStore(_root, Path.Combine(_root, "localappdata"), () => fixedNow);
        var path = Path.Combine(SettingsDir, "global.json");

        File.WriteAllText(path, "{first");
        store.LoadGlobal();
        File.WriteAllText(path, "{second");
        store.LoadGlobal();

        var backups = Directory.GetFiles(SettingsDir, "global.bad-*.json").Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(["global.bad-20261208074500123-1.json", "global.bad-20261208074500123.json"], backups);
        Assert.Equal("{first", File.ReadAllText(Path.Combine(SettingsDir, "global.bad-20261208074500123.json")));
    }
}
