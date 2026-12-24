"""Draws the car/track combos for an A/B run, so the choice of tracks can't favour the cue.

    python tools\\ab\\plan.py combos.json --sessions 8 --seed 2026

combos.json lists what you own: {"cars": ["BMW M4 GT3 EVO", ...], "tracks": ["Mugello GP", ...]}.
Publish the seed with the results: anyone can redraw the same plan.
"""

import argparse
import json
import random
from pathlib import Path

ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
ap.add_argument("combos", type=Path)
ap.add_argument("--sessions", type=int, default=8)
ap.add_argument("--seed", type=int, required=True)
a = ap.parse_args()

c = json.loads(a.combos.read_text(encoding="utf-8"))
rng = random.Random(a.seed)
pairs = [(car, track) for car in c["cars"] for track in c["tracks"]]
plan = rng.sample(pairs, min(a.sessions, len(pairs)))
for i, (car, track) in enumerate(plan, 1):
    print(f"{i:>2}. {car:<28} {track}")
