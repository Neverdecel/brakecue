# Haptic setup

[Documentation index](index.md)

BrakeCue comes with a ready-made brake effect. You copy it on the BrakeCue page and paste it in SimHub, once per profile. There are no formulas to type. BrakeCue never changes your pedal settings itself.

Two rules make the cue readable:

- **One BrakeCue effect, not two.** It already plays the buzz and the thump. Each paste adds another one, so if you pasted twice, delete one.
- **Nothing else on the brake pedal.** SimHub plays all active effects on a pedal at one averaged frequency. Another effect, such as the stock ABS effect, blurs buzz and thump together.

SimHub's wording can differ a little between versions. If a name here does not match what you see, please [tell us](https://github.com/Neverdecel/brakecue/issues/new/choose).

## Before you start

1. [Install BrakeCue](install.md) and enable the plugin in SimHub.
2. Open *BrakeCue* in SimHub's left menu. Under *Feel*, set *Buzz strength* and *Thump strength* to about 20. Both start at 100, which can be a surprise on the first test.

## Simagic haptic pedals (P1000, P2000, P700, P500)

1. On the BrakeCue page, under *Status*, open **Add the brake effect** and press **Copy effect for Simagic pedals**.
2. In SimHub, open **Devices** and choose your **Simagic Haptic Pedals Reactor**. Use this page, not *ShakeIt Bass Shakers*.
3. Go to its effects and pick the profile your sim uses.
4. Choose **Paste effect** at the effect list. An effect called *BrakeCue* appears at the end of the list. Your other effects stay as they are.
5. Check that it is **on for the brake** and **off for clutch and throttle**. The copy is made that way.
6. Take every other effect off the brake: switch off its brake channel, or the whole effect if it only drove the brake. **Write down what you switched off**, so you can put it back if you remove BrakeCue. Effects on the other pedals can stay.
7. Repeat steps 3 to 6 for **every profile you use** with iRacing, RaceRoom, Forza Motorsport or Assetto Corsa EVO. If they all use the same profile, once is enough.
8. Restart SimHub, so that it saves the change. Then [test it](#test-it).

If you copy something else in between, press the copy button again before you paste.

These pedals play 10 to 50 Hz. BrakeCue's defaults, a 50 Hz buzz and an 18 Hz thump, fit that range.

## Other pedals and bass shakers

This is untested on real hardware: BrakeCue has only been driven with Simagic pedals. Any output that SimHub can play a Custom effect on should work the same way. [Reports are welcome](https://github.com/Neverdecel/brakecue/issues/new/choose).

1. On the BrakeCue page, under *Status*, open **Add the brake effect** and press **Copy effect for other pedals or shakers**.
2. Find where SimHub drives the hardware on your brake pedal: its page under **Devices** if it has one, otherwise ShakeIt (motors or bass shakers).
3. Pick the profile you use and choose **Paste effect** at the effect list.
4. Send the effect only to the output on your brake pedal. This copy starts on every output, because BrakeCue cannot know which one is the brake. For a sound card, SimHub's *Custom channel map* mode lets you choose the channel for each effect. SimHub's own guides explain the outputs for [bass shakers](https://github.com/SHWotever/SimHub/wiki/ShakeIt-V3-Bass-Shakers---Audio-Output-Configuration) and [motors](https://github.com/SHWotever/SimHub/wiki/ShakeIt-V3-Motors---Output-Configuration).
5. Take every other effect off that output and write down what you switched off.
6. Repeat this for every profile you use.
7. Check which frequencies your hardware can play. If 50 Hz or 18 Hz does not suit it, change *Buzz frequency* and *Thump frequency* on the BrakeCue page under *Advanced → Haptic output*. Keep them well apart.

If your hardware cannot change its frequency, you still feel the rhythm, but the thump is harder to tell from the buzz.

## If pasting does not work

The paste format is SimHub's own and was checked with SimHub 9.13.2. If another version does not take it, add the same effect by hand:

1. Choose **Add effect** and add a **Custom effect**. Switch it on.
2. Set the strength formula to `[BrakeCue.HapticLevel]`. If the effect shows a formula for each corner, use the same one in all four.
3. Switch on **Force frequencies** and set the frequency formula to `[BrakeCue.HapticFrequency]`, again in every corner.
4. Switch on **Always execute**. Without it the test buttons only work in a game.
5. Send it to the brake only, and continue with the steps above.

Both formulas have a *Copy* button on the BrakeCue page, under *Add the brake effect*.

## Test it

1. On the BrakeCue page, press **Test approach**, **Test ease off** and **Test thump**. On pedals no game is needed. On bass shakers, start a game first: SimHub does not play this effect on them outside one.
2. Raise *Buzz strength* and *Thump strength* until the signals are clear but not tiring. The gains in SimHub also scale them.
3. Drive a car you know well.

The cue is always silent in the pit lane and below *Silent below* (8 m/s, about 29 km/h).

## What the Status card says

BrakeCue reads the settings of Simagic haptic pedals, but never writes them.

| Status | What to do |
|---|---|
| Ready | Nothing. |
| The brake effect is missing | Copy the effect on the card and paste it, with the steps above. |
| The brake effect needs a change by hand | Change what the card names, for example *Force frequencies* or a formula. |
| Other effects on the brake pedal blur the cue | Take the effects it names off the brake. |
| No device found that BrakeCue can check | Normal with other pedals and shakers. Use the test buttons instead. |

BrakeCue sees a change only after SimHub has saved it, which it does when it closes. Restart SimHub before you trust the card.

## If you remove BrakeCue

Your effect stays in SimHub but does nothing. Delete it, and switch the effects you wrote down back on. See [Uninstall](install.md#uninstall).

If you want to build the shaping yourself, `Closeness`, `CueIntensity` and `OverLimit` are [published too](properties.md).
