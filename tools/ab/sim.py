"""Which sim's own telemetry the A/B tools read, and the code that reads it.

RaceRoom (the default): .r3t files recorded by raceroom-mcp, read with its analysis code.
iRacing: .ibt files, read with iracing-mcp. Pick with --sim on any of the tools. The two analysis
modules are the same code ported, so everything past this file is shared.
"""

from __future__ import annotations

import sys
from pathlib import Path

import numpy as np

NAMES = ("raceroom", "iracing")
_REPOS = Path(__file__).resolve().parents[3]


def _chosen() -> str:
    # Read before argparse runs: the choice decides what can be imported at all.
    for i, a in enumerate(sys.argv):
        if a == "--sim" and i + 1 < len(sys.argv):
            return sys.argv[i + 1]
        if a.startswith("--sim="):
            return a.split("=", 1)[1]
    return "raceroom"


NAME = _chosen()
if NAME == "raceroom":
    sys.path.insert(0, str(_REPOS / "raceroom-mcp" / "src"))
    from raceroom_mcp import analysis as an  # noqa: E402
    from raceroom_mcp.r3t import R3T as Reader  # noqa: E402

    PATTERN = "*.r3t"
    DEFAULT_DIR = Path.home() / "Documents" / "RaceRoom Telemetry"
    PEDAL = "BrakeRaw"  # "Brake" is what is left after ABS
elif NAME == "iracing":
    sys.path.insert(0, str(_REPOS / "iracingmcp" / "src"))
    from iracing_mcp import analysis as an  # noqa: E402
    from iracing_mcp.ibt import IBT as Reader  # noqa: E402

    PATTERN = "*.ibt"
    DEFAULT_DIR = Path.home() / "Documents" / "iRacing" / "telemetry"
    PEDAL = "Brake"
else:
    sys.exit(f"--sim must be one of {', '.join(NAMES)}")


def add_argument(ap) -> None:
    ap.add_argument("--sim", choices=NAMES, default="raceroom", help="whose telemetry files to read")


def tel(sess):
    """The telemetry file behind a session."""
    return sess.tel if hasattr(sess, "tel") else sess.ibt


def session_num(f) -> np.ndarray:
    return f.get("SessionNum") if f.has("SessionNum") else np.zeros(len(f), int)


def is_car(path: Path, cars: set[str]) -> bool:
    """Whether a telemetry file is of one of the cars the A/B logs name, without reading its data."""
    if NAME == "iracing":
        # iRacing names files "<car>_<track> <date>.ibt", and the log has the same car path.
        return any(path.name.startswith(c + "_") for c in cars)
    # RaceRoom: the log has SimHub's car id, "<model id>,<name>"; the file header has the model id.
    try:
        model = str(Reader(path).car.get("model_id"))
    except Exception:
        return False
    return any(c.split(",")[0].strip() == model for c in cars)
