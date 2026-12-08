# Security policy

SimPedals runs without administrator rights, but it starts a few elevated operations after a UAC prompt: installing pinned vJoy and HidHide releases (verified by size and SHA-256 before they run), running `vJoyConfig`, and running `HidHideCLI`.

## Reporting a vulnerability

Please do not open a public issue. Report it privately through [GitHub security advisories](https://github.com/PatRusi98/SimPedals/security/advisories/new) instead, with steps to reproduce if possible. You should get an answer within a week.

## Supported versions

Only the latest release receives fixes.
