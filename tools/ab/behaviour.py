"""How the driver brakes with and without the cue: decisiveness, holding, reacting, releasing.

    <raceroom-mcp>\\.venv\\Scripts\\python tools\\ab\\behaviour.py --out ab-results\\<run>

Works on the sim's raw 60 Hz inputs (RaceRoom by default, --sim iracing for .ibt), one row per
braking event (brake > 5 % above 54 km/h for 0.4 s or more). Laps are matched to the A/B log exactly as in analyze.py. Each metric is compared
two ways: the plain on/off difference, and one corrected for a linear trend over the session,
because the driver keeps learning and on and off laps are not always equally early or late.
"""

from __future__ import annotations

import argparse
import csv
import json
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import analyze as ab  # noqa: E402
import sim  # noqa: E402
from sim import an  # noqa: E402

# A press again this soon after coming off, with the car no faster, is the same stop: as BrakeCue
# counts it (ZoneRejoinSec).
REJOIN_S = 0.75

# (name, unit, better, what it says about the driver)
METRICS = [
    ("hesitation_s", "s", "lower", "throttle off to brake on: how decisively the brake is chosen"),
    ("attack_s", "s", "lower", "brake on to 90 % of peak pedal: how quickly pressure is committed"),
    ("peak_pedal", "share", None, "highest pedal in the event"),
    ("hunting_hz", "1/s", "lower", "pedal direction changes per second while holding: searching for the limit"),
    ("decel_hold", "share", "higher", "mean / peak decel while holding: how steadily the limit is held"),
    ("abs_dwell_s", "s", "lower", "time in ABS per event: time spent past the limit"),
    ("abs_reaction_s", "s", "lower", "ABS onset to easing the pedal 3 %: response to going over"),
    ("release_s", "s", None, "70 % of peak to off: length of the trail-brake release"),
    ("release_over_min_kmh", "km/h", "lower", "speed still to lose when the brake came off: released too early"),
    ("repress", "share", "lower", "pressed again within 0.75 s of coming off, no faster than then"),
    ("release_jerk_hz", "1/s", "lower", "pedal direction changes per second while releasing: smoothness"),
    ("steer_corr_hz", "1/s", "lower", "steering corrections per second under braking: workload / instability"),
]


def runs(mask: np.ndarray) -> list[tuple[int, int]]:
    d = np.diff(np.r_[0, mask.astype(int), 0])
    return list(zip(np.flatnonzero(d == 1), np.flatnonzero(d == -1)))


def reversals(x: np.ndarray, hz: float, deadband: float) -> int:
    """Direction changes of x, ignoring rates below the deadband (units of x per second)."""
    rate = np.diff(x) * hz
    sig = np.sign(rate[np.abs(rate) > deadband])
    return int((np.diff(sig) != 0).sum())


def events(f, lap: an.Lap) -> list[dict]:
    hz = f.tick_rate
    s, e = lap.start, lap.end
    g = lambda c: f.get(c)[s:e].astype(float)  # noqa: E731
    brk, thr, v = an._smooth(g(sim.PEDAL), 3), g("Throttle"), g("Speed")
    decel = -an._smooth(g("LongAccel"), 5) / an.G
    absa = f.get("BrakeABSactive")[s:e].astype(bool) if f.has("BrakeABSactive") else np.zeros(e - s, bool)
    steer = np.degrees(an._smooth(g("SteeringWheelAngle"), 5))
    out = []
    presses = runs(brk > 0.05)
    for k, (a, b) in enumerate(presses):
        if b - a < 0.4 * hz or v[a] < 15:
            continue
        # The next press, if it is part of this stop; a foot bouncing off the pedal (under 10 %) is not one.
        nxt = presses[k + 1] if k + 1 < len(presses) else None
        again = (nxt is not None and nxt[0] - b <= REJOIN_S * hz and v[nxt[0]] <= v[b - 1] + 0.5
                 and brk[nxt[0]:nxt[1]].max() >= 0.10)
        p = brk[a:b]
        peak = p.max()
        hit = np.flatnonzero(p >= 0.9 * peak)
        held = np.flatnonzero(p >= 0.7 * peak)
        h0, h1 = a + hit[0], a + held[-1]  # hold: first at 90 % of peak until the pedal leaves 70 %
        before = np.flatnonzero(thr[max(0, a - 2 * int(hz)):a] > 0.05)
        ev = {
            "t": float(a / hz),
            "dist_m": float(f.get("LapDist")[s + a]),
            "entry_kmh": float(v[a] * an.KMH),
            "hesitation_s": float((2 * int(hz) - 1 - before[-1]) / hz) if len(before) and a >= 2 * hz else None,
            "attack_s": float(hit[0] / hz),
            "peak_pedal": float(peak),
            "hunting_hz": reversals(brk[h0:h1 + 1], hz, 0.3) / max((h1 - h0) / hz, 0.2),
            "decel_hold": float(decel[h0:h1 + 1].mean() / max(decel[a:b].max(), 0.1)),
            "abs_dwell_s": float(absa[a:b].sum() / hz),
            "release_s": float((b - h1) / hz),
            "release_over_min_kmh": float((v[b - 1] - v[b - 1:min(len(v), b + 2 * int(hz))].min()) * an.KMH),
            "repress": float(again),
            "release_jerk_hz": reversals(brk[h1:b], hz, 0.3) / max((b - h1) / hz, 0.2),
            "steer_corr_hz": reversals(steer[a:b], hz, 20) / ((b - a) / hz),
        }
        # Response to going over: each ABS episode confirmed over 3 ticks (as the cue confirms it),
        # until the pedal is 3 % below where it was, or ABS lets go by itself.
        reactions = []
        for x, y in runs(absa[a:b]):
            if y - x < 3:
                continue
            x += a
            eased = np.flatnonzero(brk[x:b] <= brk[x] - 0.03)
            reactions.append((eased[0] if len(eased) else b - x) / hz)
        ev["abs_reaction_s"] = float(np.median(reactions)) if reactions else None
        out.append(ev)
    return out


