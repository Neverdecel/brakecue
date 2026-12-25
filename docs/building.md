# Building

[Documentation index](index.md)

Requirements: Windows, SimHub installed, .NET SDK 6+ (or Visual Studio 2022). The plugin targets **.NET Framework 4.8**, the same as SimHub.

```
dotnet build src/BrakeCue.Plugin -c Release
```

- SimHub's assemblies are referenced from `C:\Program Files (x86)\SimHub\`. If SimHub is installed elsewhere, pass `-p:SimHubDir="D:\path\to\SimHub\"` (keep the trailing backslash).
- After a successful build, `BrakeCue.dll` is copied into the SimHub folder. Disable this with `-p:DeployToSimHub=false`. Restart SimHub and enable the plugin when it asks.
- `powershell -File tools\Build-Release.ps1` runs the tests and builds `dist\BrakeCueSetup-<version>.exe`, the installer with the plugin embedded. The version is set in `Directory.Build.props`.
- The core logic (`src/BrakeCue.Core`) has no SimHub dependency and is compiled into the plugin DLL. Its tests run on any OS:

```
dotnet test tests/BrakeCue.Core.Tests
```

The tests drive the engine with a synthetic car model that has downforce, a saturating tyre, and ABS or lockup. They cover zone detection, gain-based closeness, ABS / lockup / hold, the layer-4 fallback, learned limits that fall with speed, the trail layer and ease-off cue, ABS while trailing off, a second press in the same stop, the dip in decel as ABS comes in, following a dry → wet → dry grip change within a few zones, one odd zone not deciding the limit, the signal rhythms and lead time, the pit and standstill safety, accelerometer calibration, outlier rejection, settings migration, and persistence.

The tests and the replay tool target .NET 8, so building and testing everything takes the .NET 8 SDK or newer with the .NET 8 runtime.

## Project layout

```
src/BrakeCue.Core/     sim-independent engine: zones, layers, limit model, learner, JSON store, device setup
src/BrakeCue.Plugin/   SimHub plugin (net48): sim adapters, properties, settings page, setup check, telemetry
src/BrakeCue.Setup/    BrakeCueSetup.exe (net48, WPF): install, repair, uninstall; embeds the plugin
telemetry/             Cloudflare Worker that receives telemetry into R2
tests/                 xunit tests with a synthetic car model and a real Simagic device file
tools/                 replay, A/B test analysis, telemetry pull, release build
ab-results/            output of the A/B tests so far
```
