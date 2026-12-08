# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.1.0] - 2026-12-08

First public pre-release.

### Added

- Live dashboard of every HID game controller axis, with raw values.
- Per-axis tuning: raw min/max (typed in or captured with **Set min** / **Set max**) and an editable response curve.
- Renamable devices and axes; identical DIY boards are told apart by the USB port they are plugged into.
- Output to games through a vJoy virtual controller, with the physical devices hidden by HidHide. Changes reach games after **Save**.
- Each input keeps its own vJoy axis when it is free (a clutch on Z stays on vJoy Z).
- Profiles: create, rename, duplicate, delete and choose a default.
- Safe values on exit, crash and unplug, plus a watchdog process that resets vJoy if SimPedals is killed.
- Detection and one-click install of pinned vJoy 2.2.2.0 and HidHide 1.5.230 releases (size and SHA-256 verified).
- Portable single-file exe with a `Settings` folder next to it.

[Unreleased]: https://github.com/PatRusi98/SimPedals/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/PatRusi98/SimPedals/releases/tag/v0.1.0
