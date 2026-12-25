# Properties

[Documentation index](index.md)

The [ready-made brake effect](haptic-setup.md) uses `HapticLevel` and `HapticFrequency`, so you only need this page to build something of your own.

SimHub prefixes them with the plugin name, so they appear as `BrakeCue.<Name>`.

| Property | Meaning |
|----------|---------|
| `Closeness` | 0..1, how close you are to the limit (1 = at the optimum) |
| `HapticLevel` | 0..100, already pulsed in the rhythm of `Signal`: buzz strength or thump strength while on, 0 while off. **Drive the effect with this one.** |
| `HapticFrequency` | Hz to play `HapticLevel` at: the buzz or the thump frequency |
| `Signal` | `None`, `Approach`, `AtLimit`, `EaseOff`, `OverLimit` |
| `PredictedCloseness` | `Closeness` one lead time ahead at the current rate of approach |
| `CueIntensity` | `PredictedCloseness` shaped by onset and peak: 0 below the onset, 1 at the peak (sets the pulse rate), 0 while over the limit |
| `OverLimit` | true while ABS is active, a lockup is detected, or (layer 4) the pedal is over the threshold |
| `InZone` | inside a braking zone |
| `Source` | active layer: `DecelGain`, `AbsThreshold`, `None` |
| `Decel` | m/s² |
| `DecelGain`, `PeakGain` | smoothed gain and zone peak (m/s² per unit of pedal) |
| `SpeedBand` | lower edge of the current band, km/h |
| `LearnedLimit`, `LearnedLimitBrake` | learned limit decel and lock-up pedal at the current speed (0 = not yet trusted) |
| `LearnedWeight` | 0..1 weight of the learned limit in `Closeness` |
| `BandSamples` | zones learned in the current band |
| `TrailRatio` | pedal / learned lock-up pedal at the current speed (drives *ease off* while releasing) |
| `CueOnset`, `CuePeak` | thresholds in effect (settings) |
| `Grip` | car-wide grip factor relative to the start of the session's learning |
| `ZoneScore`, `ZoneRejectReason` | last zone's score, and why it was not learned from (empty if it was) |
| `ZonePresses` | times the pedal was pressed in the last zone; above 1 you came off the brake and went back on |
| `ZonesLearned`, `CarId` | |
| `CoachNextTargetM` | lap distance (m) of the next coached brake point, empty when none is near |
| `CoachLastDeltaM` | last coached stop: where braking started against the coach's point (m, + = later) |
| `CoachGainM` | how far the coached brake points have moved this session, averaged over corners (m) |
| `CoachCorners` | corners learned this session |
| `AbCueOn` | false on the "off" laps of an A/B test |

Actions (for button boxes / controls mapping): `BrakeCue.ResetCurrentCar`, `BrakeCue.ToggleLearning`, `BrakeCue.TestApproach`, `BrakeCue.TestEaseOff`, `BrakeCue.TestThump`, `BrakeCue.TestBrakeTap`, `BrakeCue.ToggleBrakeCoach`, `BrakeCue.ToggleAbTest`.

## Also published

These were missing from the list above:

| Property | Meaning |
|----------|---------|
| `SetupOk` | false when the pedal setup check on the *Status* card found a problem; true when there is no device it can check |
| `Muted` | true while the cue is muted after repeated plugin errors, until the next session |
| `FlaggedZones` | zones marked with `FlagZone` |

`Signal` can also be `BrakeHere`, the tap of the [brake-point coach](design.md). The action `BrakeCue.FlagZone` marks a zone that felt wrong (see [Telemetry](telemetry.md)).
