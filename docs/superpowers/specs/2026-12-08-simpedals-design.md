# SimPedals — design

Status: draft for approval (builder check done, owner answers incorporated) · Date: 2026-12-08

## 1. Intent and why

Logitech's **DIView** (2005, WingMan software) is the tool sim-racers reach for to look at
raw pedal values. Reverse engineering confirmed what it does: it reads DirectInput devices
twice (cooked + `DIPROPCALIBRATIONMODE_RAW`), shows axes, and sets
`DIPROP_DEADZONE` / `DIPROP_SATURATION` / `DIPROP_CALIBRATION`. Deadzone and saturation only
apply inside DIView itself; games never see them. It has no response curves and no way to
tell identical devices apart.

**SimPedals** is "a better DIView": a portable Windows app that makes pedals **fully tunable
in games** — raw min/max and a response curve per axis — and lets users name devices and
axes themselves. It is published on GitHub for the **DIY sim-racing community**, where
every pedal is often its own board (e.g. three Arduino Pro Micros with the same VID/PID), so
"which one is which?" is a real problem.

## 2. Goals

- Detect every HID game controller that reports axes (pedals first, but not limited to them).
- Show all detected axes live on one dashboard.
- Per axis: raw min, raw max, response curve. Result reaches games via a virtual controller.
- User-defined names for devices and axes; identical DIY boards stay distinguishable.
- Manual profiles.
- Portable: a single exe plus a settings folder next to it.

## 3. Non-goals

- No history / time-series graph.
- No deadzone fields (raw min/max cover it), no smoothing, no saturation, no invert checkbox.
- No "add axis" / virtual axes / axis combining. Only axes the hardware reports.
- No predefined game profiles (iRacing, ACC, …), no game detection, no auto profile switching.
- No force feedback, no buttons/POV remapping (axes only).
- No firmware writing to devices.
- No own kernel driver.

## 4. Anti-goals (failure even if it "works")

- A stuck output: if the app crashes, a device unplugs, or the app exits, a game must never
  keep seeing e.g. 100 % throttle.
- Physical devices left hidden by HidHide with no obvious way to get them back.
- Running downloaded installers that were not verified.
- UI clutter: no explanatory helper texts in the UI (the user explicitly rejected them),
  except the short hint line under the curve editor.

## 5. Constraints

- Windows 10/11 x64.
- Stack: C# / .NET 10 (LTS), WPF (owner's primary stack). *(my call: .NET 8 support ended
  in November 2026; .NET 10 SDK is installed on the dev machine.)*
- Distribution: GitHub Releases, self-contained single-file exe (~60–80 MB), built by GitHub
  Actions. Unsigned initially (SmartScreen warning accepted; free OSS signing such as
  SignPath Foundation is a possible later step).
- License: MIT. vJoy and HidHide are **not bundled**.
- UI and docs in English; UI strings kept in resources so they can be translated later.
- App runs **without admin**. UAC elevation only for: installing vJoy/HidHide, configuring
  vJoy devices, and changing which devices HidHide hides (see 7.8).
- The app must be running while gaming (it feeds vJoy). It lives in the system tray.

## 6. Approaches considered

| Approach | Trade-off | Verdict |
|---|---|---|
| **vJoy + HidHide** | Proven virtual joystick (8 high-res axes × 16 devices), signed builds exist; needs a one-time driver install; game sees "vJoy Device" | **Chosen** |
| Own virtual HID driver | Custom device name in games; needs EV cert + Microsoft attestation signing and months of driver work | Rejected: cost |
| ViGEmBus (Xbox 360 emulation) | Project is end-of-life (archived 2023); Xbox triggers are 8-bit (256 steps) | Rejected |
| DirectInput properties only (like DIView) | Fully portable, no driver; only min/max calibration can reach games, no curves | Rejected: defeats the purpose |

## 7. Decisions

### 7.1 Data flow

```
physical HID device ──(hid.dll, shared read)──► raw value
   ──► normalize with raw min/max ──► response curve ──► vJoy axis ──► game
```

- Input is read **directly via HID** (`hid.dll` / SetupAPI P/Invoke), not DirectInput, so
  values are the true raw report values with the logical range from the HID descriptor.
