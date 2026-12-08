# SimPedals Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A portable Windows app that reads HID game-controller axes, applies per-axis raw min/max and a response curve, and feeds the result to vJoy, hiding the physical devices from games via HidHide.

**Architecture:** Three layers. `SimPedals.Core` (pure .NET, fully unit-tested) holds the model, the processing pipeline, settings/profiles, vJoy axis assignment and the output engine behind small interfaces. `SimPedals.Windows` implements those interfaces against `hid.dll`/SetupAPI, `vJoyInterface.dll`, `HidHideCLI.exe` and the pinned-installer downloader. `SimPedals.App` is the WPF UI (MVVM) plus tray icon, composing everything by hand in `App.xaml.cs`.

**Tech Stack:** C# 13 / .NET 10 (`net10.0`, `net10.0-windows`), WPF, CommunityToolkit.Mvvm, Microsoft.Windows.CsWin32 (P/Invoke source generator), System.Text.Json, xUnit. WinForms `NotifyIcon` for the tray (no extra package).

**Spec:** `docs/superpowers/specs/2026-12-08-simpedals-design.md`

## Global Constraints

- Windows 10/11 x64 only; target frameworks `net10.0` (Core, tests) and `net10.0-windows` (Windows, App).
- App runs **without admin**; UAC only for: installing vJoy/HidHide, configuring vJoy, changing HidHide hidden devices / Unhide all.
- Output reaches games **only after Save**; the editor shows a preview from unsaved values.
- No deadzone, smoothing, saturation, invert checkbox, history graph, virtual/added axes, game profiles or game detection.
- **Min > max inverts** the axis; output always clamped to [0, 1] before scaling to vJoy.
- New devices start with **"Use in games via SimPedals" = off**; only "on" devices are fed to vJoy and hidden.
- HidHide hiding persists when SimPedals is not running; no hide/unhide on start/exit.
- vJoy/HidHide are **not bundled**; installers are downloaded from pinned URLs and accepted only if **SHA-256** matches; run elevated with their normal UI.
- Settings in `Settings\` next to the exe (JSON); fallback `%LOCALAPPDATA%\SimPedals\` if not writable.
- UI and code in English; all UI strings in `Strings.resx`. No explanatory helper texts in the UI except the hint line under the curve: `Drag points · double-click to add/remove · presets: Linear · Progressive · Degressive · S-curve`.
- MIT license; self-contained single-file exe published by GitHub Actions.
- Never commit `DIView.exe` (proprietary; already in `.gitignore`).

## Review Focus

1. **min == max** (e.g. Set min pressed at the same raw value as max) → output 0, never NaN/∞; pinned in Task 2.
2. **Identical DIY boards** (same VID/PID, no serial, or the *same* fake serial on several boards) → each connected board gets a distinct identity (fall back to USB location when serials collide); pinned in Task 3.
3. **One device unplugged mid-race** → only that device's vJoy axes go to their safe value, others keep feeding; replug restores; pinned in Task 6.
4. **Corrupt / unreadable / newer-schema settings JSON** → app starts with defaults, renames the bad file to `*.bad-<timestamp>.json`, never crashes; pinned in Task 4.
5. **Unusual HID ranges** (signed logical min like −32768..32767, 8/10/12-bit axes, raw value outside min/max) → raw shown as reported, output clamped; pinned in Tasks 2 and 7.

---

## File Structure

```
SimPedals.sln
Directory.Build.props                     # LangVersion, Nullable, TreatWarningsAsErrors
src/SimPedals.Core/
  Model/DeviceIdentity.cs                 # identity key building + collision handling
  Model/DeviceSnapshot.cs                 # DeviceInfo, AxisInfo, AxisSample records
  Model/VJoyAxis.cs                       # VJoyTarget record, VJoyAxis enum
  Processing/ResponseCurve.cs             # points, presets, monotone cubic evaluation
  Processing/AxisTransform.cs             # normalize (min/max/invert/clamp), vJoy scaling
  Settings/GlobalSettings.cs              # names, groups, hidden axes, use-in-games, default profile id
  Settings/Profile.cs                     # per-axis AxisTuning
  Settings/SettingsStore.cs               # JSON load/save, fallback dir, corrupt-file handling
  Settings/ProfileManager.cs              # create/duplicate/rename/delete/set default
  Mapping/VJoyAssigner.cs                 # auto-assign free vJoy axes
  Engine/Abstractions.cs                  # IHidInput, IVJoyOutput, IDeviceHider
  Engine/ConfigurationSession.cs          # working vs saved config, dirty flag, Save/Discard
  Engine/OutputEngine.cs                  # feed loop, safety (disconnect/shutdown)
src/SimPedals.Windows/
  NativeMethods.txt                       # CsWin32 API list
  Hid/HidDeviceEnumerator.cs              # SetupAPI enumeration, caps, serial, location path
  Hid/HidAxisReader.cs                    # per-device read thread, HidP value extraction
  Hid/HidInput.cs                         # IHidInput impl, hot-plug polling
  Hid/DeviceReport.cs                     # "Export device report" JSON
  VJoy/VJoyNative.cs                      # dynamic load of vJoyInterface.dll
  VJoy/VJoyOutput.cs                      # IVJoyOutput impl
  VJoy/VJoyConfigurator.cs                # elevated vJoyConfig.exe
  HidHide/HidHideCli.cs                   # IDeviceHider impl via elevated HidHideCLI.exe
  Dependencies/DependencyManifest.cs      # pinned URLs, hashes, min versions
  Dependencies/DependencyInstaller.cs     # detect, download, verify, run elevated
  Elevation.cs                            # run a process with Verb=runas, wait, exit code
src/SimPedals.App/
  App.xaml(.cs)                           # composition root, single instance, crash handler
  Tray/TrayIcon.cs
  Resources/Strings.resx
  ViewModels/MainViewModel.cs             # top bar: profiles, save, status
  ViewModels/DashboardViewModel.cs, DeviceBoxViewModel.cs, AxisBarViewModel.cs
  ViewModels/AxisEditorViewModel.cs
  ViewModels/DevicesViewModel.cs
  Views/MainWindow.xaml, DashboardView.xaml, AxisEditorView.xaml, DevicesWindow.xaml
  Controls/CurveEditor.cs                 # custom FrameworkElement (OnRender + mouse)
