# Winget manifests (prepared, not submitted)

This directory mirrors the layout of the
[winget-pkgs](https://github.com/microsoft/winget-pkgs) community repository:
`manifests/<first letter of publisher>/<publisher>/<package>/<version>/`.

## Status

Prepared for `OnlyHelion.SSDWatchdog` 0.1.0. **Nothing has been submitted.**
Per ticket #9, submission happens only after the first GitHub Release exists
(the manifest must point at a published, immutable release asset URL).

## Before submitting

1. Publish the first release (tag `v0.1.0`) and confirm the asset
   `SSDWatchdog-0.1.0-setup.exe` exists on the release page.
2. Replace `InstallerSha256` in
   `o/OnlyHelion/SSDWatchdog/0.1.0/OnlyHelion.SSDWatchdog.installer.yaml`
   with the hash from the release's `SHA256SUMS.txt`
   (or run `winget hash <file>` locally).
3. Validate: `winget validate --manifest manifests\o\OnlyHelion\SSDWatchdog\0.1.0`
4. Submit via a fork + pull request (one PR per package version), or let
   [wingetcreate](https://github.com/microsoft/winget-create) do it:
   `wingetcreate new https://github.com/OnlyHelion/ssd-watchdog/releases/download/v0.1.0/SSDWatchdog-0.1.0-setup.exe`

Notes:

- `InstallerType: inno` makes winget set the silent/unattended switches itself
  (Inno Setup supports `/SILENT` / `/VERYSILENT`).
- `PackageName` ("SSD Watchdog") and `Publisher` ("OnlyHelion") match the
  Add/Remove Programs entries written by `installer/ssd-watchdog.iss`, which
  winget uses for upgrade correlation.
- The installer is per-user (`PrivilegesRequired=lowest`), so no elevation is
  needed to install or run - matching the app's design.