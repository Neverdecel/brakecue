# BrakeCue

Perception-tuned brake haptics for SimHub. BrakeCue sends a haptic cue to the brake pedal that tells you **how close you are to the grip limit**. It is tuned for how people feel vibration rather than for realism. It learns the braking limit from telemetry, per speed band, fresh in every session, and adapts within a few corners as grip changes.

Supports **iRacing**, **RaceRoom**, **Forza Motorsport** (2023) and **Assetto Corsa EVO**. BrakeCue is a native C# SimHub plugin: it outputs SimHub properties that drive one haptic effect on your brake pedal (Simagic haptic pedals or a transducer), and it has its own settings page.

**Status: early (0.2).** It is developed and driven on one rig with Simagic pedals. Other pedals, shakers and cars need more testing, and [reports are welcome](CONTRIBUTING.md). BrakeCue is a hobby project, not affiliated with SimHub, Simagic or any of the sims.

## Install

There is no packaged release yet. Until there is, build the installer yourself with `tools\Build-Release.ps1` (see [Building](#building)).

1. Run `BrakeCueSetup-<version>.exe`. No admin rights needed. Windows SmartScreen may warn because the installer is not code-signed yet: *More info → Run anyway*.
2. It finds SimHub, offers to close it, copies the plugin, and on Simagic haptic pedals sets up the brake effect for you (see [Haptic setup](#haptic-setup)).
3. SimHub starts again and asks whether to enable the BrakeCue plugin: say yes. Open *BrakeCue* in SimHub's left menu, check that *Status* says *Ready*, and press the test buttons.

Run the installer again to update. *Repair* re-applies the pedal setup, and *Uninstall* removes BrakeCue (also under Windows *Apps*) and gives the brake pedal back to the effects it took it from.

## Design rules

- People notice **change**, not steady levels, so the cue stays silent until it matters.
- Meaning is carried by **rhythm**, not strength. People judge pulse rate far better than vibration strength, least of all through a foot that is pressing harder at the same moment.
- Only three signals, each tied to one phase of the stop, so two never compete:

  | Phase | Signal | Meaning |
  |---|---|---|
  | Applying / holding | pulses that speed up (2 → 8 per second), then a **steady buzz** | getting close → at the limit, hold it |
  | Releasing (trail braking) | **double pulse** | too much pedal for this speed, or ABS that keeps working as you trail off: ease off |
  | Any | low **thump** | past the limit: a lockup, or ABS held for more than 0.5 s while still braking hard |

- **ABS cars: working ABS buzzes first.** Brushing ABS is part of fast braking in an ABS car (in the Zandvoort A/B test, corners with more ABS were quicker), so a touch of ABS plays the steady buzz, "at the limit". Only ABS working for more than *ABS thump after* (0.5 s) without a break thumps. Thumping every touch filled 23 % of braking time with "you are wrong" for the right technique, and drivers learned to ignore it. Lockups in cars without ABS thump at once.
- **ABS while trailing off is the corner, not the pedal.** With the pedal under 70 % of the stop's peak, ABS means the tyres are busy turning. Brushing it stays silent, and ABS that keeps working for *ABS thump after* plays the ease-off double pulse, not the buzz and the thump. In a race at the Norisring (Calibra DTM) 60 % of thump time came below 40 % pedal, turning into the hairpins, each time after half a second of "hold it here" while the driver was bleeding the pedal off. Replayed through the engine as it is now, that race has 13 thumps instead of 69, none of them below 40 % pedal.
- **Brake-point coach (training mode, off by default).** A short 30 Hz tap on the pedal where to brake for the next corner, felt one reaction time early so the foot lands on the point. It is an adaptive staircase: after a stop that kept the corner's usual minimum speed (median of the last five, within 1.5 km/h) the point moves 1.5 m later, after one that lost it 1.5 m earlier, so it settles where braking later starts to cost speed. Why: in A/B sessions braking later in the same corner went with a faster corner in every car, while braking harder did not. Corners are learned per session from where braking starts (lap distance); a stop that sheds less than 15 km/h is a kink, not a corner, and a corner is only coached after two clean passes. Braking before the point counts as neither success nor failure, whether or not the tap had played yet. A pass only counts against the approach speed of the corner's recent passes, and two passes in a row that brake more than 10 m from the point on the same side (later ones only if both kept the minimum speed) move the point to the earlier of the two: the first pass is no anchor. In RaceRoom at Zandvoort a lap-1 pass at 175 km/h had left Tarzan's point 47 m past where every later lap braked at 251 km/h, and an out lap had left it 30 m early. A pass is dropped if the car leaves the track, the lap is invalidated during it, or the game pauses. Best used solo: it does not know about traffic.
- The cue looks ahead by your reaction time (0.2 s by default) at the current rate of approach, so it does not arrive late on the initial hit. The look-ahead is capped at +0.15 closeness: on the initial hit closeness rises several units a second, and an uncapped look-ahead called "at the limit" at half of it.
- Every signal plays for at least 0.25 s before it gives way (except to the thump, and to silence when the cue mutes): a rhythm cannot be read from a 100 ms burst.
- The pulses start at closeness 0.75, i.e. within a quarter of the limit. From 0.5 they ran through most of every stop.
- Learning is **fast and per session**: like a driver, it relearns grip every time out instead of trusting earlier sessions, since sim, car, track and conditions all change it.

## How it works

### Signal layers
Every layer produces the same output: `Closeness` (0..1) plus `OverLimit`. The feel stays the same whichever layer is active.

| # | Layer | Status |
|---|-------|--------|
| 1 | Direct tyre slip ratio | later (ACC, LMU) |
| 2 | Slip from wheel speed vs ground speed | later |
| 3 | **Deceleration gain**: extra decel per extra brake input. When it flattens, you are at the limit. | **primary** (iRacing, RaceRoom, Forza Motorsport, Assetto Corsa EVO) |
| 4 | ABS-active flag, or brake input against a threshold | over-limit marker; full fallback when there is no decel channel |

### Braking zones
- A zone starts when brake > 5 % and speed > 8 m/s, and ends when the brake is released (< 2 %).
- **A second press is the same stop.** Pressing again within *Zone rejoin* (0.75 s) of coming off, with the car no faster than then, continues the zone: you released too early, or dabbed the brake to finish slowing down. The cue treats it as trailing off, and `ZonePresses` counts it. A press after speeding up, as between the two parts of a chicane, is the next corner. At the Norisring 21 of 83 stops had one, typically 0.3 s after coming off and at 15-25 % pedal; as zones of their own they taught the limit model cornering ABS at a fifth of the pedal.
- While the pedal is rising, the plugin measures the gain `Δdecel / Δbrake` over pedal steps of at least 2 %, smooths it with an EMA, and tracks the zone's peak gain. The gain-based closeness is `1 − gain / peakGain`.
- **OverLimit** means ABS is working: active for at least *ABS confirm* (50 ms) of the last 150 ms. Three ticks at 60 Hz, with a few milliseconds of slack: live tick times wobble, and without it the same stop confirmed after three ticks or after four, so a replay did not reproduce what was recorded. Most ABS events on a bumpy track last a single tick as a wheel unloads; held for the thump's minimum time, each blip read as a quarter second of "past the limit". A car with working ABS cannot lock its wheels, so there a decel drop is a bump or kerb and never a lockup. In cars without ABS, a decel drop that lasts at least 80 ms with the pedal held means a lockup. The drop is measured from the highest decel held for two ticks running, so a single-tick spike over a kerb does not make the normal level after it look like a lockup, and the lockup stays latched until you come off the pedal or grip returns. OverLimit is held on for at least 120 ms so the thump is long enough to feel. Below the cue speed (default 8 m/s) there is no OverLimit at all, so stopping with the brake held is never counted as a lockup.

### Speed-banded limit model
For each car and each 40 km/h band, BrakeCue learns three values:
- the typical best **sustained** decel without ABS or lockup (single-tick spikes are ignored),
- the decel at the limit: what ABS then holds (the median while it works), or what was held just before a lockup,
- the brake input at which ABS or lockup fires, never below a pedal that has been held for a quarter of a second without either.

The learned limit is interpolated between band centres. Once a band has at least *Min zones per band* zones, `currentDecel / learnedLimit` is blended in. Its weight grows with the sample count until *Full-trust zones*.

**Trail ratio**: while you release the pedal, it is compared with the learned ABS / lockup pedal at the current speed. Downforce drops as you slow down, so a pedal position that was fine at 200 km/h can be too much at 80. The *ease off* double pulse plays when the ratio is at least *Ease-off ratio* (0.95) **and has not been falling** over the last 0.15 s: the danger is holding pedal while grip falls away, and a driver already releasing faster than the grip drops needs no warning. The trail ratio never feeds `Closeness`; mixed in, it made Closeness jump with every pedal wobble. A learned pedal at the end of the travel (98 % or more) is no limit, since the car has not shown that less would trip ABS; there the ratio is never a reason to ease off.

### Self-learning
- **Every session starts from scratch**: a change of sim, car, track, session type or session number. Until a speed band has *Min zones per band* (3) zones, the gain-based closeness carries the cue on its own; it needs no history.
- Each band keeps its last *Learning window* (6) zones. The learned peak is the best of those but one, so a single spike is never the limit, and the ABS / lockup decel and pedal are the median of the recent onsets. An onset with the pedal in its bite range (below *Gain min brake*, 10 %) does not count: ABS at a nearly released pedal is kerbs or bumps, not how hard the pedal can be pressed. Nor does an onset while trailing off (pedal under 70 % of the stop's peak): there the corner is taking the grip. The decel is not read at the onset itself: as ABS comes in, decel dips and overshoots for a few ticks (19 m/s² down to 6 and up to 25 within 0.15 s in RaceRoom). Both follow changing grip within a few zones, in either direction.
- **Grip factor**: high-speed bands see only one or two zones a lap, so one car-wide factor rescales every band at once. Only bands whose window is full take part, so the driver building up in the first laps is left to the windows; and only zones that show the limit count as evidence: ABS / lockup at a different decel than learned, or more clean decel than any recent zone. Light braking proves nothing. It moves once all of the last five such zones agree on a change of more than 20 % in the same direction, and then rescales only what was learned before those five: what they taught was measured on the new grip already. ABS onsets scatter by 20–30 % from stop to stop, and more in a car that is on its ABS into every corner, where ABS holds far less decel with the wheel turned than in a straight line. So with fewer zones or a narrower band the factor wandered on a dry track: with three zones and 8 % it moved in 11 of 54 recorded sessions, and with three zones and 20 % it still went from 1.00 to 1.40 in the middle of a dry session (Mantorp, A110 Cup). With five, replaying every recorded session six times with the timing noise of live ticks, it moved in 6 of 342 replays, all of one iRacing session and none of the 120 in RaceRoom. An onset is only compared once its band has two earlier ones, and more clean decel only counts in a band that has shown its limit; after a run of light braking, every ordinary stop beats the recent ones. Smaller drift is left to the band windows. In simulation it follows dry → wet and wet → dry within eight zones when each of them shows the limit.
- These zones are **not** learned from: pit lane, yellow flags, off-track, spins (yaw rate), contact (implausible decel), replays, telemetry gaps, and zones shorter than 0.4 s.
- Each zone gets a score: the share of the decel on offer that its hard phase used (the time average of decel / learned limit at that speed, while the pedal is above half its peak). ABS is not counted against a stop by name: where it costs decel the score falls by itself. It is shown for information only.
- The session's data is written per car to `SimHub\PluginsData\Common\BrakeCue\Cars\` as a record of the last session; it is never loaded back. You can reset the current session's learning for a car or one band from the settings page.

## Properties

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

## Haptic setup

BrakeCue folds all three signals into **one** strength + frequency pair, so a single SimHub effect plays everything:

- `[BrakeCue.HapticLevel]` (0..100): the buzz or the thump, switched on and off by the plugin in each signal's rhythm.
- `[BrakeCue.HapticFrequency]` (Hz): the buzz frequency or the thump frequency to go with it.

Use one effect, not two. On a pedal channel SimHub plays the **strongest** effect's level at a **gain-weighted average** of all active effects' frequencies. Two BrakeCue effects, or any other effect on the brake pedal (wheel rumble, the stock ABS effect), blur the buzz and thump into one muddy frequency.

### Simagic haptic pedals (P1000 / P2000 / P700 / P500)

These are set up under **Devices → Simagic Haptic Pedals**, not under ShakeIt Bass Shakers. The installer does it while SimHub is closed (SimHub rewrites the device file on exit), in every profile iRacing, RaceRoom, Forza Motorsport and Assetto Corsa EVO use. A sim with no profile of its own, so SimHub falls back to the active one. For each device it backs up `settings.json`, then:
- removes the BrakeCue effect of an earlier setup, keeping the gain you gave it,
- adds one Custom effect on the brake channel (1) with *Force frequencies* and *Always execute* on, using the two formulas above,
- takes every other enabled effect off the brake channel. An effect that only drove the brake, such as the stock ABS or wheel-lock effect, is switched off; BrakeCue's thump already fires on ABS. This includes effects of your own that use BrakeCue properties.

The edited file is checked before and after it is written, and the backup is restored if either check fails. What was taken off the brake goes into `PluginsData\Common\BrakeCue\setup-journal.json`, so uninstalling restores exactly that. The journal is written before the pedal settings are changed. If it cannot be read, uninstalling stops and lists the backups; effects that SimHub no longer has stay in it. The installer keeps the five newest backups, the oldest one, and every one without the BrakeCue effect. The plugin reads the device files at start and shows on its *Status* card whether the setup is still right. If an effect was put back on the brake, or the BrakeCue effect was changed, *Repair and restart SimHub* fixes it.

Start SimHub, open the BrakeCue settings page and press **Test approach**, **Test ease off** and **Test thump**. They work outside a game too. Simagic pedals only play **10–50 Hz**, so the defaults are a 50 Hz buzz and an 18 Hz thump. Change them under *Haptic output*. The device's own global gain also scales everything.

### Manual setup / bass shakers

Add one **Custom effect** on the output that drives the brake pedal:
1. Strength formula: `[BrakeCue.HapticLevel]` (the same in every corner, or set the aggregation to *Mono*).
2. Tick **Force frequencies** and set the frequency formula to `[BrakeCue.HapticFrequency]`.
3. Remove every other effect from that output, or the frequencies get averaged.
4. On a transducer driven by a sound card you can raise the buzz frequency under *Haptic output*. Check what your hardware reproduces.

The cue is always silent in the pit lane and below *Silent below* (8 m/s ≈ 29 km/h by default). At that speed, holding the brake while the car comes to rest would otherwise read as a lockup.

Start at low strength. Test in a car you know well, then raise the strength until the buzz is clearly noticeable but not tiring. If you want to build the shaping yourself, `Closeness`, `CueIntensity` and `OverLimit` are still published.

## Settings page

The top of the page is for everyone: *Status* (pedal setup, with *Repair*), *Feel* (strengths, test buttons, the ease-off cue), and *Live* (closeness, cue, over-limit, and how much of the limit has been learned this session). Everything below is under *Advanced*:

- **Haptic output**: *Test approach* (slow pulses sweeping into the steady buzz), *Test ease off* and *Test thump*, plus the frequency and strength of buzz and thump and the *Silent below* speed.
- **Live**: game, car, decel channel in use, `Closeness`, `CueIntensity` and OverLimit bars, plus every internal value including the current signal and grip.
- **Cue shaping**: cue onset and peak, lead time, the ease-off cue on/off and its ratio. These are a matter of feel and are not learned.
- **Learning**: learning and recording on/off, learning window, minimum zones, full-trust zones, speed band width.
- **Detection and smoothing**: every remaining threshold and smoothing factor.
- **Learned data**: this session for the active car, the last session for others: zones, learned limits and ABS events per band, the grip factor, plus *Reset selected band* and *Reset car*.

## Building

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

## Telemetry

**Not in use yet:** no server is deployed, `TelemetryConfig.DefaultEndpoint` is empty, and so this version neither asks for consent nor sends anything. The rest of this section describes how it works once an endpoint is set.

Opt-in. After each session the recording below, plus sim, car, track, versions, changed settings and errors, is gzipped into `PluginsData\Common\BrakeCue\Outbox` and uploaded in the background to a Cloudflare Worker (`telemetry/`), which stores it in R2 (EU). [TELEMETRY.md](TELEMETRY.md) is the user-facing description. The action `BrakeCue.FlagZone`, mapped to a button, marks a zone that felt wrong (`flags.csv`), so the cases to look at first come labelled.

Deploying the Worker (once):

```
cd telemetry
npx wrangler r2 bucket create brakecue-telemetry --jurisdiction eu
npx wrangler secret put ADMIN_TOKEN
npx wrangler deploy
```

Then put the deployed URL in `TelemetryConfig.DefaultEndpoint` (`src/BrakeCue.Core`), which switches on the consent question in the installer and on the settings page. Only use a URL you control. Set `BRAKECUE_TELEMETRY_URL` to point a development SimHub at another Worker. `node telemetry/test.mjs` tests the Worker.

Pulling it down for analysis gives one recording folder per session, so the replay tool runs on users' driving as it does on yours:

```
$env:BRAKECUE_TELEMETRY_URL = 'https://<your worker>.workers.dev'
$env:BRAKECUE_ADMIN_TOKEN = '...'
powershell -File tools\Pull-Telemetry.ps1 -OutDir D:\brakecue-telemetry
dotnet run --project tools/BrakeCue.Replay -- "D:\brakecue-telemetry\<install>\<session>"
```

## Recordings

With *Keep a recording of every braking zone* on (the default), each session gets a folder in `SimHub\PluginsData\Common\BrakeCue\Recordings\` named after its start time and session:

- `samples.csv`: every tick of every zone: time into the zone, pedal, speed, decel, the sim's ABS flag, OverLimit, closeness and predicted closeness, the signal and haptic level, the band and the learned limit / limit pedal at that moment.
- `zones.csv`: one line per zone: start, duration, entry and exit speed, max pedal, peak decel, time in ABS, score, whether it was learned from and why not, the grip factor, and how many times the pedal was pressed.

They show what a sim really reports, and they are the measurement for judging whether the cue helps (for example zones with the cue on against zones with it off). A full lap is a few tens of kilobytes.

### Replaying a recording

`tools/BrakeCue.Replay` feeds a recording back through the engine as it is now and prints how busy the pedal was, next to what was recorded live. Settings can be overridden to try values on real driving before changing a default:

```
dotnet run --project tools/BrakeCue.Replay -- "<recording folder>" CueOnset=0.7 TrailWarnRatio=1.0
```

It reports the share of braking time the pedal was active and per signal, thump episodes (and how many had no ABS in them), signal changes per zone, and signals too short to read (under 0.25 s). Replaying with the code that recorded it reproduces the live numbers, which is the check that the replay is faithful.

A recording holds the ticks on the pedal only, so the replay fills the time between zones with coasting: a second press then joins its stop as it would live. It also prints how the engine splits the zones now and what it had learned per band at the end. Set `REPLAY_DUMP=<folder>` to write the replay out as `samples.csv` and `zones.csv`, to analyse it like a recording.

## Does it make you faster?

Not shown yet. `tools/ab` switches the cue on and off in random blocks of laps and compares the sim's own telemetry; `ab-results` holds the output. So far that is three sessions in three GT3 cars by one driver, all on 2026-10-22. Pooled, corner time was 0.05 s lower with the cue, but the 95 % interval (-0.12 to +0.03 s) includes no effect at all. One of the three sessions, the Porsche at Zandvoort, was faster on its own. The cue has changed since. [tools/ab/README.md](tools/ab/README.md) has the method and its limits.

## Sim support

| | iRacing | RaceRoom | Forza Motorsport | Assetto Corsa EVO |
|---|---|---|---|---|
| Brake | `Brake` (raw pedal) | `BrakeRaw` | `Brake` (0-255) | `Physics.brake` (0-1) |
| Decel | `LongAccel_ST` (360 Hz, averaged per tick), else `LongAccel` | `LocalAcceleration.Z`, sign and units **calibrated** from the change in speed | `AccelerationZ`, calibrated the same way | `Physics.accG[2]`, calibrated the same way |
| ABS active | `BrakeABSactive` | `AidSettings.Abs == 5` (available when the aid is on) | not available: every car is treated as having no ABS, over the limit is a lockup (decel drop) | `Physics.absInAction` / `Physics.abs`; available when `Graphics.electronics.abs_level` is above 0 |
| Pit lane / yellow | `OnPitRoad`, `SessionFlags` | SimHub's pit lane and yellow flag | SimHub's pit lane and yellow flag | SimHub's pit lane and yellow flag |
| Off track | `PlayerTrackSurface` | `TireOnMtrl`: a tyre on grass, dirt or gravel | not available | `Physics.numberOfTyresOut` |
| Lap invalidated (coach) | not available | `CurrentLapValid` | not available | not available |
| Session | track, session type, `SessionUniqueID`, `SessionNum` | track layout, session type, `SessionIteration` | track, session type, `TrackOrdinal` (no session id: a restart keeps learning) | track, session type (no session id: a restart keeps learning) |

Forza has no lap distance, so the brake-point coach does nothing there. In the game, switch on **Data Out** (UDP race telemetry, in the game's settings) and point it at SimHub's IP and port; SimHub's game setup shows both. Assetto Corsa EVO reports lap position, so the coach works there with nothing to enable.

iRacing reads go through SimHub properties (`DataCorePlugin.GameRawData.Telemetry.*`). RaceRoom, Forza and Assetto Corsa EVO read SimHub's raw copy of the game data (`GetRawDataObject()`) by field name, so the plugin needs none of SimHub's game reader assemblies.

**Accelerometer calibration**: sims differ in axis direction and units, and a wrong sign would turn every stop into "accelerating". RaceRoom's, Forza's and Assetto Corsa EVO's channels are each only used once matched against the change in ground speed: 60 ticks of clear braking or acceleration (above 3 m/s², about a second in all), a correlation of at least 0.8, and a slope that is either m/s² or g. Until then the engine runs on the ABS / pedal layer and the settings page shows *calibrating*. The result is written to SimHub's log (`BrakeCue: RaceRoom LocalAcceleration.Z calibrated, ...`, `BrakeCue: Forza AccelerationZ calibrated, ...` or `BrakeCue: Assetto Corsa EVO accG[2] calibrated, ...`). It is redone after every SimHub start.

Adding a sim means one `ISimTelemetry` adapter in `src/BrakeCue.Plugin`.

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

## Not in v1

More sims and the slip layers (1–2), Simagic active pedal force-curve control, a native (e.g. Rust) core. C# handles 360 Hz comfortably.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Maintained by [@Neverdecel](https://github.com/Neverdecel).

## License

[MIT](LICENSE)
