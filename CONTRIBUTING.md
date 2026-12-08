# Contributing to SimPedals

Thanks for helping. Bug reports from real pedal setups are the most valuable contribution, especially for DIY boards and brands that have not been tested yet.

## Reporting bugs and hardware

- Open an issue with the **Bug report** template.
- Attach a device report: in SimPedals open **Devices** → **Export device report**. It contains the device identity and HID capabilities, which is usually what is needed to understand an unusual device.
- Say which game (if any) is involved and whether it reads controllers through DirectInput, XInput or WinMM, if you know.

## Development setup

- Windows 10/11 x64 and the .NET 10 SDK (the exact version is pinned in `global.json`).
- vJoy and HidHide are only needed to try the full pipeline; the build and the tests do not need them.

```
dotnet build SimPedals.slnx
dotnet test --solution SimPedals.slnx
```

Tests that need hardware (a connected Fanatec device, an installed vJoy) skip themselves when it is not present.

## Project layout

| Project | Contents |
|---|---|
| `src/SimPedals.Core` | Pure logic: settings model and storage, axis transform and response curves, vJoy assignment, the output engine. No Windows APIs. |
| `src/SimPedals.Windows` | Windows integration: HID input (hid.dll/SetupAPI), vJoy output and configuration, HidHide CLI, the vJoy watchdog, dependency installers. |
| `src/SimPedals.App` | WPF UI (MVVM with CommunityToolkit.Mvvm), tray icon, app lifetime. |
| `tests/*` | xUnit v3 tests for each project. |

The design and the decisions behind it are in [`docs/superpowers/specs`](docs/superpowers/specs) and [`docs/superpowers/plans`](docs/superpowers/plans) (see the rulings file for decisions made during implementation).

## Pull requests

- Keep a pull request to one change, and describe what it fixes and how you tested it.
- Add or update tests for logic changes; `dotnet test --solution SimPedals.slnx` must pass (warnings are errors).
- Follow the style of the surrounding code. Code, comments and commit messages are in English.
- User-visible text goes into `src/SimPedals.App/Resources/Strings.resx`.

By contributing you agree that your contribution is licensed under the [MIT License](LICENSE).
