"""Writes every tick of a telemetry file as the csv BrakeCue.Replay takes for the brake-point coach.

    <raceroom-mcp>\\.venv\\Scripts\\python tools\\ab\\export_ticks.py <file.r3t> <out.csv>
    <iracingmcp>\\.venv\\Scripts\\python tools\\ab\\export_ticks.py --sim iracing <file.ibt> <out.csv>
"""

import argparse
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sim  # noqa: E402

ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
sim.add_argument(ap)
ap.add_argument("file", type=Path)
ap.add_argument("out", type=Path)
a = ap.parse_args()

f = sim.Reader(a.file)
g = lambda c, default=0.0: f.get(c).astype(float) if f.has(c) else np.full(len(f), default)  # noqa: E731
dist, pct = g("LapDist"), g("LapDistPct")
length = f.track_length_m or float(np.median(dist[pct > 0.05] / pct[pct > 0.05]))
surfaces = [f"{w}material" for w in ("LF", "RF", "LR", "RR")]
if all(f.has(c) for c in surfaces):
    # RaceRoom: a tyre on grass, dirt or gravel, as the plugin reads TireOnMtrl.
    off_track = np.isin(np.stack([g(c) for c in surfaces], 1), (2, 3, 4)).any(1)
else:
    off_track = g("PlayerTrackSurface", 3) == 0  # iRacing
cols = {
    "t": g("SessionTime"), "brake": g(sim.PEDAL), "speed": g("Speed"), "long_accel": g("LongAccel"),
    "abs": g("BrakeABSactive"), "lap_dist": dist, "track_length": np.full(len(f), length),
    "yaw": g("YawRate"), "pit": g("OnPitRoad"), "off_track": off_track.astype(float),
    "lap": g("Lap"),
}
if f.has("LapValid"):  # RaceRoom: the coach drops a pass during which the lap was invalidated
    cols["lap_valid"] = g("LapValid")
if f.has("FlagYellow"):
    cols["yellow"] = (g("FlagYellow") > 0).astype(float)
keep = dist >= 0  # iRacing reports -1 while not on track
with open(a.out, "w", newline="") as fh:
    fh.write(",".join(cols) + "\n")
    rows = np.column_stack([v[keep] for v in cols.values()])
    np.savetxt(fh, rows, delimiter=",", fmt="%.4f")
print(f"{keep.sum()} ticks, track {length:.0f} m")
