# Security policy

## Supported versions

| Version | Supported |
|---|---|
| 0.2.x | yes |
| older | no |

BrakeCue is a hobby project. Fixes go into the newest version, and a reply can take a few days.

## Reporting a vulnerability

Please report it privately, not in a public issue:

1. Open the repository's [Security tab](https://github.com/Neverdecel/brakecue/security).
2. Choose **Advisories**, then **Report a vulnerability**.

Say which version you use, what an attacker could do, and how to reproduce it. Leave out personal data and anything that is not yours to share.

If there is no **Report a vulnerability** button, open an issue that only asks for a private way to report. Do not put details in it.

## What is useful to know

- **The installer** runs without admin rights. It copies the plugin into the SimHub folder and does not change SimHub's device files. There is one exception: uninstalling undoes the pedal setup that a development build from before 0.2.0 made, after a backup. It is not code-signed, so check its SHA-256 against the release notes ([how](docs/install.md#check-the-download)).
- **Telemetry** is off. No telemetry server is deployed and the endpoint in the code is empty, so this version sends nothing. The code for the server is in `telemetry/`, and reports about it are welcome too.
- **Recordings** of your braking stay on your PC, in SimHub's `PluginsData\Common\BrakeCue` folder.

Problems in SimHub, a sim or pedal firmware belong with their makers.
