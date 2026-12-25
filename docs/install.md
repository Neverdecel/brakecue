# Install

[Documentation index](index.md)

Download `BrakeCueSetup-0.2.0.exe` from the [Releases page](https://github.com/Neverdecel/brakecue/releases) and [check it](#check-the-download). If v0.2.0 is not listed there yet, there is no packaged release: build the installer yourself with `tools\Build-Release.ps1` (see [Building](building.md)).

1. Run `BrakeCueSetup-<version>.exe`. No admin rights needed. Windows SmartScreen may warn because the installer is not code-signed yet: *More info → Run anyway*.
2. It finds SimHub, offers to close it, copies the plugin, and on Simagic haptic pedals sets up the brake effect for you (see [Haptic setup](haptic-setup.md)).
3. SimHub starts again and asks whether to enable the BrakeCue plugin: say yes. Open *BrakeCue* in SimHub's left menu, check that *Status* says *Ready*, and press the test buttons.

Run the installer again to update. *Repair* re-applies the pedal setup, and *Uninstall* removes BrakeCue (also under Windows *Apps*) and gives the brake pedal back to the effects it took it from.

## Check the download

The installer is not code-signed, so Windows cannot tell you who made it. Compare its SHA-256 with the one in the release notes. In PowerShell, in the folder you downloaded it to:

```powershell
Get-FileHash .\BrakeCueSetup-0.2.0.exe -Algorithm SHA256
```

or in a command prompt:

```bat
certutil -hashfile BrakeCueSetup-0.2.0.exe SHA256
```

Upper or lower case does not matter. If the value differs, do not run the file: delete it and download it again. A match shows that you have the file that was published; it is not a replacement for a signature.
