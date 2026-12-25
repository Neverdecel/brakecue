# How it works

[Documentation index](index.md)

## Signal layers
Every layer produces the same output: `Closeness` (0..1) plus `OverLimit`. The feel stays the same whichever layer is active.

| # | Layer | Status |
|---|-------|--------|
| 1 | Direct tyre slip ratio | later (ACC, LMU) |
| 2 | Slip from wheel speed vs ground speed | later |
| 3 | **Deceleration gain**: extra decel per extra brake input. When it flattens, you are at the limit. | **primary** (iRacing, RaceRoom, Forza Motorsport, Assetto Corsa EVO) |
| 4 | ABS-active flag, or brake input against a threshold | over-limit marker; full fallback when there is no decel channel |

## Braking zones
- A zone starts when brake > 5 % and speed > 8 m/s, and ends when the brake is released (< 2 %).
- **A second press is the same stop.** Pressing again within *Zone rejoin* (0.75 s) of coming off, with the car no faster than then, continues the zone: you released too early, or dabbed the brake to finish slowing down. The cue treats it as trailing off, and `ZonePresses` counts it. A press after speeding up, as between the two parts of a chicane, is the next corner. At the Norisring 21 of 83 stops had one, typically 0.3 s after coming off and at 15-25 % pedal; as zones of their own they taught the limit model cornering ABS at a fifth of the pedal.
- While the pedal is rising, the plugin measures the gain `Δdecel / Δbrake` over pedal steps of at least 2 %, smooths it with an EMA, and tracks the zone's peak gain. The gain-based closeness is `1 − gain / peakGain`.
- **OverLimit** means ABS is working: active for at least *ABS confirm* (50 ms) of the last 150 ms. Three ticks at 60 Hz, with a few milliseconds of slack: live tick times wobble, and without it the same stop confirmed after three ticks or after four, so a replay did not reproduce what was recorded. Most ABS events on a bumpy track last a single tick as a wheel unloads; held for the thump's minimum time, each blip read as a quarter second of "past the limit". A car with working ABS cannot lock its wheels, so there a decel drop is a bump or kerb and never a lockup. In cars without ABS, a decel drop that lasts at least 80 ms with the pedal held means a lockup. The drop is measured from the highest decel held for two ticks running, so a single-tick spike over a kerb does not make the normal level after it look like a lockup, and the lockup stays latched until you come off the pedal or grip returns. OverLimit is held on for at least 120 ms so the thump is long enough to feel. Below the cue speed (default 8 m/s) there is no OverLimit at all, so stopping with the brake held is never counted as a lockup.

## Speed-banded limit model
For each car and each 40 km/h band, BrakeCue learns three values:
- the typical best **sustained** decel without ABS or lockup (single-tick spikes are ignored),
- the decel at the limit: what ABS then holds (the median while it works), or what was held just before a lockup,
- the brake input at which ABS or lockup fires, never below a pedal that has been held for a quarter of a second without either.

The learned limit is interpolated between band centres. Once a band has at least *Min zones per band* zones, `currentDecel / learnedLimit` is blended in. Its weight grows with the sample count until *Full-trust zones*.

**Trail ratio**: while you release the pedal, it is compared with the learned ABS / lockup pedal at the current speed. Downforce drops as you slow down, so a pedal position that was fine at 200 km/h can be too much at 80. The *ease off* double pulse plays when the ratio is at least *Ease-off ratio* (0.95) **and has not been falling** over the last 0.15 s: the danger is holding pedal while grip falls away, and a driver already releasing faster than the grip drops needs no warning. The trail ratio never feeds `Closeness`; mixed in, it made Closeness jump with every pedal wobble. A learned pedal at the end of the travel (98 % or more) is no limit, since the car has not shown that less would trip ABS; there the ratio is never a reason to ease off.

## Self-learning
- **Every session starts from scratch**: a change of sim, car, track, session type or session number. Until a speed band has *Min zones per band* (3) zones, the gain-based closeness carries the cue on its own; it needs no history.
- Each band keeps its last *Learning window* (6) zones. The learned peak is the best of those but one, so a single spike is never the limit, and the ABS / lockup decel and pedal are the median of the recent onsets. An onset with the pedal in its bite range (below *Gain min brake*, 10 %) does not count: ABS at a nearly released pedal is kerbs or bumps, not how hard the pedal can be pressed. Nor does an onset while trailing off (pedal under 70 % of the stop's peak): there the corner is taking the grip. The decel is not read at the onset itself: as ABS comes in, decel dips and overshoots for a few ticks (19 m/s² down to 6 and up to 25 within 0.15 s in RaceRoom). Both follow changing grip within a few zones, in either direction.
- **Grip factor**: high-speed bands see only one or two zones a lap, so one car-wide factor rescales every band at once. Only bands whose window is full take part, so the driver building up in the first laps is left to the windows; and only zones that show the limit count as evidence: ABS / lockup at a different decel than learned, or more clean decel than any recent zone. Light braking proves nothing. It moves once all of the last five such zones agree on a change of more than 20 % in the same direction, and then rescales only what was learned before those five: what they taught was measured on the new grip already. ABS onsets scatter by 20–30 % from stop to stop, and more in a car that is on its ABS into every corner, where ABS holds far less decel with the wheel turned than in a straight line. So with fewer zones or a narrower band the factor wandered on a dry track: with three zones and 8 % it moved in 11 of 54 recorded sessions, and with three zones and 20 % it still went from 1.00 to 1.40 in the middle of a dry session (Mantorp, A110 Cup). With five, replaying every recorded session six times with the timing noise of live ticks, it moved in 6 of 342 replays, all of one iRacing session and none of the 120 in RaceRoom. An onset is only compared once its band has two earlier ones, and more clean decel only counts in a band that has shown its limit; after a run of light braking, every ordinary stop beats the recent ones. Smaller drift is left to the band windows. In simulation it follows dry → wet and wet → dry within eight zones when each of them shows the limit.
- These zones are **not** learned from: pit lane, yellow flags, off-track, spins (yaw rate), contact (implausible decel), replays, telemetry gaps, and zones shorter than 0.4 s.
- Each zone gets a score: the share of the decel on offer that its hard phase used (the time average of decel / learned limit at that speed, while the pedal is above half its peak). ABS is not counted against a stop by name: where it costs decel the score falls by itself. It is shown for information only.
- The session's data is written per car to `SimHub\PluginsData\Common\BrakeCue\Cars\` as a record of the last session; it is never loaded back. You can reset the current session's learning for a car or one band from the settings page.
