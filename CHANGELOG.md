# Changelog

Notable changes to BrakeCue. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

## [0.2.0] - 2026-12-25

The first version meant for a packaged release. Nothing was released before it, so this lists what it contains.

### Added

- Brake haptics as a SimHub plugin, with three signals told apart by rhythm: approach pulses that speed up into a steady buzz, an ease-off double pulse, and an over-limit thump.
- A limit model per car and speed band that learns from scratch every session, with a car-wide grip factor that follows changing grip.
- Support for iRacing, RaceRoom, Forza Motorsport (2023) and Assetto Corsa EVO. The accelerometer channels of the last three are calibrated against ground speed before use.
- `BrakeCueSetup.exe`: installs, updates and uninstalls the plugin. It does not change pedal settings: you add one ready-made brake effect in SimHub, with a [step-by-step guide](docs/haptic-setup.md).
- A settings page with a read-only check of the brake effect on Simagic haptic pedals, a ready-made brake effect to copy, test buttons and a live view. Everything else is under *Advanced*.
- *Copy effect* on the settings page: puts the complete brake effect on the clipboard for SimHub's *Paste effect*, so there are no formulas to type. For Simagic haptic pedals it plays on the brake only. The formulas are still there to add the effect by hand.
- A single strength and frequency pair (`HapticLevel`, `HapticFrequency`), so one SimHub effect plays every signal.
- Brake-point coach, a training mode that is off by default: a tap where to brake for the next corner.
- A recording of every braking zone, kept on your PC, and `tools/BrakeCue.Replay` to run a recording through the current engine.
- A/B test mode that switches the cue on and off in random blocks of laps, with analysis scripts and the results so far. They show no clear benefit yet.
- `FlagZone`, an action that marks a braking zone that felt wrong.
- Code for opt-in telemetry. It is off: no server is deployed, so nobody is asked for consent and nothing is sent.
- MIT license, contributing guide and bug report form.
- Changelog, security policy, pull request template, and issue forms for feature requests and questions.
- Documentation pages under `docs/`, split from the README.
- Images for the README and a social preview, rendered from the plugin's code. Their sources are in `docs/images/src/`.
- `tools/build-release.sh` builds the release installer on Linux.

### Changed

These changed during development, before any release:

- The installer no longer sets up the pedals, and *Repair* is gone. Uninstalling still undoes the setup an older development build made.
- Learning is per session. Earlier sessions are kept on disk as a record and are not loaded back.
- Pulses start at closeness 0.75 instead of 0.5, and each signal plays for at least 0.25 s, so the rhythm can be read.
- The cue looks ahead by a reaction time of 0.2 s, capped at +0.15 closeness.
- A touch of ABS plays the steady buzz. Only ABS that keeps working for more than 0.5 s thumps.
- ABS while trailing off the brake is treated as the corner taking the grip, not as too much pedal in a straight line.
- A second press within 0.75 s counts as the same stop.
- The README is now a short guide for sim racers. The technical text moved to `docs/`.
- The A/B test page now says that the pooled corner-time figure rests on one of the three sessions.

### Fixed

- Stopping with the brake held no longer reads as a lockup. The cue is silent at low speed and in the pit lane.
- ABS at a nearly released pedal no longer teaches a false limit.
- Bumps and kerbs no longer read as lockups, and single-tick ABS blips no longer thump.
- Plugin errors no longer reach SimHub. Repeated errors mute the cue until the next session.

[Unreleased]: https://github.com/Neverdecel/brakecue/commits/main
[0.2.0]: https://github.com/Neverdecel/brakecue/releases
