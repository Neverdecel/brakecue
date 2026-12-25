# Recordings

[Documentation index](index.md)

With *Keep a recording of every braking zone* on (the default), each session gets a folder in `SimHub\PluginsData\Common\BrakeCue\Recordings\` named after its start time and session:

- `samples.csv`: every tick of every zone: time into the zone, pedal, speed, decel, the sim's ABS flag, OverLimit, closeness and predicted closeness, the signal and haptic level, the band and the learned limit / limit pedal at that moment.
- `zones.csv`: one line per zone: start, duration, entry and exit speed, max pedal, peak decel, time in ABS, score, whether it was learned from and why not, the grip factor, and how many times the pedal was pressed.

They show what a sim really reports, and they are the measurement for judging whether the cue helps (for example zones with the cue on against zones with it off). A full lap is a few tens of kilobytes.

## Replaying a recording

`tools/BrakeCue.Replay` feeds a recording back through the engine as it is now and prints how busy the pedal was, next to what was recorded live. Settings can be overridden to try values on real driving before changing a default:

```
dotnet run --project tools/BrakeCue.Replay -- "<recording folder>" CueOnset=0.7 TrailWarnRatio=1.0
```

It reports the share of braking time the pedal was active and per signal, thump episodes (and how many had no ABS in them), signal changes per zone, and signals too short to read (under 0.25 s). Replaying with the code that recorded it reproduces the live numbers, which is the check that the replay is faithful.

A recording holds the ticks on the pedal only, so the replay fills the time between zones with coasting: a second press then joins its stop as it would live. It also prints how the engine splits the zones now and what it had learned per band at the end. Set `REPLAY_DUMP=<folder>` to write the replay out as `samples.csv` and `zones.csv`, to analyse it like a recording.
