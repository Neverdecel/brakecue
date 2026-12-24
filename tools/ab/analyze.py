"""BrakeCue A/B analysis: splits the sim's telemetry laps by the plugin's A/B log and compares cue on vs off.

Measurement is the sim's own telemetry (RaceRoom .r3t read with raceroom-mcp's analysis code, or
iRacing .ibt with iracing-mcp's, see sim.py), never BrakeCue's recordings: the product is not
allowed to grade itself.

    <raceroom-mcp>\\.venv\\Scripts\\python tools\\ab\\analyze.py --out ab-results\\<run>
    <iracingmcp>\\.venv\\Scripts\\python tools\\ab\\analyze.py --sim iracing --out ab-results\\<run>

Every effect is "on minus off", computed per session and corner (so a fast track never lands in
one condition only) and then averaged with each session-corner cell weighted equally. The 95 %
intervals come from a bootstrap that resamples laps within each session and condition.
"""

from __future__ import annotations

import argparse
import csv
import json
import sys
from collections import defaultdict
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sim  # noqa: E402
from sim import an  # noqa: E402

DEFAULT_AB = Path(r"C:\Program Files (x86)\SimHub\PluginsData\Common\BrakeCue\ABTest")

# (name, unit, better, laps): better is "lower", "higher" or None when either way can be right.
# Pace is compared on clean laps only. Mistakes are counted on every flying lap: a lockup that ends
# in the gravel makes the lap unclean, and dropping it would hide exactly what the cue prevents.
# Primary outcomes are fixed before any data is seen; everything else is secondary.
# v1/v2 (until 2026-10-22): corner time and front lockups. From v3 on, brake point and braking time
# join them: across the first three sessions braking later and shorter in the same corner went with
# a faster corner in every car, while how hard the driver braked did not (see tools/ab/README.md).
PRIMARY = ("corner_time_s", "front_lock_m", "brake_point_m", "brake_time_s")
MIN_LAPS = 3  # per condition and session, for a session to count
CORNER_METRICS = [
    ("corner_time_s", "s", "lower", "clean"),
    ("front_lock_m", "m", "lower", "all"),
    ("min_speed_kmh", "km/h", "higher", "clean"),
    ("brake_time_s", "s", "lower", "clean"),
    ("mean_decel_g", "g", "higher", "clean"),
    ("decel_use", "share", "higher", "clean"),
    ("brake_point_m", "m", "higher", "clean"),  # later; it held minimum speed in the first sessions
    ("abs_m", "m", None, "all"),
]
SPREAD_METRICS = [  # lap-to-lap SD within a session-corner cell
    ("corner_time_s", "s", "lower", "clean"),
    ("brake_point_m", "m", "lower", "clean"),
    ("min_speed_kmh", "km/h", "lower", "clean"),
]
LAP_METRICS = [
    ("lap_time_s", "s", "lower", "clean"),
    ("lockup_m", "m", "lower", "all"),
    ("incidents", "x", "lower", "all"),
    ("off_track_m", "m", "lower", "all"),
    ("abs_s", "s", None, "all"),
]


def read_logs(ab_dir: Path) -> list[dict]:
    logs = []
    for p in sorted(ab_dir.glob("*.csv")):
        with p.open(newline="", encoding="utf-8") as fh:
            rows = list(csv.DictReader(fh))
        if rows:
            logs.append({"file": p.name, "car": rows[0]["car"], "track": rows[0]["track"],
                         "laps": {(int(x["session_num"]), int(x["lap"])): (float(x["session_time"]), x["cue"] == "on")
                                  for x in rows}})
    return logs


def match(sess: an.Session, logs: list[dict], tol=1.0):
    """The log whose lap switches line up with this file's lap starts, as {lap number: cue on}."""
    f = sim.tel(sess)
    snum = sim.session_num(f)
    t = f.get("SessionTime")
    best, best_hits = None, 0
    for log in logs:
        cue, hits = {}, 0
        for lap in sess.laps:
            key = (int(snum[lap.start]), lap.number)
            if key in log["laps"]:
                logged_t, on = log["laps"][key]
                if abs(float(t[lap.start]) - logged_t) <= tol:
                    hits += 1
                    cue[lap.number] = on
        if hits > best_hits:
            best, best_hits = (log, cue), hits
    return best if best_hits >= 3 else None


