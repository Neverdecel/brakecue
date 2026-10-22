# BrakeCue

Perception-tuned brake haptics for SimHub. BrakeCue sends a haptic cue to the brake pedal that tells you **how close you are to the grip limit**. It is tuned for how people feel vibration rather than for realism. It learns each car's braking limit from telemetry, per speed band, and keeps tuning itself without any manual input.

v1 supports **iRacing** only. BrakeCue is a native C# SimHub plugin: it outputs SimHub properties that drive ShakeIt effects on your pedal transducer, and it has its own settings page.

## Design rules

- People notice **change**, not steady levels, so the cue stays silent until it matters.
- Each texture has one meaning. A higher buzz means "approaching the limit". A low thump means "past the limit" (ABS / lockup).
- Cue strength rises towards the limit and peaks **at** the optimum. Past the limit, the buzz stops and the thump takes over.
- Automatic adjustments are small and slow. One bad lap never changes the feel.

## How it works

### Signal layers
Every layer produces the same output: `Closeness` (0..1) plus `OverLimit`. The feel stays the same whichever layer is active.

| # | Layer | Status |
|---|-------|--------|
| 1 | Direct tyre slip ratio | later (ACC, LMU) |
| 2 | Slip from wheel speed vs ground speed | later |
| 3 | **Deceleration gain**: extra decel per extra brake input. When it flattens, you are at the limit. | **iRacing primary** |
| 4 | ABS-active flag, or brake input against a threshold | iRacing over-limit marker; full fallback when there is no decel channel |

### Braking zones
- A zone starts when brake > 5 % and speed > 8 m/s, and ends when the brake is released (< 2 %).
- While the pedal is rising, the plugin measures the gain `Δdecel / Δbrake` over pedal steps of at least 2 %, smooths it with an EMA, and tracks the zone's peak gain. The gain-based closeness is `1 − gain / peakGain`.
- **OverLimit** means ABS is active. In cars without ABS, a sudden decel drop while the pedal is held means a lockup, and the lockup stays latched until you come off the pedal or grip returns. OverLimit is held on for at least 120 ms so the thump is long enough to feel. Below the cue speed (default 8 m/s) there is no OverLimit at all, so stopping with the brake held is never counted as a lockup.

### Speed-banded limit model
For each car and each 40 km/h band, BrakeCue learns three values:
- the typical best **sustained** decel without ABS or lockup (single-tick spikes are ignored),
- the decel at which ABS or lockup fires,
- the brake input at which ABS or lockup fires.

The learned limit is interpolated between band centres. Once a band has at least *Min zones per band* zones, `currentDecel / learnedLimit` is blended in. Its weight grows with the sample count until *Full-trust zones*.

**Trail-braking layer**: while you hold or release the pedal, the pedal position is compared with the learned lock-up pedal at the current speed. Downforce drops as you slow down, so a pedal position that was fine at 200 km/h can be too much at 80. This layer raises `Closeness` towards 1 **before** the lockup happens.