tests/SimPedals.Core.Tests/               # xUnit, one file per Core file under test
tests/SimPedals.Windows.Tests/            # hardware/driver tests, auto-skipped when absent
tests/SimPedals.App.Tests/                # view-model tests
.github/workflows/ci.yml, release.yml
README.md, LICENSE
```

---

### Task 1: Solution scaffold + response curve

**Files:**
- Create: `SimPedals.sln`, `Directory.Build.props`, `src/SimPedals.Core/SimPedals.Core.csproj`, `src/SimPedals.Core/Processing/ResponseCurve.cs`, `tests/SimPedals.Core.Tests/SimPedals.Core.Tests.csproj`
- Test: `tests/SimPedals.Core.Tests/ResponseCurveTests.cs`

**Interfaces:**
- Produces:
  - `public readonly record struct CurvePoint(double X, double Y);`
  - `public sealed class ResponseCurve { IReadOnlyList<CurvePoint> Points; static ResponseCurve Linear/Progressive/Degressive/SCurve { get; } static ResponseCurve Create(IEnumerable<CurvePoint>); double Evaluate(double t); ResponseCurve WithPointMoved(int index, CurvePoint p); ResponseCurve WithPointAdded(CurvePoint p); ResponseCurve WithPointRemoved(int index); }`

Preset points (exact): Linear `(0,0),(1,1)`; Progressive `(0,0),(0.5,0.25),(1,1)`; Degressive `(0,0),(0.5,0.75),(1,1)`; S-curve `(0,0),(0.25,0.1),(0.75,0.9),(1,1)`.

- [ ] **Step 1: Scaffold** — `dotnet new sln`, `classlib` (net10.0) and `xunit` (net10.0) projects, add to sln, test project references Core. `Directory.Build.props`: `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `<ImplicitUsings>enable</ImplicitUsings>`.

- [ ] **Step 2: Write failing tests** in `ResponseCurveTests.cs`:

```csharp
[Fact] public void Linear_IsIdentity() { foreach (var t in new[]{0, .25, .5, 1.0}) Assert.Equal(t, ResponseCurve.Linear.Evaluate(t), 6); }
[Fact] public void Evaluate_PassesThroughEveryPoint() { var c = ResponseCurve.SCurve; foreach (var p in c.Points) Assert.Equal(p.Y, c.Evaluate(p.X), 6); }
[Fact] public void Evaluate_IsMonotonic() { foreach (var c in new[]{ResponseCurve.Progressive, ResponseCurve.Degressive, ResponseCurve.SCurve}) { double prev = -1; for (int i = 0; i <= 1000; i++) { var y = c.Evaluate(i / 1000.0); Assert.True(y >= prev - 1e-12); prev = y; } } }
[Fact] public void Evaluate_ClampsInput() { Assert.Equal(0, ResponseCurve.Linear.Evaluate(-0.5)); Assert.Equal(1, ResponseCurve.Linear.Evaluate(1.5)); }
[Fact] public void Create_RejectsFirstXNotZeroOrLastXNotOne() => Assert.Throws<ArgumentException>(() => ResponseCurve.Create(new[]{ new CurvePoint(0.1,0), new CurvePoint(1,1)}));
[Fact] public void Create_SortsAndForcesNonDecreasingY() { var c = ResponseCurve.Create(new[]{ new CurvePoint(1,1), new CurvePoint(0,0), new CurvePoint(0.5,1.2) }); Assert.Equal(new[]{0,0.5,1.0}, c.Points.Select(p => p.X)); Assert.True(c.Points[1].Y <= c.Points[2].Y); }
[Fact] public void WithPointMoved_KeepsEndpointsXFixed() { var c = ResponseCurve.Linear.WithPointMoved(0, new CurvePoint(0.3, 0.2)); Assert.Equal(0, c.Points[0].X); Assert.Equal(0.2, c.Points[0].Y); }
[Fact] public void WithPointMoved_CannotCrossNeighbours() { var c = ResponseCurve.SCurve.WithPointMoved(1, new CurvePoint(0.9, 0.1)); Assert.True(c.Points[1].X < c.Points[2].X); }
[Fact] public void WithPointRemoved_CannotRemoveEndpoints() { Assert.Equal(2, ResponseCurve.Linear.WithPointRemoved(0).Points.Count); }
```

- [ ] **Step 3: Run** `dotnet test --filter ResponseCurveTests` → FAIL (type missing).

- [ ] **Step 4: Implement `ResponseCurve`.** Immutable; points sorted by X, all coordinates clamped to [0,1], X strictly increasing (moved points clamped to `(prevX+0.01, nextX-0.01)`), Y forced non-decreasing (each Y = max(Y, previous Y)), endpoints' X fixed at 0 and 1 (Y movable). Evaluation: **monotone cubic Hermite (Fritsch–Carlson)**; for 2 points it reduces to a straight line.

- [ ] **Step 5: Run tests** → PASS.

- [ ] **Step 6: Commit** `feat(core): add response curve with presets and monotone evaluation`

---

### Task 2: Axis transform (normalize, invert, clamp, vJoy scaling)

**Files:**
- Create: `src/SimPedals.Core/Processing/AxisTransform.cs`
- Test: `tests/SimPedals.Core.Tests/AxisTransformTests.cs`