def corner_rows(sess: an.Session, lap: an.Lap, corners: list[an.Corner]) -> list[dict]:
    """The MCP's corner metrics plus the braking phase: how long and how hard."""
    fr = sess.frame(lap, an._available(sess, ["Brake", "LongAccel", "Speed"]))
    dist, t, brk = fr["dist"], fr["time"], fr["Brake"]
    decel = -an._smooth(fr["LongAccel"], 5) / an.G
    out = []
    for m in an.corner_metrics(sess, lap, corners):
        c = corners[m["corner"] - 1]
        s, a = np.searchsorted(dist, [c.start_m, m["apex_m"]])
        on = np.flatnonzero((brk[s:a + 1] > 0.05) & (fr["Speed"][s:a + 1] > 10)) + s
        if len(on) < 5:
            continue  # flat or lift-only corner: nothing for a brake cue to do
        out.append({
            "corner": m["corner"],
            "corner_time_s": m["segment_time_s"],
            "front_lock_m": m.get("front_lock_m", 0) or 0,
            "min_speed_kmh": m["min_speed"],
            "brake_point_m": m["brake_point_m"],
            "abs_m": m.get("abs_active_m") or 0,
            "brake_time_s": float(t[on[-1]] - t[on[0]]),
            "mean_decel_g": float(decel[on].mean()),
            "_peak_decel_g": float(decel[on].max()),
            "_decel": decel[on],
            "off_track_m": m.get("off_track_m", 0),
            "traffic": "traffic" in m,
        })
    return out


def load(telemetry_dir: Path, logs: list[dict], warmup: int):
    laps, corners = [], []
    cars = {log["car"] for log in logs}
    for path in sorted(telemetry_dir.glob(sim.PATTERN)):
        if not sim.is_car(path, cars):  # reading the others is wasted time
            continue
        try:
            sess = an.Session(sim.Reader(path))
        except Exception as e:  # a truncated file must not stop the analysis
            print(f"skip {path.name}: {e}", file=sys.stderr)
            continue
        hit = match(sess, logs)
        if not hit:
            continue
        log, cue = hit
        flying = [l for l in sess.laps if l.complete and not (l.out_lap or l.in_lap or l.race_start or l.superseded)
                  and l.number in cue and l.number > warmup]
        clean = [l for l in flying if l.clean]
        if not clean or len({cue[l.number] for l in flying}) < 2:
            print(f"{path.name}: needs flying laps in both conditions, left out", file=sys.stderr)
            continue
        ref = min(clean, key=lambda l: l.time)
        cs = sess.corners(ref)
        sid = path.stem
        print(f"{path.name}: {len(flying)} flying laps ({sum(cue[l.number] for l in flying)} on), "
              f"{len(clean)} clean, {len(cs)} corners", file=sys.stderr)
        for l in flying:
            rows = corner_rows(sess, l, cs)
            summary = an.lap_summary(sess, l)
            laps.append({"session": sid, "car": sim.tel(sess).car_name, "track": sim.tel(sess).track_name,
                         "lap": l.number, "on": cue[l.number], "clean": l.clean, "lap_time_s": l.time,
                         "incidents": l.incidents,
                         "lockup_m": sum(r["front_lock_m"] for r in rows),
                         "abs_s": summary.get("abs_active_s", 0),
                         "off_track_m": sum(r["off_track_m"] for r in rows),
                         "traffic": any(r["traffic"] for r in rows)})
            for r in rows:
                corners.append({"session": sid, "lap": l.number, "on": cue[l.number], "clean": l.clean, **r})
    # Share of the braking phase spent near the limit: decel above 90 % of the best this corner saw
    # in the session, in either condition, so the yardstick is the same for both.
    peak = defaultdict(list)
    for c in corners:
        if c["clean"]:  # a spin is not a better brake
            peak[(c["session"], c["corner"])].append(c["_peak_decel_g"])
    for c in corners:
        ref = np.percentile(peak.get((c["session"], c["corner"]), [c["_peak_decel_g"]]), 95)
        c["decel_use"] = float((c.pop("_decel") >= 0.9 * ref).mean())
        del c["_peak_decel_g"]
    return laps, corners