### Self-learning
- Each zone gets a score: the share of hard-braking time spent near the limit without ABS or lockup, minus a penalty for time spent over the limit.
- These zones are **not** learned from: pit lane, yellow flags, off-track, spins (yaw rate), contact (implausible decel), replays, telemetry gaps, and zones shorter than 0.4 s.
- Cue onset and cue peak only move towards values from zones that scored in the top 40 % of that band's recent zones. They need a minimum sample count first, move by 5 % of the difference per zone, and are hard-capped at 0.02 per zone.
- Learned data is saved per car as JSON in `SimHub\PluginsData\Common\BrakeCue\Cars\`. You can reset a whole car or one band from the settings page.

## Properties

SimHub prefixes them with the plugin name, so they appear as `BrakeCue.<Name>`.

| Property | Meaning |
|----------|---------|
| `Closeness` | 0..1, how close you are to the limit (1 = at the optimum) |
| `HapticLevel` | 0..100: the buzz (`CueIntensity` × buzz strength) or, while over the limit, the thump strength. **Drive the effect with this one.** |
| `HapticFrequency` | Hz to play `HapticLevel` at: the buzz or the thump frequency |
| `CueIntensity` | `Closeness` shaped by the learned onset and peak: 0 below the onset, 1 at the peak, 0 while over the limit |
| `OverLimit` | true while ABS is active, a lockup is detected, or (layer 4) the pedal is over the threshold |
| `InZone` | inside a braking zone |
| `Source` | active layer: `DecelGain`, `AbsThreshold`, `None` |
| `Decel` | m/s² |
| `DecelGain`, `PeakGain` | smoothed gain and zone peak (m/s² per unit of pedal) |
| `SpeedBand` | lower edge of the current band, km/h |
| `LearnedLimit`, `LearnedLimitBrake` | learned limit decel and lock-up pedal at the current speed (0 = not yet trusted) |
| `LearnedWeight` | 0..1 weight of the learned limit in `Closeness` |
| `BandSamples` | zones learned in the current band |
| `TrailRatio` | pedal / learned lock-up pedal while holding or releasing |
| `CueOnset`, `CuePeak` | thresholds in effect (learned, default or manual) |
| `ZoneScore`, `ZoneRejectReason` | last zone's score, and why it was not learned from (empty if it was) |
| `ZonesLearned`, `CarId` | |

Actions (for button boxes / controls mapping): `BrakeCue.ResetCurrentCar`, `BrakeCue.ToggleLearning`, `BrakeCue.TestBuzz`, `BrakeCue.TestThump`.

## Haptic setup

BrakeCue folds both cues into **one** strength + frequency pair, so a single SimHub effect plays everything:

- `[BrakeCue.HapticLevel]` (0..100): the buzz, fading in from the cue onset to full at the peak, or the thump while over the limit.
- `[BrakeCue.HapticFrequency]` (Hz): the buzz frequency or the thump frequency to go with it.

Use one effect, not two. On a pedal channel SimHub plays the **strongest** effect's level at a **gain-weighted average** of all active effects' frequencies. Two BrakeCue effects, or any other effect on the brake pedal (wheel rumble, the stock ABS effect), blur the buzz and thump into one muddy frequency.

### Simagic haptic pedals (P1000 / P2000 / P700 / P500)

These are set up under **Devices → Simagic Haptic Pedals**, not under ShakeIt Bass Shakers. Close SimHub (exit it from the tray icon) and run:

```
powershell -ExecutionPolicy Bypass -File tools\Install-SimagicEffect.ps1
```

The script edits the profile the device uses for iRacing. It backs up `settings.json` first, then:
- removes any earlier BrakeCue effects,
- adds one Custom effect on the brake channel (1) with *Force frequencies* and *Always execute* on, using the two formulas above,
- takes every other enabled effect off the brake channel. An effect that only drove the brake, such as the stock ABS or wheel-lock effect, is switched off; BrakeCue's thump already fires on ABS.

Options: `-ProfileName`, `-BrakeChannel`, `-Gain`, `-KeepOtherBrakeEffects`, `-DryRun`.

Start SimHub, open the BrakeCue settings page and press **Test buzz** and **Test thump**. They work outside a game too. Simagic pedals only play **10–50 Hz**, so the defaults are a 50 Hz buzz and an 18 Hz thump. Change them under *Haptic output*. The device's own global gain also scales everything.

### Manual setup / bass shakers

Add one **Custom effect** on the output that drives the brake pedal:
1. Strength formula: `[BrakeCue.HapticLevel]` (the same in every corner, or set the aggregation to *Mono*).
2. Tick **Force frequencies** and set the frequency formula to `[BrakeCue.HapticFrequency]`.
3. Remove every other effect from that output, or the frequencies get averaged.
4. On a transducer driven by a sound card you can raise the buzz frequency under *Haptic output*. Check what your hardware reproduces.

The cue is always silent in the pit lane and below *Silent below* (8 m/s ≈ 29 km/h by default). At that speed, holding the brake while the car comes to rest would otherwise read as a lockup.

Start at low strength. Test in a car you know well, then raise the strength until the buzz is clearly noticeable but not tiring. If you want to build the shaping yourself, `Closeness`, `CueIntensity` and `OverLimit` are still published.

## Settings page

- **Haptic output**: *Test buzz* / *Test thump* buttons, and the frequency and strength of each cue.
- **Live**: game, car, decel channel in use, `Closeness`, `CueIntensity` and OverLimit bars, plus every internal value.
- **Cue shaping**: the learned onset and peak for the current band, a *Manual* override with its own value for each, and the defaults used until a band has learned.
- **Learning**: on/off toggle, trail layer toggle, learning rate, max step, minimum zones, full-trust zones, speed band width, good-zone percentile.
- **Detection and smoothing**: every remaining threshold and smoothing factor.
- **Learned data per car**: a table of bands with zones, learned limits and thresholds (`*` = not enough zones to be used yet), plus *Reset selected band* and *Reset car*.

Changing the speed band width takes effect the next time a car loads. A car that was learned with a different width then starts over, and its old file is kept as `.bak`.

## Building

Requirements: Windows, SimHub installed, .NET SDK 6+ (or Visual Studio 2022). The plugin targets **.NET Framework 4.8**, the same as SimHub.

```
dotnet build src/BrakeCue.Plugin -c Release
```

- SimHub's assemblies are referenced from `C:\Program Files (x86)\SimHub\`. If SimHub is installed elsewhere, pass `-p:SimHubDir="D:\path\to\SimHub\"` (keep the trailing backslash).
- After a successful build, `BrakeCue.dll` is copied into the SimHub folder. Disable this with `-p:DeployToSimHub=false`. Restart SimHub and enable the plugin when it asks.
- The core logic (`src/BrakeCue.Core`) has no SimHub dependency and is compiled into the plugin DLL. Its tests run on any OS:

