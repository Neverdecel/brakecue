# BrakeCue

**Feel how close you are to the grip limit, through your brake pedal.**

BrakeCue is a free SimHub plugin for sim racers with a haptic brake pedal. It reads the sim's telemetry, learns your car's braking limit afresh every session, and tells you by rhythm whether to press on, hold or ease off. It is tuned to be easy to read through your foot, not to be realistic.

> **Status: early (0.2).** Please read this before you install:
> - It is developed and driven on **one rig with Simagic pedals**. Other pedals, shakers and cars need more testing.
> - It is **not shown to make you faster**. The A/B test so far is three sessions by one driver, and only one of them had enough clean laps to compare corner times. The result (95 % interval -0.12 to +0.03 s per corner) includes no effect at all. [Details](docs/benefit.md).
> - The installer is **not code-signed**, so Windows SmartScreen may warn about it.
> - **Nothing is sent anywhere.** Telemetry is off, and no server exists to receive it. [Details](TELEMETRY.md).

## What you feel

| You are | You feel | It means |
|---|---|---|
| pressing the brake | pulses that speed up | you are getting close to the limit |
| at the limit | a steady buzz | hold it here |
| releasing (trail braking) | a double pulse | too much pedal for this speed: ease off |
| past the limit | a low thump | the wheels locked, or ABS has been working too long |

![Diagram of one made-up stop: as the brake pedal rises to the grip limit, the vibration goes from pulses that speed up to a steady buzz, then a low thump past the limit, and double pulses while releasing](docs/images/signals.png)

*A made-up stop, drawn from the plugin's own code at default settings. Not recorded driving.*

Below the limit the pedal stays silent. In a car with ABS, a touch of ABS plays the steady buzz, because brushing it is part of fast braking. The [design rules](docs/design.md) explain why it works this way.

There is also an optional **brake-point coach**, off by default: a short tap where to brake for the next corner. It is a training aid, best used solo.

## What you need

- Windows with [SimHub](https://www.simhubdash.com/)
- One of these four sims:

| Sim | Good to know |
|---|---|
| iRacing | |
| RaceRoom | |
| Forza Motorsport (2023) | Switch on *Data Out* in the game. It reports no ABS, so every car is treated as having none, and the coach does not work. |
| Assetto Corsa EVO | |

- A way to feel it at the brake pedal:
  - **Simagic haptic pedals** (P1000, P2000, P700, P500): what BrakeCue is developed on.
  - **A bass shaker or other transducer on the brake pedal**: should work, but is [untested](docs/haptic-setup.md#other-pedals-and-bass-shakers).

  Either way, you copy a ready-made effect from the BrakeCue page and paste it in SimHub. The [setup guide](docs/haptic-setup.md) has the steps.

Other sims are not supported. [Sim support](docs/sim-support.md) lists what BrakeCue reads from each one.

## Install

1. Download `BrakeCueSetup-0.2.0.exe` from the [Releases page](https://github.com/Neverdecel/brakecue/releases). If v0.2.0 is not listed there yet, you can [build the installer yourself](docs/building.md).
2. Check the file. In PowerShell, in your download folder:

   ```powershell
   Get-FileHash .\BrakeCueSetup-0.2.0.exe -Algorithm SHA256
   ```

   The result should match the SHA-256 in the release notes. If it does not, don't run the file.
3. Run it. You don't need admin rights. If SmartScreen warns, choose *More info → Run anyway*.
4. The installer finds SimHub, offers to close it and copies the plugin. It does not change your pedal settings.
5. When SimHub starts again and asks whether to enable BrakeCue, say yes.
6. **Add the brake effect**: on the BrakeCue page press *Copy effect*, then choose *Paste effect* at the effects of your pedals, and take other effects off the brake. The [setup guide](docs/haptic-setup.md) has the steps. Without the effect you feel nothing.

To update, run the newer installer. To remove BrakeCue, run it again and choose *Uninstall*, or use Windows *Apps*. The effect you added stays in SimHub until you delete it. More in the [install guide](docs/install.md).

## First drive

1. Open *BrakeCue* in SimHub's left menu. On Simagic haptic pedals, *Status* should say *Ready*. If not, it says what to change. With other hardware it cannot check this.
2. Set *Buzz strength* and *Thump strength* to about 20: both start at 100.
3. Press *Test approach*, *Test ease off* and *Test thump* to learn the signals. They work outside a game too, except on bass shakers.
4. Drive a car you know well. Raise the strength until the buzz is clear but not tiring.
5. Give it a few corners. BrakeCue relearns the limit every session and adapts as grip changes.

![The top of the BrakeCue settings page, rendered from the plugin's code and not a screenshot: Status says Ready, Feel has four test buttons and two strengths, and Live shows example values](docs/images/settings-page.png)

*Rendered from the plugin's code, not a screenshot. The profile, car and live values are examples, and colours and font differ in SimHub.*

The pedal is always silent in the pit lane and below about 29 km/h.

## Documentation

| Topic | |
|---|---|
| Setting up | [Install](docs/install.md) · [Haptic setup](docs/haptic-setup.md) · [Settings page](docs/settings.md) · [Sim support](docs/sim-support.md) |
| How it works | [Design rules](docs/design.md) · [How it works](docs/how-it-works.md) · [SimHub properties and actions](docs/properties.md) |
| Evidence and data | [Does it make you faster?](docs/benefit.md) · [Recordings and replay](docs/recordings.md) · [Telemetry](docs/telemetry.md) |
| Development | [Building and project layout](docs/building.md) · [Changelog](CHANGELOG.md) · [Security](SECURITY.md) |

Everything is listed in the [documentation index](docs/index.md).

## Help out

Reports from other pedals, shakers and cars are especially useful. If a cue felt wrong, [open an issue](https://github.com/Neverdecel/brakecue/issues/new/choose) and attach that session's recording. [CONTRIBUTING.md](CONTRIBUTING.md) says where to find it.

BrakeCue is a hobby project maintained by [@Neverdecel](https://github.com/Neverdecel). It is not affiliated with SimHub, Simagic or any of the sims.

## License

[MIT](LICENSE)
