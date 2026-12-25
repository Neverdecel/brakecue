# Does it make you faster?

[Documentation index](index.md)

Not shown yet. `tools/ab` switches the cue on and off in random blocks of laps and compares the sim's own telemetry; `ab-results` holds the output. So far that is three sessions in three GT3 cars by one driver, all on 2026-10-22. Pooled, corner time was 0.05 s lower with the cue, but the 95 % interval (-0.12 to +0.03 s) includes no effect at all. One of the three sessions, the Porsche at Zandvoort, was faster on its own. The cue has changed since. [tools/ab/README.md](../tools/ab/README.md) has the method and its limits.

## How much of that is evidence

- The analysis needs at least three clean laps per condition in a session. For corner time only the Porsche session has them, so the pooled figure and its interval rest on **that one session** (`"sessions": 1` in [`all-w0/results.json`](../ab-results/all-w0/results.json)). The two Mugello sessions do not contribute to it.
- The Porsche session's own result (-0.042 s, 95 % interval -0.075 to -0.0035 s) leaves out two warm-up laps and laps in traffic. The pooled run keeps those laps, and there the interval includes zero.
- Front lockup distance, the other primary outcome, does use all three sessions and shows no clear difference (-0.01 m, -0.13 to +0.10 m).
- The driver could feel whether the cue was on, and one driver is a case study.

Treat BrakeCue as unproven for lap time.