class Effects:
    """On-minus-off per cell, averaged over cells, with a lap-resampling bootstrap."""

    def __init__(self, rows: list[dict], cell_keys: tuple[str, ...], reps: int, seed: int):
        # With one or two laps a side, resampling has nothing to vary and the interval collapses
        # to a point that looks like certainty. Such sessions are left out instead.
        per_side = defaultdict(set)
        for r in rows:
            per_side[(r["session"], r["on"])].add(r["lap"])
        keep = {s for (s, _) in list(per_side)
                if min(len(per_side.get((s, True), ())), len(per_side.get((s, False), ()))) >= MIN_LAPS}
        rows = [r for r in rows if r["session"] in keep]
        self.rows = rows
        self.sessions = len(keep)
        lap_ids = sorted({(r["session"], r["lap"]) for r in rows})
        lap_index = {k: i for i, k in enumerate(lap_ids)}
        cells = sorted({tuple(r[k] for k in cell_keys) for r in rows})
        cell_index = {k: i for i, k in enumerate(cells)}
        self.lap_of = np.array([lap_index[(r["session"], r["lap"])] for r in rows])
        self.cell_of = np.array([cell_index[tuple(r[k] for k in cell_keys)] for r in rows])
        self.on = np.array([r["on"] for r in rows])
        self.n_cells = len(cells)
        # Bootstrap weights: laps redrawn within each session and condition.
        rng = np.random.default_rng(seed)
        on_of_lap = {}
        for r in rows:
            on_of_lap[lap_index[(r["session"], r["lap"])]] = r["on"]
        groups = defaultdict(list)
        for (s, _), i in lap_index.items():
            groups[(s, on_of_lap[i])].append(i)
        self.weights = np.zeros((reps + 1, len(lap_ids)))
        self.weights[0] = 1.0  # row 0 is the point estimate
        for idx in groups.values():
            idx = np.array(idx)
            self.weights[1:, idx] = rng.multinomial(len(idx), np.full(len(idx), 1 / len(idx)), size=reps)

    def _cell_means(self, x: np.ndarray, mask: np.ndarray) -> np.ndarray:
        w = self.weights[:, self.lap_of[mask]]
        num = np.zeros((len(w), self.n_cells))
        den = np.zeros((len(w), self.n_cells))
        np.add.at(num.T, self.cell_of[mask], (w * x[mask]).T)
        np.add.at(den.T, self.cell_of[mask], w.T)
        with np.errstate(invalid="ignore", divide="ignore"):
            return num / den, den

    def mean_diff(self, key: str) -> dict:
        if not self.rows:
            return self._summarise(None, None)
        x = np.array([np.nan if r[key] is None else r[key] for r in self.rows], float)
        ok = np.isfinite(x)
        m_on, _ = self._cell_means(x, ok & self.on)
        m_off, _ = self._cell_means(x, ok & ~self.on)
        return self._summarise(m_on - m_off, m_off)

    def sd_diff(self, key: str) -> dict:
        if not self.rows:
            return self._summarise(None, None)
        x = np.array([np.nan if r[key] is None else r[key] for r in self.rows], float)
        ok = np.isfinite(x)
        sds = []
        for cond in (self.on, ~self.on):
            m, den = self._cell_means(x, ok & cond)
            m2, _ = self._cell_means(x * x, ok & cond)
            with np.errstate(invalid="ignore"):
                var = (m2 - m * m) * den / np.maximum(den - 1, 1)  # unbiased, bootstrap-weighted
            sds.append(np.sqrt(np.maximum(var, 0)))
        return self._summarise(sds[0] - sds[1], sds[1])

    def _summarise(self, d: np.ndarray, base: np.ndarray) -> dict:
        if not self.rows:
            return {"on_minus_off": None, "ci95": [None, None], "sessions": 0, "_boot": None}
        est = np.nanmean(d, axis=1)
        b = np.nanmean(base, axis=1)
        lo, hi = np.nanpercentile(est[1:], [2.5, 97.5])
        return {"on_minus_off": est[0], "ci95": [lo, hi], "off_mean": b[0],
                "relative": est[0] / b[0] if b[0] else None,
                "cells": int(np.isfinite(d[0]).sum()), "sessions": self.sessions,
                "_boot": est[1:]}


def verdict(e: dict, better: str | None) -> str:
    lo, hi = e["ci95"]
    if lo is None:
        return f"not enough data (needs {MIN_LAPS}+ laps per condition in a session)"
    if better is None:
        return "change" if lo > 0 or hi < 0 else "no clear change"
    good = hi < 0 if better == "lower" else lo > 0
    bad = lo > 0 if better == "lower" else hi < 0
    return "better with BrakeCue" if good else "worse with BrakeCue" if bad else "no clear difference"


def finish(e: dict, name: str, unit: str, better: str | None, laps: str, primary=False) -> dict:
    boot = e.pop("_boot")
    if better and boot is not None:
        e["p_on_better"] = float(((boot < 0) if better == "lower" else (boot > 0)).mean())
    e.update(metric=name, unit=unit, better=better, laps=laps, primary=primary, verdict=verdict(e, better))
    return {k: an.r(v, 4) if isinstance(v, float) else [an.r(x, 4) for x in v] if k == "ci95" else v
            for k, v in e.items()}


