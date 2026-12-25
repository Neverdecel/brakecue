# How the images are made

[Documentation index](../../index.md)

The images in `docs/images/` are renders. They are not screenshots, and no driving was recorded for them.

| Image | Source | Taken from the code |
|---|---|---|
| `settings-page.png` | `settings-page.html` | Labels, order and layout of `SettingsControl.xaml` and `.xaml.cs`, defaults from `BrakeCueSettings.cs`. Colours and font only approximate SimHub. Profile, car and live values are examples: closeness and cue intensity are one moment of `stop.json`, and "4 of 6 speed bands" and the grip text are written in the HTML. |
| `signals.png` | `signals.html`, `stop.json` | The vibration the real engine (`src/BrakeCue.Core`) plays in a made-up stop, at default settings. The numbers come from `HapticPattern.cs` and `BrakeCueSettings.cs`. |
| `social-preview.png` | `social-preview.html`, `stop.json` | The same vibration. |

## Regenerate

You need Node.js, Chromium and the Noto Sans font. From the repository folder:

```sh
node docs/images/src/build.mjs
```

Set `CHROMIUM` if the browser is not called `chromium`. The build stops if a fixed label on the settings page no longer exists in the plugin. New or moved controls you have to add to the HTML yourself.

After a change to the engine or its defaults, run the stop again first. This needs the .NET SDK 8 or newer:

```sh
docs/images/src/trace/run.sh
```

It writes `stop.json` and prints when each signal starts. The pedal and the example car are in `trace/Program.cs`. Then look at every image at full size.