def compare(rows: list[dict], key: str, reps: int, rng) -> dict:
    """Lap means, then on - off: plain, and with a linear lap trend taken out (OLS)."""
    laps = sorted({r["lap"] for r in rows})
    y, on, n = [], [], []
    for l in laps:
        vals = [r[key] for r in rows if r["lap"] == l and r[key] is not None]
        if vals:
            y.append(np.mean(vals)); on.append(next(r["on"] for r in rows if r["lap"] == l)); n.append(l)
    y, on, n = np.array(y), np.array(on, bool), np.array(n, float)
    if on.sum() < ab.MIN_LAPS or (~on).sum() < ab.MIN_LAPS:
        return {"plain": None, "detrended": None}

    def est(idx):
        yy, oo, nn = y[idx], on[idx], n[idx]
        if oo.all() or not oo.any():
            return np.nan, np.nan
        plain = yy[oo].mean() - yy[~oo].mean()
        X = np.c_[np.ones(len(yy)), nn, oo]
        coef = np.linalg.lstsq(X, yy, rcond=None)[0] if np.linalg.matrix_rank(X) == 3 else [np.nan] * 3
        return plain, coef[2]

    on_i, off_i = np.flatnonzero(on), np.flatnonzero(~on)
    boot = np.array([est(np.r_[rng.choice(on_i, len(on_i)), rng.choice(off_i, len(off_i))]) for _ in range(reps)])
    p, d = est(np.arange(len(y)))
    ci = lambda col: [an.r(x, 4) for x in np.nanpercentile(boot[:, col], [2.5, 97.5])]  # noqa: E731
    return {"plain": an.r(p, 4), "plain_ci95": ci(0), "detrended": an.r(d, 4), "detrended_ci95": ci(1),
            "off_mean": an.r(y[~on].mean(), 4), "on_mean": an.r(y[on].mean(), 4),
            "per_lap": [[int(a), bool(b), an.r(c, 4)] for a, b, c in zip(n, on, y)]}


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--ab-dir", type=Path, default=ab.DEFAULT_AB)
    sim.add_argument(ap)
    ap.add_argument("--telemetry-dir", "--ibt-dir", type=Path, default=sim.DEFAULT_DIR)
    ap.add_argument("--out", type=Path, required=True)
    ap.add_argument("--warmup-laps", type=int, default=2)
    ap.add_argument("--reps", type=int, default=2000)
    a = ap.parse_args()

    logs = ab.read_logs(a.ab_dir)
    cars = {log["car"] for log in logs}
    rows = []
    for path in sorted(a.telemetry_dir.glob(sim.PATTERN)):
        if not sim.is_car(path, cars):
            continue
        try:
            sess = an.Session(sim.Reader(path))
        except Exception:
            continue
        hit = ab.match(sess, logs)
        if not hit:
            continue
        _, cue = hit
        for l in sess.laps:
            if (l.complete and not (l.out_lap or l.in_lap or l.superseded) and l.number in cue
                    and l.number > a.warmup_laps):
                for ev in events(sim.tel(sess), l):
                    rows.append({"session": path.stem, "lap": l.number, "on": cue[l.number],
                                 "clean": l.clean, **ev})
    if not rows:
        sys.exit("No matched laps.")
    a.out.mkdir(parents=True, exist_ok=True)
    with (a.out / "events.csv").open("w", newline="", encoding="utf-8") as fh:
        w = csv.DictWriter(fh, fieldnames=list(rows[0]))
        w.writeheader()
        w.writerows(rows)

    rng = np.random.default_rng(1)
    result = {}
    for session in sorted({r["session"] for r in rows}):
        sr = [r for r in rows if r["session"] == session]
        result[session] = {"events": {"on": sum(r["on"] for r in sr), "off": sum(not r["on"] for r in sr)},
                           "metrics": {}}
        print(f"\n{session}: {result[session]['events']['on']} events on, {result[session]['events']['off']} off")
        print(f"  {'metric':<21} {'off':>7} {'on':>7} {'on-off':>8} {'95% CI':>17} {'detrended':>10} {'95% CI':>17}")
        for key, unit, better, meaning in METRICS:
            c = compare(sr, key, a.reps, rng)
            c.update(unit=unit, better=better, meaning=meaning)
            result[session]["metrics"][key] = c
            if c["plain"] is None:
                print(f"  {key:<21} not enough laps")
                continue
            print(f"  {key:<21} {c['off_mean']:>7.3f} {c['on_mean']:>7.3f} {c['plain']:>+8.3f} "
                  f"[{c['plain_ci95'][0]:+.3f},{c['plain_ci95'][1]:+.3f}] {c['detrended']:>+10.3f} "
                  f"[{c['detrended_ci95'][0]:+.3f},{c['detrended_ci95'][1]:+.3f}]")
    (a.out / "behaviour.json").write_text(json.dumps(result, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
