# Haptic setup

[Documentation index](index.md)

BrakeCue folds all three signals into **one** strength + frequency pair, so a single SimHub effect plays everything:

- `[BrakeCue.HapticLevel]` (0..100): the buzz or the thump, switched on and off by the plugin in each signal's rhythm.
- `[BrakeCue.HapticFrequency]` (Hz): the buzz frequency or the thump frequency to go with it.

Use one effect, not two. On a pedal channel SimHub plays the **strongest** effect's level at a **gain-weighted average** of all active effects' frequencies. Two BrakeCue effects, or any other effect on the brake pedal (wheel rumble, the stock ABS effect), blur the buzz and thump into one muddy frequency.

## Simagic haptic pedals (P1000 / P2000 / P700 / P500)

These are set up under **Devices → Simagic Haptic Pedals**, not under ShakeIt Bass Shakers. The installer does it while SimHub is closed (SimHub rewrites the device file on exit), in every profile iRacing, RaceRoom, Forza Motorsport and Assetto Corsa EVO use. A sim with no profile of its own, so SimHub falls back to the active one. For each device it backs up `settings.json`, then:
- removes any earlier BrakeCue effects, keeping the gain you gave the last one,
- adds one Custom effect on the brake channel (1) with *Force frequencies* and *Always execute* on, using the two formulas above,
- takes every other enabled effect off the brake channel. An effect that only drove the brake, such as the stock ABS or wheel-lock effect, is switched off; BrakeCue's thump already fires on ABS.

The edited file is checked before and after it is written, and the backup is restored if either check fails. What was taken off the brake goes into `PluginsData\Common\BrakeCue\setup-journal.json`, so uninstalling restores exactly that. The plugin reads the device files at start and shows on its *Status* card whether the setup is still right. If an effect was put back on the brake, or the BrakeCue effect was changed, *Repair and restart SimHub* fixes it.

Start SimHub, open the BrakeCue settings page and press **Test approach**, **Test ease off** and **Test thump**. They work outside a game too. Simagic pedals only play **10–50 Hz**, so the defaults are a 50 Hz buzz and an 18 Hz thump. Change them under *Haptic output*. The device's own global gain also scales everything.

## Manual setup / bass shakers

Add one **Custom effect** on the output that drives the brake pedal:
1. Strength formula: `[BrakeCue.HapticLevel]` (the same in every corner, or set the aggregation to *Mono*).
2. Tick **Force frequencies** and set the frequency formula to `[BrakeCue.HapticFrequency]`.
3. Remove every other effect from that output, or the frequencies get averaged.
4. On a transducer driven by a sound card you can raise the buzz frequency under *Haptic output*. Check what your hardware reproduces.

The cue is always silent in the pit lane and below *Silent below* (8 m/s ≈ 29 km/h by default). At that speed, holding the brake while the car comes to rest would otherwise read as a lockup.

Start at low strength. Test in a car you know well, then raise the strength until the buzz is clearly noticeable but not tiring. If you want to build the shaping yourself, `Closeness`, `CueIntensity` and `OverLimit` are still published.
