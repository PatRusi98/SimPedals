# SimPedals

[![CI](https://github.com/PatRusi98/SimPedals/actions/workflows/ci.yml/badge.svg)](https://github.com/PatRusi98/SimPedals/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/PatRusi98/SimPedals?include_prereleases)](https://github.com/PatRusi98/SimPedals/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A portable Windows app that makes sim-racing pedals fully tunable in games. Think of it as a better DIView: it shows the raw values of every HID game controller axis live, lets you set raw min/max and a response curve per axis, lets you rename devices and axes, and tells identical DIY boards apart by the USB port they are plugged into.

SimPedals is not affiliated with Logitech or the DIView tool.

## Why

DIView-style tools show raw pedal values, but whatever you tune there never reaches the game. SimPedals applies your tuning and passes the result on through a virtual controller, so games see the pedals exactly as you configured them. It is built with the DIY sim-racing community in mind, where each pedal is often its own board (for example three Arduino Pro Micros with the same USB VID/PID) and "which one is which?" is a real question.

## How it works

```
physical pedals --HID--> SimPedals (raw min/max + response curve) --> vJoy device --> game
```

- SimPedals reads the physical devices over HID.
- Per axis it applies the raw min/max you set (min greater than max inverts the axis) and a response curve, then writes the result to a vJoy virtual controller.
- HidHide hides the physical devices from games, so a game only sees the "vJoy Device" and not the untuned pedals.
- Output reaches games only after you press Save. The editor shows a live preview of unsaved values.

## Requirements

- Windows 10 or 11, x64
- [vJoy](https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0) 2.1.9 or newer
- [HidHide](https://github.com/nefarius/HidHide/releases/tag/v1.5.230.0) 1.5 or newer

SimPedals itself needs no administrator rights. You can install vJoy and HidHide from the app's Devices window, or install them manually from their release pages. Windows asks for administrator permission (UAC) only when installing them, configuring vJoy, or changing which devices HidHide hides.

## Quick start

1. Download `SimPedals-<version>-win-x64.exe` (or the `.zip` with the same exe) from the [Releases page](https://github.com/PatRusi98/SimPedals/releases), put it in its own folder, and run it. It creates a `Settings` folder next to itself.
2. Open **Devices** and turn on **Use in games via SimPedals** for your pedals. New devices start with it off.
3. Tune raw min/max and the curve for each axis on the dashboard.
4. Press **Save**. This activates the output and hides the physical devices from games.
5. In your game, bind the pedals to **vJoy Device**.

Keep SimPedals running while you play. It lives in the system tray; closing the window keeps it running there, and **Exit** from the tray menu stops it.

## Profiles

A profile stores the tuning of all axes. Create, rename, duplicate and delete profiles and choose a default from the Profile menu in the top bar. You switch profiles manually; there is no game detection.

## Settings and portability

Settings are JSON files in a `Settings` folder next to `SimPedals.exe`. If that folder is not writable, they are stored in `%LOCALAPPDATA%\SimPedals` instead. Delete the folder to reset the app.

## Safety

- When SimPedals exits, crashes, or a device is unplugged, the affected vJoy outputs are set to a safe value (the output for a fully released pedal), so a game never keeps seeing a pedal stuck at 100 %.
- A small watchdog process resets vJoy if SimPedals is killed without a chance to clean up. It runs on its own (not as a child of SimPedals), so ending SimPedals in Task Manager, also with "End process tree", does not end it. If you end the watchdog process itself, or SimPedals is killed before it could start the watchdog, this reset does not happen.

## Updating

Replace `SimPedals.exe` with the new version in the same folder and keep the `Settings` folder; your devices, profiles and hidden devices stay as they are.

HidHide only lets programs on its allow-list see hidden devices, and it lists SimPedals by the full path of `SimPedals.exe`. If you move SimPedals to another folder (or rename the exe), open it and press **Save** once: when devices are hidden and the exe path changed, Save registers the new path with HidHide (one administrator prompt). If you decline that prompt, SimPedals asks again on the first Save after its next start. Until then SimPedals cannot read your hidden pedals.

## Unhiding devices without SimPedals

HidHide hides devices persistently, also while SimPedals is closed. If you want your physical devices back without SimPedals:

- Open the **HidHide Configuration Client**, go to the **Devices** tab, and uncheck the pedals (or turn hiding off), or
- In SimPedals, open **Devices** and press **Unhide all devices**.

## Status and tested hardware

SimPedals is an early pre-release (0.x). It has been verified end to end with a **Fanatec CSL Pedals LCK** on Windows 11 with vJoy 2.2.2.0 and HidHide 1.5.230. Other pedals that show up as standard HID game controllers should work the same way; reports about other hardware (especially DIY boards) are very welcome, see [Contributing](CONTRIBUTING.md).

Games that read controllers through the old WinMM API see at most six axes of the vJoy device. SimPedals keeps each input on its own vJoy axis when it can (X, Y and Z come first), which covers typical three-pedal sets.

## Troubleshooting

- **Windows SmartScreen warns about SimPedals.exe**: the exe is not code-signed yet. Choose "More info" and "Run anyway" if you trust the download. You can verify it against the SHA-256 shown in the release notes.
- **vJoy or HidHide shows a cross in the top bar**: open **Devices** and install or update it, or install it manually from the links above.
- **A game does not see the pedals**: make sure SimPedals is running, you pressed Save, and the game binds **vJoy Device**.
- **Bug reports**: in **Devices**, use **Export device report** and attach the JSON file. It contains the device identity and HID capabilities.

## Building from source

Requires the .NET 10 SDK (see `global.json`).

```
dotnet build SimPedals.slnx
dotnet test --solution SimPedals.slnx
dotnet publish src/SimPedals.App -p:PublishProfile=win-x64
```

The publish profile (`src/SimPedals.App/Properties/PublishProfiles/win-x64.pubxml`) produces a self-contained single-file `SimPedals.exe` in `src/SimPedals.App/bin/publish/win-x64/`.

Tests that need hardware skip themselves when no devices are present.

## Contributing

Bug reports, hardware reports and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md); security problems go through [SECURITY.md](SECURITY.md). Changes are listed in [CHANGELOG.md](CHANGELOG.md).

## Acknowledgements

SimPedals builds on [vJoy](https://github.com/BrunnerInnovation/vJoy) (Brunner Innovation) and [HidHide](https://github.com/nefarius/HidHide) (Nefarius Software Solutions); neither project is affiliated with SimPedals.

## License

[MIT](LICENSE)
