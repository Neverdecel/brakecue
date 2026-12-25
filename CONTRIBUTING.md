# Contributing to BrakeCue

Bug reports, recordings, support for more sims and pedals, and pull requests are all welcome. BrakeCue is a hobby project maintained by [@Neverdecel](https://github.com/Neverdecel), so a reply can take a few days.

## Reporting a cue that felt wrong

The most useful thing you can attach is the recording of that session, a folder in `SimHub\PluginsData\Common\BrakeCue\Recordings\`. It holds pedal, speed, deceleration and ABS per tick, and no name or sim account. Say which corner or lap felt wrong and what you expected to feel.

## Working on the code

- `src/BrakeCue.Core` and its tests need only the .NET 8 SDK and run on any OS: `dotnet test tests/BrakeCue.Core.Tests`. CI runs these.
- The plugin and the installer build on Windows with SimHub installed, or on Linux with `tools/build-release.sh`. See [Building](docs/building.md). On Windows, building the plugin copies it into SimHub unless you pass `-p:DeployToSimHub=false`. Trying it out needs Windows with SimHub.
- CI cannot build the plugin, because SimHub's assemblies are not redistributable. Say in the pull request that you built it, and in which sim you tried it.

## Pull requests

- Open an issue first for anything that changes how the cue feels, so the idea can be discussed before you write it.
- Back a changed threshold or default with driving, not only with a synthetic test: replay a recording before and after with `tools/BrakeCue.Replay` and put both outputs in the pull request.
- Add a test for changes to the engine.
- A new sim is one `ISimTelemetry` adapter in `src/BrakeCue.Plugin`. A new haptic device for the *Status* check (which only reads) goes into `HapticDeviceType.Known` in `src/BrakeCue.Core/DeviceSetup.cs`.

Contributions are released under the project's [MIT license](LICENSE).