**Interfaces:**
- Consumes: `ResponseCurve.Evaluate(double)` (Task 1)
- Produces:
  - `public sealed record AxisTuning(int RawMin, int RawMax, ResponseCurve Curve);` (in `Settings/Profile.cs` namespace `SimPedals.Core.Settings`, created here)
  - `public static class AxisTransform { double Normalize(int raw, int rawMin, int rawMax); double Apply(int raw, AxisTuning tuning); int ToVJoy(double output, int vjoyMin, int vjoyMax); }`

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void Normalize_MapsMinToZeroMaxToOne() { Assert.Equal(0, AxisTransform.Normalize(1700, 1700, 65535)); Assert.Equal(1, AxisTransform.Normalize(65535, 1700, 65535)); }
[Fact] public void Normalize_ClampsOutsideRange() { Assert.Equal(0, AxisTransform.Normalize(400, 1700, 65535)); Assert.Equal(1, AxisTransform.Normalize(70000, 1700, 65535)); }
[Fact] public void Normalize_MinGreaterThanMax_Inverts() { Assert.Equal(1, AxisTransform.Normalize(100, 1000, 100)); Assert.Equal(0, AxisTransform.Normalize(1000, 1000, 100)); Assert.Equal(0.5, AxisTransform.Normalize(550, 1000, 100), 6); }
[Fact] public void Normalize_MinEqualsMax_ReturnsZero() { Assert.Equal(0, AxisTransform.Normalize(500, 500, 500)); Assert.Equal(0, AxisTransform.Normalize(900, 500, 500)); }
[Fact] public void Normalize_SignedRange() => Assert.Equal(0.5, AxisTransform.Normalize(0, -32768, 32768), 6);
[Fact] public void Apply_UsesCurve() => Assert.Equal(0.25, AxisTransform.Apply(500, new AxisTuning(0, 1000, ResponseCurve.Progressive)), 6);
[Fact] public void ToVJoy_ScalesAndClamps() { Assert.Equal(1, AxisTransform.ToVJoy(0, 1, 32768)); Assert.Equal(32768, AxisTransform.ToVJoy(1, 1, 32768)); Assert.Equal(32768, AxisTransform.ToVJoy(1.7, 1, 32768)); Assert.Equal(16385, AxisTransform.ToVJoy(0.5, 1, 32768)); }
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement** (round half away from zero in `ToVJoy`). **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(core): add axis normalization and vJoy scaling`

---

### Task 3: Device model and identity

**Files:**
- Create: `src/SimPedals.Core/Model/DeviceIdentity.cs`, `Model/DeviceSnapshot.cs`, `Model/VJoyAxis.cs`
- Test: `tests/SimPedals.Core.Tests/DeviceIdentityTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record DeviceInfo(string Key, string InstanceId, ushort VendorId, ushort ProductId, string ProductName, string? SerialNumber, string LocationPath, IReadOnlyList<AxisInfo> Axes);` — `InstanceId` is the HID device instance id (e.g. `HID\VID_0EB7&PID_6205\6&3A677CF2&0&0000`), used by HidHide.
  - `public sealed record AxisInfo(string Key, ushort UsagePage, ushort Usage, string DefaultName, int LogicalMin, int LogicalMax);` — `Key` = `$"{UsagePage:X2}:{Usage:X2}#{index}"` (index = occurrence of that usage within the device, 0-based).
  - `public readonly record struct AxisSample(string DeviceKey, string AxisKey, int Raw);`
  - `public enum VJoyAxis { X, Y, Z, Rx, Ry, Rz, Sl0, Sl1 }` and `public readonly record struct VJoyTarget(uint DeviceId, VJoyAxis Axis);` with `int HidUsage => 0x30 + (int)Axis`.
  - `public static class DeviceIdentity { IReadOnlyList<string> AssignKeys(IReadOnlyList<RawDeviceId> devices); }` with `public sealed record RawDeviceId(ushort Vid, ushort Pid, string? Serial, string LocationPath);` — returns one key per input, same order.

Key format: `VID_{vid:X4}&PID_{pid:X4}&SN_{serial}` when serial is non-empty **and unique among connected devices with the same VID/PID**; otherwise `VID_{vid:X4}&PID_{pid:X4}&LOC_{LocationPath}`.

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void UsesSerialWhenUnique() => Assert.Equal("VID_0EB7&PID_6205&SN_ABC", DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(0x0EB7,0x6205,"ABC","PCIROOT(0)#USB(2)") })[0]);
[Fact] public void FallsBackToLocationWithoutSerial() => Assert.Equal("VID_2341&PID_8036&LOC_PCIROOT(0)#USB(3)", DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(0x2341,0x8036,null,"PCIROOT(0)#USB(3)") })[0]);
[Fact] public void DuplicateSerials_FallBackToLocation() { var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(0x2341,0x8036,"HIDGF","L3"), new RawDeviceId(0x2341,0x8036,"HIDGF","L4") }); Assert.Equal(new[]{"VID_2341&PID_8036&LOC_L3","VID_2341&PID_8036&LOC_L4"}, k); }
[Fact] public void KeysAreDistinctForIdenticalBoards() { var k = DeviceIdentity.AssignKeys(new[]{ new RawDeviceId(1,2,"","L3"), new RawDeviceId(1,2,"","L4"), new RawDeviceId(1,2,"","L5") }); Assert.Equal(3, k.Distinct().Count()); }
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(core): add device model and identity keys`

---

### Task 4: Settings, profiles and storage

**Files:**
- Create: `src/SimPedals.Core/Settings/GlobalSettings.cs`, `Settings/Profile.cs` (extend from Task 2), `Settings/SettingsStore.cs`, `Settings/ProfileManager.cs`
- Test: `tests/SimPedals.Core.Tests/SettingsStoreTests.cs`, `ProfileManagerTests.cs`