```
dotnet test tests/BrakeCue.Core.Tests
```

The tests drive the engine with a synthetic car model that has downforce, a saturating tyre, and ABS or lockup. They cover zone detection, gain-based closeness, ABS / lockup / hold, the layer-4 fallback, learned limits that fall with speed, the trail layer, the guarantee that one bad zone barely moves the feel, outlier rejection, and persistence.

## To verify on a real SimHub install

These parts were written against SimHub's documented plugin API but have **not** yet been run inside SimHub:

- **iRacing raw data path**: the plugin reads `DataCorePlugin.GameRawData.Telemetry.{Brake, Speed, LongAccel, LongAccel_ST, BrakeABSactive, YawRate, OnPitRoad, PlayerTrackSurface, SessionFlags, IsReplayPlaying}` through `PluginManager.GetPropertyValue`. Check in SimHub's property browser that these names exist. The settings page shows which decel channel was found.
- **360 Hz**: SimHub calls `DataUpdate` at up to 60 Hz. When the `LongAccel_ST` array (six 360 Hz sub-samples per tick) is available, the plugin averages it per tick; otherwise it uses the 60 Hz `LongAccel`.
- **Car identifier**: the plugin uses SimHub's `CarId` (for iRacing this should be the car path), falling back to `CarModel`. Check that it is stable across sessions.
- **Property prefix**: the plugin class is named `BrakeCue`, so the properties should appear as `BrakeCue.*`.

## Project layout

```
src/BrakeCue.Core/     sim-independent engine: zones, layers, limit model, learner, JSON store
src/BrakeCue.Plugin/   SimHub plugin (net48): iRacing adapter, properties, WPF settings page
tests/                 xunit tests with a synthetic car model
```

## Not in v1

Other sims (layers 1–2), Simagic active pedal force-curve control, a native (e.g. Rust) core. C# handles 360 Hz comfortably.