- Reading must work while games or other apps also have the device open (shared access).
- Normalization: `t = (raw - min) / (max - min)`, clamped to [0, 1]. If **min > max** the
  axis is inverted automatically (no invert checkbox).
- Curve maps `t` → output in [0, 1]; output is scaled to the vJoy axis range.

### 7.2 Device identity and naming

- Identity key: VID + PID + HID serial number if present; otherwise VID + PID + **USB port
  location path**. Consequence (accepted): a serial-less board moved to another USB port is
  seen as a new device.
- Users can set a custom name for every **device** and every **axis**. Names live only in
  SimPedals (games see vJoy).
- Unused axes (e.g. the Fanatec's 4th axis `R`) can be **hidden** from the dashboard.
- Optional user-named **groups**: several devices shown in one box (e.g. three DIY boards as
  "DIY Pedals").
- "Which one is which?": any axis that is currently moving gets an **orange glow** on its bar.

### 7.3 vJoy output mapping

- Every device has a switch **"Use in games via SimPedals"**, **off** for newly detected
  devices. Devices with the switch off are only displayed (and tunable as a preview); they
  are never fed to vJoy and never hidden. Reason: only axes are forwarded, so a wheel or a
  handbrake with buttons would lose its buttons/FFB in games if it were taken over silently.
- When the switch is turned on, each visible axis of that device is **auto-assigned**: to the
  same vJoy axis on device 1 when it has one and that axis is free (a clutch on Z stays on Z;
  WinMM does not expose every vJoy axis), otherwise to the next free vJoy axis (vJoy device 1
  first, 8 axes per device, then device 2 …). *(amended by ruling R39)*
- The user can change the target per axis in the editor header ("output vJoy 1 · Y ▾").
- So three separate DIY boards can appear in the game as one vJoy device with X/Y/Z.

### 7.4 Editor (per selected axis)

- **Response curve** with draggable points; double-click adds/removes a point; presets:
  Linear, Progressive, Degressive, S-curve. Shows the live point (current input → output).
  Hint line under the graph: "Drag points · double-click to add/remove · presets: …".
- **Range**: `Raw now` (read-only), `Raw min` and `Raw max` (editable numbers), each with a
  **Set min** / **Set max** button that copies the current raw value into the field.
  `Output now` (read-only).
- Nothing else in the editor (no deadzones, no Learn range, no Reset axis).

### 7.5 Saving and applying

- Explicit **💾 Save** button in the top bar; "● unsaved changes" indicator while dirty.
- **Changes reach the game only after Save.** Until then the editor shows a *preview*
  (curve point and `Output now` use the unsaved values) while vJoy keeps using the saved
  configuration.
- Switching profile or exiting with unsaved changes asks: Save / Discard / Cancel.

### 7.6 Profiles

- Ships with one profile named **Default**. No predefined game profiles.
- Profile ▾ menu: list of profiles; each profile has a submenu **Rename…, Duplicate,
  Set as default ★, Delete…**; below a separator a single **New profile…** item.
- Switching is manual. The default (★) profile loads at startup.
- A profile contains per-axis settings (min, max, curve, vJoy target). Device/axis names,
  hidden flags and groups are **global**, not per profile (my call: names describe hardware,
  not a tuning).

### 7.7 Settings storage

- `Settings\` folder next to the exe, JSON files (one per profile + one global file).
- If the exe folder is not writable (e.g. Program Files), fall back to
  `%LOCALAPPDATA%\SimPedals\` and say so once.

### 7.8 vJoy and HidHide: detection, install, configuration

- Detection: vJoy via its library (`vJoyEnabled`, `GetvJoyVersion`); HidHide via its
  service / control device. Exact mechanisms to be verified during implementation.
- **Pinned versions**: the app contains fixed download URLs and **SHA-256 hashes** of one
  specific vJoy installer (BrunnerInnovation fork, signed Win10/11 build) and one HidHide
  installer. Download over HTTPS, verify hash, refuse on mismatch, then run the installer
  elevated (UAC) **with its normal UI** (not silent). Announce reboot if needed.
- An already installed version is accepted if it is ≥ a minimum version.
- A plain "download manually" link is always shown as a fallback.
- vJoy device configuration (enable the axes needed on device N) is done by the app via
  `vJoyConfig` (elevated).
- HidHide: the app adds itself to the HidHide allow-list and hides physical devices whose
  **"Use in games"** switch is on. Turning the switch off (and saving) unhides that device.
  An **Unhide all** button is always available (in the Devices window).
- Hiding **persists while SimPedals is not running** (HidHide's own persistent config). The
  app does not hide/unhide on start or exit. Consequence (accepted): with SimPedals closed,
  those pedals do not work in games. The README explains recovery without SimPedals
  (HidHide's own configuration client) for users who delete the portable folder.
- HidHide changes most likely need admin (to verify). If so, a UAC prompt appears **only on a
  Save that changes the set of hidden devices** (in practice: when a device's "Use in games"
  switch changes) and on Unhide all — never on normal start/exit. No helper service, and the
  app is not run elevated.

### 7.9 Safety

- **Safe value** of an axis = its output for a fully released input (normalized `t = 0`
  through the saved curve). SimPedals targets pedal-like (0 → 100 %) axes; centred axes
  (steering, joysticks) are not a design target. *(my call)*
- On exit and on crash (unhandled exception handler): set **all** fed vJoy axes to their safe
  value and relinquish them.
- On disconnect of one device: set **only that device's** vJoy axes to their safe value; the
  other pedals keep working.
- Hard kill / hang: v1 is best-effort in-process. The builder must verify what vJoy does when
  the feeding process dies. If it keeps the last value, add a watchdog (same exe started in a
  watchdog mode) that zeroes the axes. *(my call)*
- Hot-plug: devices may connect/disconnect at any time; reconnecting a known device restores
  its **saved** mapping by identity key.

### 7.9a vJoy device configuration *(my call)*

- One-time setup (one UAC prompt): enable all 8 axes on vJoy device 1.
- Additional vJoy devices are configured only when more than 8 axes are mapped, with a UAC
  prompt and a warning that a running game may lose its bindings.

### 7.9b What "Save" covers *(my call)*

- Everything goes through Save: per-axis tuning, vJoy targets, device/axis names, groups,
  hidden axes, the "Use in games" switch and the resulting auto-assignment. A newly plugged
  device starts with the switch off, so it is shown but neither fed to vJoy nor hidden.

### 7.10 UI layout (approved mockup v5)

Main window:
- **Top bar**: app name · `Profile: <name> ★ ▾` · `💾 Save` · `● unsaved changes` ·
  right side: `⚙ Devices` · `vJoy ✔` · `HidHide ✔` status.
- **Dashboard**: one box per device (or per group), **all boxes the same height**; inside,
  one vertical live bar per visible axis with name ✎, vJoy axis letter and percentage.
  Selected axis is outlined; moving axes glow orange.
- **Editor** below the dashboard for the selected axis: curve on the left, Range panel on the
  right (see 7.4).
- **Devices window** (`⚙ Devices`): list of devices with identity info, the
  **"Use in games via SimPedals"** switch, rename, group assignment, hide axes, Unhide all, **Export device report** (writes a text/JSON dump of the
  device's identity, HID caps and value caps for bug reports).
- Tray icon: open window, active profile, exit.

### 7.11 Testing

- The processing pipeline (normalization, inversion, curve evaluation, vJoy scaling) is a
  separate library with unit tests.
- Hardware/driver layers behind interfaces so the UI and pipeline can run against a fake
  device.

## 8. Reference hardware

FANATEC CSL Pedals LCK — VID `0EB7`, PID `6205`, standard Microsoft `HidUsb` driver,
4 axes: X = throttle, Y = brake (load cell), Z = clutch, R = unused. The brake rests at
~400–1600 (of 0–65535 via WinMM) and its rest value shifts after each press, which is
exactly what raw min handles.

## 9. Left to the builder

- Project structure, MVVM framework (or none), charting/drawing approach for the curve
  editor and bars.
- Curve interpolation method (e.g. monotone cubic vs. linear between points), as long as the
  output is monotonic and passes through the points.
- Polling vs. event-driven HID reads and the feed rate to vJoy (target ≥ 500 Hz, low latency).
- Exact JSON schema and file naming.
- Exact pinned vJoy/HidHide versions, URLs and hashes (must be verified against the official
  repositories at implementation time).
- Tray behaviour details (close-to-tray, start minimized).
- App name/branding is "SimPedals" for now (my call, from the folder name).