**Interfaces:**
- Consumes: `AxisTuning`, `ResponseCurve`, `VJoyTarget` (Tasks 1–3)
- Produces:
  - `public sealed record GlobalSettings { int SchemaVersion = 1; Guid DefaultProfileId; ImmutableDictionary<string, DeviceSettings> Devices; ImmutableList<DeviceGroup> Groups; }`
  - `public sealed record DeviceSettings(string? Name, bool UseInGames, ImmutableDictionary<string, AxisSettings> Axes, Guid? GroupId);`
  - `public sealed record AxisSettings(string? Name, bool Hidden);`
  - `public sealed record DeviceGroup(Guid Id, string Name);`
  - `public sealed record Profile(Guid Id, string Name, ImmutableDictionary<string, AxisProfileEntry> Axes);` key = `$"{deviceKey}|{axisKey}"`
  - `public sealed record AxisProfileEntry(AxisTuning Tuning, VJoyTarget? Target);`
  - `public sealed class SettingsStore { SettingsStore(string exeDirectory, string localAppDataDirectory); string Directory { get; } bool UsedFallback { get; } GlobalSettings LoadGlobal(); void SaveGlobal(GlobalSettings); IReadOnlyList<Profile> LoadProfiles(); void SaveProfile(Profile); void DeleteProfile(Guid id); }`
  - `public sealed class ProfileManager { ProfileManager(SettingsStore); IReadOnlyList<Profile> Profiles; Profile Default; Profile Create(string name); Profile Duplicate(Guid id, string newName); void Rename(Guid id, string name); void Delete(Guid id); void SetDefault(Guid id); }`

Layout: `<dir>\global.json`, `<dir>\profiles\<guid>.json`. `ResponseCurve` serialized as its point list. Writes are atomic (write `*.tmp`, then `File.Move(overwrite: true)`).

- [ ] **Step 1: Failing tests** (use a temp directory per test):

```csharp
[Fact] public void FirstRun_CreatesDefaultProfileNamedDefault() { var pm = new ProfileManager(Store()); Assert.Single(pm.Profiles); Assert.Equal("Default", pm.Default.Name); }
[Fact] public void RoundTrip_PreservesTuningAndCurve() { /* save profile with AxisTuning(1700,65535,SCurve) and VJoyTarget(1,VJoyAxis.Y); reload; assert equal points, min, max, target */ }
[Fact] public void ExeDirNotWritable_UsesLocalAppDataFallback() { /* exe dir = path made read-only via ACL-free trick: pass a path to an existing *file* so Directory.CreateDirectory fails */ Assert.True(store.UsedFallback); }
[Fact] public void CorruptGlobalJson_LoadsDefaultsAndKeepsBackup() { File.WriteAllText(Path.Combine(dir,"global.json"), "{not json"); var g = Store().LoadGlobal(); Assert.Empty(g.Devices); Assert.Single(Directory.GetFiles(dir, "global.bad-*.json")); }
[Fact] public void NewerSchemaVersion_TreatedAsCorrupt() { /* SchemaVersion = 99 → defaults + backup */ }
[Fact] public void CorruptProfile_IsSkippedAndBackedUp() { }
// ProfileManagerTests
[Fact] public void Duplicate_CopiesAxesWithNewId() { }
[Fact] public void Delete_DefaultProfile_MakesAnotherDefault() { }
[Fact] public void Delete_LastProfile_Throws() => Assert.Throws<InvalidOperationException>(() => pm.Delete(pm.Default.Id));
[Fact] public void Rename_EmptyName_Throws() { }
[Fact] public void SetDefault_PersistsAcrossReload() { }
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(core): add settings storage and profile management`

---

### Task 5: vJoy auto-assignment

**Files:**
- Create: `src/SimPedals.Core/Mapping/VJoyAssigner.cs`
- Test: `tests/SimPedals.Core.Tests/VJoyAssignerTests.cs`

**Interfaces:**
- Consumes: `Profile`, `AxisProfileEntry`, `VJoyTarget`, `DeviceInfo`, `GlobalSettings`
- Produces: `public static class VJoyAssigner { Profile AssignMissing(Profile profile, GlobalSettings global, IReadOnlyList<DeviceInfo> connected); int RequiredVJoyDevices(Profile profile); }`

