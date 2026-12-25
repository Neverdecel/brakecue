# Sim support

[Documentation index](index.md)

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
