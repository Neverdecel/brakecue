# Release v0.2.0

Draft notes and steps. Nothing here has been published. Building needs Windows with SimHub, and tagging, uploading and publishing are for the maintainer only.

## Release notes

Copy everything between the two lines into the GitHub release, and replace `<SHA-256>` with the hash of the file you upload.

---

**BrakeCue 0.2.0 is the first packaged release.** It is an early version of a free SimHub plugin that tells you through the brake pedal how close you are to the grip limit.

**What you feel**

- Pulses that speed up: you are getting close to the limit.
- A steady buzz: you are at the limit, hold it.
- A double pulse while releasing: too much pedal for this speed, ease off.
- A low thump: past the limit, from a lockup or ABS that keeps working.

**What is in it**

- Support for iRacing, RaceRoom, Forza Motorsport (2023) and Assetto Corsa EVO.
- An installer that sets up the brake effect on Simagic haptic pedals and can repair or undo it. Bass shakers need [one effect set up by hand](https://github.com/Neverdecel/brakecue/blob/v0.2.0/docs/haptic-setup.md).
- A braking limit that is learned afresh every session.
- An optional brake-point coach, off by default.

**Known limits**

- Developed and driven on one rig with Simagic pedals. Other pedals, shakers and cars need more testing.
- Not shown to make you faster. The A/B test so far is three sessions by one driver, and only one of them had enough clean laps to compare corner times. The 95 % interval, -0.12 to +0.03 s, includes no effect at all. [Details](https://github.com/Neverdecel/brakecue/blob/v0.2.0/docs/benefit.md).
- Forza Motorsport reports no ABS and no lap distance. Every car there is treated as having no ABS, and the coach does nothing.
- Telemetry is off. No server is deployed, so this version sends nothing.

**Install**

1. Download `BrakeCueSetup-0.2.0.exe` below.
2. Check it in PowerShell with `Get-FileHash .\BrakeCueSetup-0.2.0.exe -Algorithm SHA256`. The result should be:

   ```
   <SHA-256>
   ```

3. Run it. You don't need admin rights. The installer is not code-signed, so Windows SmartScreen may warn: *More info → Run anyway*.
4. When SimHub asks whether to enable BrakeCue, say yes. Then open *BrakeCue* in its left menu and press the test buttons.

If a cue felt wrong, please [open an issue](https://github.com/Neverdecel/brakecue/issues/new/choose) and attach that session's recording.

---

## Release steps

Run these on Windows, in PowerShell, in the repository folder. You need SimHub and the .NET 8 SDK.

### 1. Prepare the commit

In `CHANGELOG.md`, replace "not released yet" with the release date, and move the *Unreleased* entries under 0.2.0 if they ship with it. Commit and push, then wait for CI to pass. The tag must point at the commit you build, so check that nothing is left uncommitted:

```powershell
git status --short
git rev-parse HEAD
```

### 2. Build

```powershell
powershell -File tools\Build-Release.ps1
```

This runs the core tests, builds `dist\BrakeCueSetup-0.2.0.exe` and prints its SHA-256. If SimHub is not in its default folder, add `-SimHubDir "D:\path\to\SimHub"`. If Windows refuses to run scripts, use `powershell -ExecutionPolicy Bypass -File tools\Build-Release.ps1`.

### 3. Verify

Both commands should give the hash the build printed:

```powershell
Get-FileHash dist\BrakeCueSetup-0.2.0.exe -Algorithm SHA256
certutil -hashfile dist\BrakeCueSetup-0.2.0.exe SHA256
```

Put that hash in the release notes. A new build can have a different hash, so if you build again, update the notes.

Then try that exact file on your rig:

- [ ] It installs, and *Status* says *Ready*
- [ ] The three test buttons play the right signals
- [ ] The cue works in at least one sim. Note which one.
- [ ] *Repair* works
- [ ] *Uninstall* puts the other brake effects back

### 4. Tag

```powershell
git tag -a v0.2.0 -m "BrakeCue 0.2.0"
git push origin v0.2.0
```

### 5. Publish

1. On GitHub, open **Releases → Draft a new release** and choose the tag `v0.2.0`.
2. Use the title `BrakeCue 0.2.0` and paste the release notes with the hash filled in.
3. Attach `dist\BrakeCueSetup-0.2.0.exe`.
4. Tick **Set as a pre-release** if you want GitHub to mark it as early. It then does not count as the latest release.
5. Choose **Publish release**.

### 6. Check

Download the installer from the release page and run `Get-FileHash` on it. It should match the notes.