def write_csv(path: Path, rows: list[dict]):
    if not rows:
        return
    with path.open("w", newline="", encoding="utf-8") as fh:
        w = csv.DictWriter(fh, fieldnames=list(rows[0]))
        w.writeheader()
        w.writerows(rows)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--ab-dir", type=Path, default=DEFAULT_AB, help="the plugin's ABTest folder")
    sim.add_argument(ap)
    ap.add_argument("--telemetry-dir", "--ibt-dir", type=Path, default=sim.DEFAULT_DIR, help="the sim's telemetry files")
    ap.add_argument("--out", type=Path, required=True)
    ap.add_argument("--warmup-laps", type=int, default=2, help="laps at the start of a session left out")
    ap.add_argument("--include-traffic", action="store_true", help="keep laps with a car within 15 m")
    ap.add_argument("--reps", type=int, default=2000)
    ap.add_argument("--seed", type=int, default=1)
    ap.add_argument("--only", default="", help="only telemetry files whose name contains this, e.g. one cue version's sessions")
    a = ap.parse_args()

    logs = read_logs(a.ab_dir)
    if not logs:
        sys.exit(f"No A/B logs in {a.ab_dir}")
    laps, corners = load(a.telemetry_dir, logs, a.warmup_laps)
    laps = [l for l in laps if a.only in l["session"]]
    corners = [c for c in corners if a.only in c["session"]]
    if not a.include_traffic:
        busy = {(l["session"], l["lap"]) for l in laps if l["traffic"]}
        laps = [l for l in laps if (l["session"], l["lap"]) not in busy]
        corners = [c for c in corners if (c["session"], c["lap"]) not in busy]
    if not laps:
        sys.exit(f"No {sim.PATTERN} file in {a.telemetry_dir} matched an A/B log. Was the sim's telemetry being "
                 "recorded (RaceRoom: raceroom-mcp's recorder; iRacing: disk telemetry, Alt+L)?")

    a.out.mkdir(parents=True, exist_ok=True)
    write_csv(a.out / "laps.csv", laps)
    write_csv(a.out / "corners.csv", corners)

    def effects(rows, cell):
        return {"all": Effects(rows, cell, a.reps, a.seed),
                "clean": Effects([x for x in rows if x["clean"]], cell, a.reps, a.seed)}
    ce = effects(corners, ("session", "corner"))
    le = effects(laps, ("session",))
    results = {
        "sessions": sorted({(l["session"], l["car"], l["track"]) for l in laps}),
        "laps": {"on": sum(l["on"] for l in laps), "off": sum(not l["on"] for l in laps),
                 "clean_on": sum(l["on"] and l["clean"] for l in laps),
                 "clean_off": sum(not l["on"] and l["clean"] for l in laps)},
        "braking_corners": ce["all"].n_cells if ce["all"].rows else 0,
        "corner": [finish(ce[s].mean_diff(k), k, u, b, s, k in PRIMARY) for k, u, b, s in CORNER_METRICS],
        "consistency_sd": [finish(ce[s].sd_diff(k), k, u, b, s) for k, u, b, s in SPREAD_METRICS],
        "lap": [finish(le[s].mean_diff(k), k, u, b, s) for k, u, b, s in LAP_METRICS],
        "method": {"warmup_laps": a.warmup_laps, "traffic_laps_dropped": not a.include_traffic,
                   "bootstrap_reps": a.reps, "primary": PRIMARY,
                   "effect": "on minus off, per session-corner cell, cells weighted equally"},
    }
    results["sessions"] = [dict(zip(("session", "car", "track"), s)) for s in results["sessions"]]
    (a.out / "results.json").write_text(json.dumps(results, indent=2), encoding="utf-8")

    n = results["laps"]
    print(f"\n{n['on']} laps on ({n['clean_on']} clean), {n['off']} off ({n['clean_off']} clean), "
          f"{len(results['sessions'])} sessions, {results['braking_corners']} braking corners")
    for group in ("corner", "consistency_sd", "lap"):
        print(f"\n{group}")
        for e in results[group]:
            star = "*" if e["primary"] else " "
            if e["on_minus_off"] is None:
                print(f" {star}{e['metric']:<16} {e['verdict']}")
                continue
            print(f" {star}{e['metric']:<16} {e['on_minus_off']:>+9.3f} {e['unit']:<5} "
                  f"[{e['ci95'][0]:+.3f}, {e['ci95'][1]:+.3f}]  {e['verdict']}")


if __name__ == "__main__":
    main()
