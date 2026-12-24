# Telemetry

> **Not in use yet.** No server is deployed, so the current version does not ask for consent and sends nothing. This page describes what will be sent, and only if you say yes, once it is switched on.

BrakeCue can send its braking-zone recordings so the cue can be improved from real driving, without anyone having to write a bug report. Nothing is sent unless you say yes, either in the installer or on the settings page. You can switch it off or have your data deleted at any time.

## What is sent

One file per session, sent after the session ends (on a session change, when the sim closes, or when SimHub exits):

| Part | Contents |
|---|---|
| `zones.csv` | One line per braking zone: start, duration, entry and exit speed, peak pedal and decel, ABS time, score, whether it was learned from and why not, grip factor, times the pedal was pressed. |
| `samples.csv` | Every tick inside a braking zone: pedal, speed, decel, the sim's ABS flag, and what the cue did (closeness, signal, haptic level, learned limit). |
| `flags.csv` | Zones you marked with the *FlagZone* button as "felt wrong". |
| `meta` | Sim, car, track, session type (practice / qualify / race), start and end time, BrakeCue, SimHub and Windows version, haptic device type, whether the pedal setup checked out, settings you changed from the defaults, BrakeCue errors, and a random install ID. |

**Not sent:** your name, your sim account or customer ID, the sim's session or subsession IDs, results, lap times, other drivers, SimHub profile names, file paths, or anything outside BrakeCue. The install ID is random. It is not derived from your PC, and it only exists to group your sessions and to delete them on request.

Telemetry outside braking zones is not recorded at all.

## Where it goes

It goes to a Cloudflare Worker (`telemetry/` in this repository) and is stored in Cloudflare R2 with EU data jurisdiction. Only the BrakeCue developer can read it, using an admin token.

## Your controls

- **Switch off**: settings page → *Telemetry*. Files waiting to be sent are deleted immediately.
- **Delete my data**: settings page → *Delete my data*. Everything sent from this install is removed from the server, and telemetry is switched off. If you opt in again later, you get a new install ID.
- Files waiting to be sent are kept in `SimHub\PluginsData\Common\BrakeCue\Outbox` (up to 50 MB, oldest dropped first) and can be inspected there. They are gzipped JSON.