Rules: only devices with `UseInGames == true`; only non-hidden axes; axes that already have a `Target` keep it; free slots filled in order vJoy device 1 X→Sl1, then device 2 …; device/axis order = order of `connected` and `DeviceInfo.Axes`. Axes of devices with `UseInGames == false` get `Target = null`. Missing `AxisProfileEntry` is created with `AxisTuning(axis.LogicalMin, axis.LogicalMax, ResponseCurve.Linear)`.

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void UseInGamesOff_AssignsNothing() { }
[Fact] public void AssignsInOrder_XYZ() { /* Fanatec X,Y,Z visible, R hidden → vJoy1 X,Y,Z; R has no target */ }
[Fact] public void ThreeDiyBoards_ShareOneVJoyDevice() { /* each board has one axis → vJoy1 X, Y, Z */ }
[Fact] public void ExistingTargetsArePreserved_AndSkipped() { /* existing axis on vJoy1 X → next new one gets Y */ }
[Fact] public void NinthAxis_GoesToDevice2() { Assert.Equal(2, VJoyAssigner.RequiredVJoyDevices(p)); }
[Fact] public void TurningUseInGamesOff_ClearsTargets() { }
[Fact] public void NewEntry_DefaultsToLogicalRangeAndLinear() { }
```

- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS.
- [ ] **Step 5: Commit** `feat(core): add vJoy auto-assignment`

---

### Task 6: Configuration session and output engine

**Files:**
- Create: `src/SimPedals.Core/Engine/Abstractions.cs`, `Engine/ConfigurationSession.cs`, `Engine/OutputEngine.cs`
- Test: `tests/SimPedals.Core.Tests/ConfigurationSessionTests.cs`, `OutputEngineTests.cs` (with hand-written fakes in `tests/SimPedals.Core.Tests/Fakes/`)

**Interfaces:**
- Consumes: Tasks 2–5
- Produces:

```csharp
public interface IHidInput : IDisposable {
    IReadOnlyList<DeviceInfo> Devices { get; }
    event Action<DeviceInfo>? DeviceConnected;
    event Action<string>? DeviceDisconnected;          // device key
    event Action<AxisSample>? Sample;                  // raised on any value change, from reader threads
    int? GetRaw(string deviceKey, string axisKey);     // latest value
    void Start();
}
public interface IVJoyOutput {
    bool IsAvailable { get; }
    bool Acquire(uint deviceId);
    void SetAxis(VJoyTarget target, double output);    // output in [0,1]; impl scales via AxisTransform.ToVJoy
    void Relinquish(uint deviceId);
}
public interface IDeviceHider {
    bool IsAvailable { get; }
    HideResult ApplyHiddenSet(IReadOnlyCollection<string> deviceInstancePaths); // full desired set; may prompt UAC
    HideResult UnhideAll();
}
public enum HideResult { Applied, Unchanged, Declined, Failed, NotInstalled }
```

- `public sealed class ConfigurationSession { GlobalSettings SavedGlobal, WorkingGlobal; Profile SavedProfile, WorkingProfile; bool IsDirty; event Action? Changed; void UpdateGlobal(Func<GlobalSettings,GlobalSettings>); void UpdateProfile(Func<Profile,Profile>); SaveResult Save(); void Discard(); void SwitchProfile(Guid id); }` — `Save()` persists via `SettingsStore`, runs `VJoyAssigner.AssignMissing`, hands the saved config to `OutputEngine.Apply`, and calls `IDeviceHider.ApplyHiddenSet` **only if** the set of `UseInGames` devices changed. `SwitchProfile` throws `InvalidOperationException` when `IsDirty` (UI asks first). `public sealed record SaveResult(bool Saved, HideResult Hide, int RequiredVJoyDevices);`
- `public sealed class OutputEngine : IDisposable { OutputEngine(IHidInput, IVJoyOutput); void Apply(GlobalSettings, Profile); double? PreviewOutput(string deviceKey, string axisKey, AxisTuning tuning); void Shutdown(); }` — on every `Sample`, if the axis has a saved `Target` and its device is `UseInGames`, `SetAxis(target, AxisTransform.Apply(raw, savedTuning))`. Safe value = `AxisTransform.Apply` output for `t = 0`, i.e. `tuning.Curve.Evaluate(0)`.

- [ ] **Step 1: Failing tests**

```csharp
// ConfigurationSessionTests
[Fact] public void Edit_SetsDirty_AndDoesNotReachEngine() { /* change RawMin in working profile → IsDirty; fake vJoy receives values computed with the OLD min */ }
[Fact] public void Save_AppliesToEngine_AndClearsDirty() { }
[Fact] public void Save_CallsHiderOnlyWhenUseInGamesSetChanges() { /* rename → hider not called; toggle UseInGames → called once with that device's instance path */ }
[Fact] public void Save_HiderDeclined_StillSavesAndReportsDeclined() { Assert.Equal(HideResult.Declined, result.Hide); Assert.True(result.Saved); }
[Fact] public void Discard_RestoresSaved() { }
[Fact] public void SwitchProfile_WhenDirty_Throws() { }
[Fact] public void NewDevice_IsNotFedOrHiddenUntilEnabledAndSaved() { }
// OutputEngineTests
[Fact] public void Sample_FeedsMappedAxis() { /* raw 33617 with min 1700 max 65535 linear → SetAxis(vJoy1 Y, 0.5) */ }
[Fact] public void UnmappedOrDisabledDevice_IsNotFed() { }
[Fact] public void Disconnect_SetsOnlyThatDevicesAxesToSafeValue() { /* two devices on vJoy1 X and Y; disconnect device A → X gets safe value; next sample of B still feeds Y */ }
[Fact] public void Reconnect_ResumesFeeding() { }
[Fact] public void Shutdown_SetsAllAxesToSafeValue_AndRelinquishes() { }
[Fact] public void SafeValue_IsCurveAtZero() { /* curve first point (0,0.1) → safe 0.1 */ }
[Fact] public void PreviewOutput_UsesGivenTuning_NotSaved() { }
```

- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS. Engine must be thread-safe: samples arrive on reader threads; `Apply` swaps an immutable config snapshot via `Volatile.Write`.
- [ ] **Step 5: Commit** `feat(core): add configuration session and output engine`

---

### Task 7: HID input (Windows)

**Files:**
- Create: `src/SimPedals.Windows/SimPedals.Windows.csproj` (net10.0-windows, `AllowUnsafeBlocks`, package `Microsoft.Windows.CsWin32`), `NativeMethods.txt`, `Hid/HidDeviceEnumerator.cs`, `Hid/HidAxisReader.cs`, `Hid/HidInput.cs`, `Hid/DeviceReport.cs`
- Test: `tests/SimPedals.Windows.Tests/HidInputTests.cs`, `HidValueTests.cs`

**Interfaces:**
- Consumes: `IHidInput`, `DeviceInfo`, `AxisInfo`, `AxisSample`, `DeviceIdentity.AssignKeys`
- Produces: `public sealed class HidInput : IHidInput { HidInput(TimeSpan hotplugPollInterval); }`, `public static class DeviceReport { string ToJson(DeviceInfo device, string devicePath); }`, `internal static class HidValue { static int SignExtend(uint value, int bitSize, int logicalMin); }` (`InternalsVisibleTo("SimPedals.Windows.Tests")`)

Decisions:
- Enumerate `HidD_GetHidGuid` interfaces via SetupAPI; keep only top-level collections with Usage Page 0x01 and Usage 0x04 (Joystick), 0x05 (Gamepad) or 0x08 (Multi-axis), or Usage Page 0x02 (Simulation controls).
- Open with access `GENERIC_READ`, share `FILE_SHARE_READ | FILE_SHARE_WRITE`, `FILE_FLAG_OVERLAPPED`; if open fails, list the device as unavailable instead of crashing.
- Axes = input value caps that are not buttons, Usage Page 0x01 usages 0x30–0x38 and Usage Page 0x02 usages (0xBA rudder, 0xBB throttle, 0xC4 accelerator, 0xC5 brake, 0xC6 clutch, 0xC8 steering), expanding usage ranges. `DefaultName` from the usage (e.g. "X", "Rz", "Brake").
- Raw value: `HidP_GetUsageValue`, sign-extended with `SignExtend` when `LogicalMin < 0`.
- Serial: `HidD_GetSerialNumberString` (empty/failed → null). Location: `DEVPKEY_Device_LocationPaths` (first entry) of the USB parent; fall back to the parent's instance id.
- `DeviceInfo.InstanceId` = the HID device instance id (`CM_Get_Device_ID` of the device node); also written into `DeviceReport`.
- One reader thread per device; `Sample` raised only when a value changes. Hot-plug: re-enumerate every `hotplugPollInterval` (1 s) and diff by key.

- [ ] **Step 1: Failing unit tests** (no hardware):

```csharp
[Theory] [InlineData(0xFFFFu, 16, -32768, -1)] [InlineData(0x7FFFu, 16, -32768, 32767)] [InlineData(0x3FFu, 10, 0, 1023)]
public void SignExtend_Works(uint v, int bits, int min, int expected) => Assert.Equal(expected, HidValue.SignExtend(v, bits, min));
```

- [ ] **Step 2: Hardware test**, auto-skipped when no Fanatec (VID 0x0EB7) is present:

```csharp
[SkippableFact] public void Fanatec_CslPedalsLck_HasXYZAxes() { Skip.IfNot(HidInputProbe.HasVid(0x0EB7)); /* DeviceInfo with PID 0x6205, axes contain usages 0x30,0x31,0x32 */ }
```
(package `Xunit.SkippableFact`)

- [ ] **Step 3: Run** → FAIL. **Step 4: Implement.** **Step 5: Run** → PASS (hardware test PASS on the dev machine with pedals connected).
- [ ] **Step 6: Manual check** — a throwaway console in the test project (`dotnet test --filter Manual_PrintSamples`, explicit `[Fact(Explicit = true)]`) prints samples for 10 s while pressing throttle/brake/clutch: X, Y, Z move independently; brake rests above 0.
- [ ] **Step 7: Commit** `feat(windows): add HID axis input with hot-plug`

---

### Task 8: vJoy output and configuration

**Files:**
- Create: `src/SimPedals.Windows/VJoy/VJoyNative.cs`, `VJoy/VJoyOutput.cs`, `VJoy/VJoyConfigurator.cs`, `Elevation.cs`
- Test: `tests/SimPedals.Windows.Tests/VJoyOutputTests.cs`

**Interfaces:**
- Consumes: `IVJoyOutput`, `VJoyTarget`, `AxisTransform.ToVJoy`
- Produces: `public sealed class VJoyOutput : IVJoyOutput { static VJoyOutput TryCreate(out string? error); Version? DriverVersion; bool AxisExists(VJoyTarget); }`, `public static class VJoyConfigurator { Task<bool> EnsureAxesAsync(uint deviceId, IEnumerable<VJoyAxis> axes); }`, `public static class Elevation { Task<int?> RunElevatedAsync(string exe, string args); }` (null = UAC declined)

Decisions:
- Locate the install dir from the vJoy uninstall registry entry (`DisplayName` starts with "vJoy"), else `C:\Program Files\vJoy`; load `x64\vJoyInterface.dll` with `NativeLibrary.Load` and bind `vJoyEnabled`, `GetvJoyVersion`, `GetVJDStatus`, `AcquireVJD`, `RelinquishVJD`, `SetAxis`, `GetVJDAxisExist`, `GetVJDAxisMin`, `GetVJDAxisMax` via function pointers. Axis id passed to vJoy = `VJoyTarget.HidUsage`.
- `VJoyConfigurator` runs `vJoyConfig.exe` elevated; exact CLI syntax (`<id> -f -a x y z rx ry rz sl0 sl1`) **must be verified** against the installed version first.
- **Verify kill behaviour:** with vJoy installed, feed 1.0 on vJoy 1 X, kill the process from Task Manager, read the axis in the Windows Game Controllers panel. If the value stays at 100 %, add Task 8a (watchdog: same exe started with `--watchdog <pid>`, which on parent exit acquires the devices and writes safe values from the saved profile). Record the outcome in the spec.

- [ ] **Step 1: Hardware-gated tests** (skip when `vJoyEnabled` is false): acquire device 1, set X to 0.0/0.5/1.0, read back with `GetVJDAxisMin/Max` scaling via `ToVJoy`; relinquish.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** → PASS or SKIP (no vJoy).
- [ ] **Step 5: Kill-behaviour check** (above) and note result.
- [ ] **Step 6: Commit** `feat(windows): add vJoy output and configurator`

---

### Task 9: HidHide integration

**Files:**
- Create: `src/SimPedals.Windows/HidHide/HidHideCli.cs`
- Test: `tests/SimPedals.Windows.Tests/HidHideCliTests.cs`

**Interfaces:**
- Consumes: `IDeviceHider`, `HideResult`, `Elevation.RunElevatedAsync`
- Produces: `public sealed class HidHideCli : IDeviceHider { static HidHideCli? TryCreate(); string BuildApplyArguments(IReadOnlyCollection<string> currentlyHidden, IReadOnlyCollection<string> desired, string appPath); }`

Decisions:
- Find `HidHideCLI.exe` via the HidHide uninstall registry entry / install dir. **Verify** CLI flags against the installed version (`--app-reg`, `--dev-hide`, `--dev-unhide`, `--dev-list`, `--cloak-on`) and whether listing works without admin.
- One elevated CLI invocation per Save: register the SimPedals exe path (`--app-reg`), hide added devices, unhide removed devices, ensure cloaking on. Only touch devices SimPedals itself hid (track them in `GlobalSettings`, add `ImmutableList<string> HiddenByUs` with this task) so user-made HidHide entries are preserved.
- `UnhideAll` unhides only `HiddenByUs`.

- [ ] **Step 1: Failing tests** for `BuildApplyArguments` (pure): adds `--dev-hide` for new, `--dev-unhide` for removed, always `--app-reg "<path>"` and `--cloak-on`, quotes paths with `&`.
- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS.
- [ ] **Step 5: Manual check** with HidHide installed: enable "Use in games" on the Fanatec, Save, confirm the pedals disappear from `joy.cpl` but SimPedals still reads them; Unhide all brings them back.
- [ ] **Step 6: Commit** `feat(windows): add HidHide integration`

---

### Task 10: Pinned dependency installer

**Files:**
- Create: `src/SimPedals.Windows/Dependencies/DependencyManifest.cs`, `Dependencies/DependencyInstaller.cs`
- Test: `tests/SimPedals.Windows.Tests/DependencyInstallerTests.cs`

**Interfaces:**
- Produces: `public sealed record PinnedInstaller(string Name, Uri Url, string Sha256, Version MinimumVersion, string ManualPage);`, `public static class DependencyManifest { PinnedInstaller VJoy; PinnedInstaller HidHide; }`, `public sealed class DependencyInstaller { DependencyInstaller(HttpClient http, string downloadDir); Task<InstallOutcome> InstallAsync(PinnedInstaller p, IProgress<double>? progress, CancellationToken ct); static bool IsAcceptable(Version? installed, PinnedInstaller p); }`, `public enum InstallOutcome { Installed, HashMismatch, DownloadFailed, Declined, InstallerFailed, RebootRequired }`

Decisions:
- Pick exact versions at implementation time from the official repos (vJoy: BrunnerInnovation fork, signed Win10/11 build; HidHide: nefarius/HidHide), record URL + SHA-256 in `DependencyManifest` with a comment of the release page. Download to `%TEMP%\SimPedals\<random>\`. Verify hash **before** execution; delete on mismatch. Run elevated with normal UI. Exit code 3010 → `RebootRequired`.

- [ ] **Step 1: Failing tests** with a fake `HttpMessageHandler`: hash mismatch → `HashMismatch` and file deleted; correct hash → installer path handed to a fake runner; `IsAcceptable(null)` false, `IsAcceptable(min)` true, below min false.
- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS.
- [ ] **Step 5: Commit** `feat(windows): add pinned vJoy/HidHide installer`

---

### Task 11: App shell — composition, tray, top bar, profiles, save

**Files:**
- Create: `src/SimPedals.App/SimPedals.App.csproj` (WPF, `UseWindowsForms` for NotifyIcon, package `CommunityToolkit.Mvvm`), `App.xaml(.cs)`, `Tray/TrayIcon.cs`, `Resources/Strings.resx`, `ViewModels/MainViewModel.cs`, `Views/MainWindow.xaml`
- Test: `tests/SimPedals.App.Tests/MainViewModelTests.cs`

**Interfaces:**
- Consumes: `ConfigurationSession`, `ProfileManager`, `OutputEngine`, `IHidInput`, `VJoyOutput`, `HidHideCli`, `IDialogService` (defined here: `ConfirmUnsaved() → UnsavedChoice {Save, Discard, Cancel}`, `PromptText(title, initial) → string?`, `ConfirmDelete(name) → bool`)
- Produces: `MainViewModel { ObservableCollection<ProfileItemViewModel> Profiles; ProfileItemViewModel ActiveProfile; bool IsDirty; IRelayCommand SaveCommand; IRelayCommand NewProfileCommand; IRelayCommand<ProfileItemViewModel> RenameCommand, DuplicateCommand, SetDefaultCommand, DeleteCommand, SwitchCommand; DependencyStatus VJoyStatus, HidHideStatus; DashboardViewModel Dashboard; }`

Decisions:
- Single instance (named mutex). Global `DispatcherUnhandledException` + `AppDomain.UnhandledException` → `OutputEngine.Shutdown()` then log to `<settings>\logs\crash-<ts>.txt`.
- Window close → minimize to tray; tray menu: Open, profile list (switch), Exit. Exit with unsaved changes → `ConfirmUnsaved`.
- Top bar exactly per mockup v5: `SimPedals` · `Profile: <name> ★ ▾` · `💾 Save` · `● unsaved changes` (visible only when dirty) · right: `⚙ Devices` · `vJoy ✔/✖` · `HidHide ✔/✖`.
- Profile menu: list of profiles (★ on default), each with submenu `Rename…`, `Duplicate`, `Set as default ★`, `Delete…`; separator; `New profile…`.

- [ ] **Step 1: Failing VM tests** (fake dialog service): Save clears dirty; switching while dirty asks, Cancel keeps profile, Discard switches; Delete asks; Rename with empty result does nothing; SetDefault moves ★.
- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS.
- [ ] **Step 5: Manual run** `dotnet run --project src/SimPedals.App`: window opens, tray icon present, profile menu works, closing hides to tray.
- [ ] **Step 6: Commit** `feat(app): add shell, tray, profiles and save`

---

### Task 12: Dashboard

**Files:**
- Create: `ViewModels/DashboardViewModel.cs`, `DeviceBoxViewModel.cs`, `AxisBarViewModel.cs`, `Views/DashboardView.xaml`
- Test: `tests/SimPedals.App.Tests/DashboardViewModelTests.cs`

**Interfaces:**
- Consumes: `IHidInput`, `ConfigurationSession`
- Produces: `DashboardViewModel { ObservableCollection<DeviceBoxViewModel> Boxes; AxisBarViewModel? SelectedAxis; }`, `DeviceBoxViewModel { string Title; ObservableCollection<AxisBarViewModel> Axes; }` (one box per ungrouped device or per group), `AxisBarViewModel { string DeviceKey, AxisKey; string Name; string VJoyLabel; double Percent; bool IsMoving; bool IsHidden; IRelayCommand RenameCommand, ToggleHiddenCommand; }`

Decisions:
- UI refresh at 60 Hz via `DispatcherTimer` reading `IHidInput.GetRaw` (not per sample). `Percent` = preview output (working tuning). `IsMoving` = raw changed by > 1 % of logical range within the last 300 ms.
- Boxes in a `WrapPanel`-like row with **equal heights** (`Grid` with shared size group / `UniformGrid` rows, stretch); axis name area fixed to two lines.
- Rename = inline edit on ✎ click; renames go to `WorkingGlobal` (dirty).
- Hidden axes are shown dimmed with 👁 only in the Devices window; dashboard omits them.

- [ ] **Step 1: Failing VM tests**: grouped devices land in one box; hidden axis omitted; rename marks dirty; `IsMoving` true right after change and false after 300 ms (inject clock).
- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS.
- [ ] **Step 5: Manual check** with the Fanatec: three bars, brake glows when pressed, equal box heights with a second device connected (any gamepad).
- [ ] **Step 6: Commit** `feat(app): add pedal dashboard`

---

### Task 13: Axis editor and curve control

**Files:**
- Create: `ViewModels/AxisEditorViewModel.cs`, `Views/AxisEditorView.xaml`, `Controls/CurveEditor.cs`
- Test: `tests/SimPedals.App.Tests/AxisEditorViewModelTests.cs`

**Interfaces:**
- Consumes: `ConfigurationSession`, `OutputEngine.PreviewOutput`, `ResponseCurve` mutators, `VJoyAssigner` (for target list)
- Produces: `AxisEditorViewModel { string Header; int RawNow; int RawMin; int RawMax; double OutputNowPercent; ResponseCurve Curve; double LiveX, LiveY; IReadOnlyList<VJoyTarget?> TargetChoices; VJoyTarget? Target; IRelayCommand SetMinCommand, SetMaxCommand; IRelayCommand<string> ApplyPresetCommand; }`; `CurveEditor : FrameworkElement { DependencyProperty Curve (TwoWay), LiveX, LiveY }`

Decisions:
- Header: `<Axis name> — <Device name> / <axis> → output vJoy <n> · <axis> ▾` (dropdown; "—" when the device is not used in games).
- Range panel rows: `Raw now`, `Raw min` [number box] [Set min], `Raw max` [number box] [Set max], `Output now`. Number boxes accept integers within the axis logical range (signed allowed); invalid input reverts. Set min/max copy `RawNow` into the field.
- CurveEditor: grid 4×4, dashed diagonal reference, curve 2.5 px, points draggable (hit radius 8 px), double-click on empty area adds a point, double-click on a point removes it (not endpoints), live point drawn as ring at (`LiveX`, `LiveY`) with a vertical dotted line. Below: the fixed hint line and four preset buttons.
- Every edit updates `WorkingProfile` (dirty); output in games changes only after Save.

- [ ] **Step 1: Failing VM tests**: Set min copies RawNow and marks dirty; typing min > max is allowed (inversion) and preview reflects it; preset replaces curve; target change to an occupied vJoy axis swaps the two axes' targets.
- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS.
- [ ] **Step 5: Manual check**: drag points on the brake, preview moves, vJoy (joy.cpl on vJoy Device) unchanged until Save, changes after Save.
- [ ] **Step 6: Commit** `feat(app): add axis editor with curve control`

---

### Task 14: Devices window and dependency setup

**Files:**
- Create: `ViewModels/DevicesViewModel.cs`, `Views/DevicesWindow.xaml`
- Test: `tests/SimPedals.App.Tests/DevicesViewModelTests.cs`

**Interfaces:**
- Consumes: `IHidInput`, `ConfigurationSession`, `HidHideCli`, `DependencyInstaller`, `VJoyConfigurator`, `DeviceReport`
- Produces: `DevicesViewModel { ObservableCollection<DeviceRowViewModel> Devices; ObservableCollection<DeviceGroup> Groups; IRelayCommand UnhideAllCommand; IAsyncRelayCommand InstallVJoyCommand, InstallHidHideCommand, ConfigureVJoyCommand; }`, `DeviceRowViewModel { string Name; string Identity; bool UseInGames; Guid? GroupId; ObservableCollection<AxisRowViewModel> Axes; IRelayCommand ExportReportCommand; }`

Decisions:
- Row shows name ✎, product name, VID/PID, serial or "USB port <location>", `Use in games via SimPedals` toggle, group combo (with "New group…"), axes with 👁 hide toggles.
- Dependencies section: status + `Install` button per dependency (disabled when acceptable version present) + "Download manually" link (`ManualPage`). After vJoy install or when `RequiredVJoyDevices`/axes are missing, `Configure vJoy` runs `VJoyConfigurator.EnsureAxesAsync(1, all 8 axes)`.
- `Export device report` → SaveFileDialog, `DeviceReport.ToJson`.
- After a Save that returns `HideResult.Declined/Failed`, show a non-modal banner in the main window: "Devices were not hidden (administrator permission was declined)."

- [ ] **Step 1: Failing VM tests**: toggling UseInGames marks dirty; new group created and assigned; UnhideAll calls hider; install buttons disabled when acceptable.
- [ ] **Step 2–4:** Run → FAIL, implement, run → PASS.
- [ ] **Step 5: Manual end-to-end** on a clean VM or the dev machine: install vJoy + HidHide from the app, configure vJoy, enable Fanatec, Save (UAC once), verify in a game or `joy.cpl` that only "vJoy Device" is visible and reflects the curve.
- [ ] **Step 6: Commit** `feat(app): add devices window and dependency setup`

---

### Task 15: Packaging, CI, docs

**Files:**
- Create: `.github/workflows/ci.yml`, `.github/workflows/release.yml`, `README.md`, `LICENSE`, `src/SimPedals.App/Properties/PublishProfiles/win-x64.pubxml`

Decisions:
- Publish: `dotnet publish src/SimPedals.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true`.
- `ci.yml`: on push/PR, `windows-latest`, `dotnet test` (hardware tests skip), publish artifact.
- `release.yml`: on tag `v*`, publish, zip `SimPedals-<version>-win-x64.zip`, create GitHub Release with SHA-256 in the notes.
- README: what it is, requirements (vJoy, HidHide — installable from the app), quick start, profiles, **how to unhide devices without SimPedals** (HidHide Configuration Client → uncheck devices), troubleshooting, building from source, MIT license.

- [ ] **Step 1:** Add workflows, README, LICENSE (MIT, copyright holder: repository owner).
- [ ] **Step 2: Verify** local publish produces one `SimPedals.exe`; run it from a fresh folder → creates `Settings\` next to it.
- [ ] **Step 3: Commit** `build: add CI, release workflow and README`
