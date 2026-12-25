# Install

[Documentation index](index.md)

Download `BrakeCueSetup-0.2.0.exe` from the [Releases page](https://github.com/Neverdecel/brakecue/releases) and [check it](#check-the-download). If v0.2.0 is not listed there yet, there is no packaged release: build the installer yourself with `tools\Build-Release.ps1` (see [Building](building.md)).

1. Run `BrakeCueSetup-<version>.exe`. No admin rights needed. Windows SmartScreen may warn because the installer is not code-signed yet: *More info → Run anyway*.
2. It finds SimHub, offers to close it, and copies the plugin. It does not change your pedal settings.
3. SimHub starts again and asks whether to enable the BrakeCue plugin: say yes.
4. Add the brake effect: copy it on the BrakeCue page and paste it in SimHub, as described in [Haptic setup](haptic-setup.md). Until you do, you feel nothing.

SimHub has to be closed while the installer works, because it keeps the plugin file in use.

## Update

Run the newer installer. Your brake effect and your BrakeCue settings stay as they are.

## Uninstall

Run the installer and choose *Uninstall*, or use Windows *Apps*. It removes the plugin and asks whether to delete your learned data and recordings too.

The effect you added in SimHub stays, but does nothing. You can delete it, and switch back on the effects you took off the brake.

Did you use a development build from before 0.2.0 that set up the pedals itself? Then uninstalling still undoes that: it backs up SimHub's file for the pedals, removes the effect that build added and puts back what it took off the brake. An effect you made yourself stays.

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
