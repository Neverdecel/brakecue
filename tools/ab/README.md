# A/B test: does BrakeCue make you faster and cleaner?

The claim is tested on the sim's own telemetry: RaceRoom `.r3t` files recorded by raceroom-mcp
(the default), or iRacing `.ibt` files read with iracing-mcp (`--sim iracing`). The two MCPs share
their analysis code, and `sim.py` picks between them. BrakeCue's recordings are not used for the
verdict: the product does not grade itself.

## Design

- **Within session, by lap blocks.** Switching cars or tracks between conditions would compare
  tracks, not the cue. So each session runs both: the plugin switches the cue at the start/finish
  line in blocks of 2 laps, each pair of blocks one on and one off in random order. Getting faster
  through the session, fuel burn and tyre wear fall evenly on both sides.
- **The engine keeps learning while the cue is off**, so "on" laps never start cold.
- **Combos are drawn at random** (`plan.py`, seed published), so nobody picked flattering tracks.
- **Primary outcomes are fixed now, before any data**: corner time (clean laps) and front lockup
  distance (all flying laps). Everything else is secondary and reported whether it helps or not.
- **Pace on clean laps, mistakes on all flying laps.** A lockup into the gravel makes a lap
  unclean; dropping those laps would hide what the cue prevents.
- Effects are on minus off per session and corner, averaged; 95 % intervals from a bootstrap over
  laps. A session needs 3+ laps in each condition to count. "Better" means the whole interval
  is on the good side.

Known limits, to state in any write-up: the driver feels whether the cue is on (no blinding), and
a lesson learned on an "on" lap carries into the next "off" lap, which makes the measured effect
*smaller* than the real one, not larger. One driver is a case study; three or more drivers of
different levels make it evidence.

## Running it

The scripts import the telemetry readers of raceroom-mcp and iracing-mcp, expected in folders next
to this repository. Those two are not public at the moment, so for now `ab-results` can be read and
checked, but the analysis cannot be re-run without them.

1. The sim's telemetry must be recorded. RaceRoom writes none itself: raceroom-mcp's recorder
   does, one `.r3t` per session, for as long as its server runs (`recording_status` shows it).
   iRacing: disk telemetry always on (`app.ini`, `[Misc]`: `irsdkEnableDisk=1` and
   `irsdkAutoLogDisk=1`, or Alt+L each session).
2. Close SimHub, build (copies `BrakeCue.dll` into SimHub), start SimHub. RaceRoom needs a build
   that logs RaceRoom's own clock and lap counter with each switch; logs from builds before that
   have no session time and cannot be matched to a `.r3t`.
3. BrakeCue settings → *Self-learning* → tick **A/B test** (or map the `ToggleAbTest` action).
   `BrakeCue.AbCueOn` shows the current condition, e.g. on a dash.
4. Draw the plan: `python tools\ab\plan.py combos.json --sessions 8 --seed <any number>`.
5. Per combo: one **solo practice** session, 2 warm-up laps, then **at least 12 flying laps**
   (6 on, 6 off). Drive normally; don't push harder on one side. Pit or reset as you would.
6. Analyse:

```powershell
<raceroom-mcp>\.venv\Scripts\python tools\ab\analyze.py --out ab-results\<run>
<raceroom-mcp>\.venv\Scripts\python tools\ab\behaviour.py --out ab-results\<run>
```

For iRacing, use iracing-mcp's Python and add `--sim iracing`.

Output: `results.json` (effects with intervals), `laps.csv` and `corners.csv` (every lap and
braking corner, to plot or check by hand), and from `behaviour.py` `behaviour.json` and
`events.csv` (how the driver brakes with and without the cue, one row per braking event). A/B
logs are read from `SimHub\PluginsData\Common\BrakeCue\ABTest`, telemetry from
`Documents\RaceRoom Telemetry` or `Documents\iRacing\telemetry` (`--telemetry-dir` for elsewhere).

For a lap that stands out, the MCP's tools (`compare_laps`, `corner_analysis`, `lap_events`)
explain why; the lap numbers are in `laps.csv`.

## Budget

8 combos × ~16 laps ≈ 130 laps, roughly 4 hours of driving for one driver.

## What the first sessions taught (2026-10-22)

Three sessions, three GT3 cars, one driver. Within the same corner, faster passes were the ones
that braked **later** (r = -0.35, the same in all three cars) and **shorter** (r = +0.22), without
losing minimum speed. How hard the driver braked, how fast pressure was built and how steadily it
was held made no difference: in an ABS car the decel is capped. The one session in which the cue
moved the brake point later (Porsche, 9 of 9 corners) was the one it made faster.

So from cue version 3 on, brake point (later = better) and braking time (shorter = better) are
primary outcomes next to corner time and lockups. Sessions with the brake-point coach on are
analysed separately from sessions with the cue alone (`--only`).

## What a RaceRoom race taught (2026-11-18)

Not an A/B: one 18-lap race (Norisring, Opel Calibra V6 DTM) with the cue on throughout, read
from the `.r3t` and from BrakeCue's own recording of it.

- The thump landed in the wrong place: 60 % of thump time came below 40 % pedal, turning into the
  hairpins, and the ease-off pulse fired in the middle of the stop (19 of 28 episodes). Both came
  from treating ABS while trailing off like ABS in a straight line. The engine was changed the same
  day; the recording replayed through it gives 13 thumps instead of 69, and 6 ease-offs against
  the learned pedal instead of 28.
- Unlike in the GT3 sessions above, how hard the driver braked did matter: decel from 200 to
  100 km/h followed the pedal (r = +0.93 to +0.96), and stops with the pedal pinned pulled
  16-17 m/s² against 14-16 for the rest.
- At the last hairpin the driver came fully off the brake and pressed again on 7 of 18 laps,
  releasing at 77 km/h instead of 59.

So `behaviour.py` also reports `repress` and `release_over_min_kmh`. Whether the cue changes
either is the next thing to test, at a track with hairpins. Nothing in this race says it does:
the laps with a second press had less thump, not more (0.42 s against 0.69 s).
