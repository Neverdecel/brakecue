# BrakeCue documentation

Perception-tuned brake haptics for SimHub. BrakeCue sends a haptic cue to the brake pedal that tells you **how close you are to the grip limit**. It is tuned for how people feel vibration rather than for realism. It learns the braking limit from telemetry, per speed band, fresh in every session, and adapts within a few corners as grip changes.

Supports **iRacing**, **RaceRoom**, **Forza Motorsport** (2023) and **Assetto Corsa EVO**. BrakeCue is a native C# SimHub plugin: it outputs SimHub properties that drive one haptic effect on your brake pedal (Simagic haptic pedals or a transducer), and it has its own settings page.

**Status: early (0.2).** It is developed and driven on one rig with Simagic pedals. Other pedals, shakers and cars need more testing, and [reports are welcome](../CONTRIBUTING.md). BrakeCue is a hobby project, not affiliated with SimHub, Simagic or any of the sims.

New here? Start with the [README](../README.md).

## Using BrakeCue

- [Install](install.md): install, update, uninstall, check the download
- [Haptic setup](haptic-setup.md): copy the ready-made brake effect into SimHub, on Simagic pedals, other pedals and shakers
- [Settings page](settings.md): what each part of the page does
- [Sim support](sim-support.md): what is read from each sim, and accelerometer calibration

## How it works

- [Design rules](design.md): why there are three signals, how ABS is treated, the brake-point coach, what is not in v1
- [How it works](how-it-works.md): signal layers, braking zones, the limit model, self-learning
- [Properties](properties.md): every SimHub property and action

## Evidence and data

- [Does it make you faster?](benefit.md): the A/B test so far and its limits
- [Recordings](recordings.md): what is recorded on your PC, and replaying it
- [Telemetry](telemetry.md): the opt-in upload, not in use yet. [TELEMETRY.md](../TELEMETRY.md) is the user-facing description.

## Development

- [Building](building.md): requirements, build commands, tests, project layout
- [Contributing](../CONTRIBUTING.md) · [Security](../SECURITY.md) · [Changelog](../CHANGELOG.md) · [License (MIT)](../LICENSE)

## For the maintainer

- [Release notes and release steps for v0.2.0](release-notes-v0.2.0.md)
- [Visuals shot list](visuals-shot-list.md) and [how the images are made](images/src/README.md)
- [Repository settings checklist](repo-settings-checklist.md)

Maintained by [@Neverdecel](https://github.com/Neverdecel).
