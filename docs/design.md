# Design rules

[Documentation index](index.md)

- People notice **change**, not steady levels, so the cue stays silent until it matters.
- Meaning is carried by **rhythm**, not strength. People judge pulse rate far better than vibration strength, least of all through a foot that is pressing harder at the same moment.
- Only three signals, each tied to one phase of the stop, so two never compete:

  | Phase | Signal | Meaning |
  |---|---|---|
  | Applying / holding | pulses that speed up (2 → 8 per second), then a **steady buzz** | getting close → at the limit, hold it |
  | Releasing (trail braking) | **double pulse** | too much pedal for this speed, or ABS that keeps working as you trail off: ease off |
  | Any | low **thump** | past the limit: a lockup, or ABS held for more than 0.5 s while still braking hard |

- **ABS cars: working ABS buzzes first.** Brushing ABS is part of fast braking in an ABS car (in the Zandvoort A/B test, corners with more ABS were quicker), so a touch of ABS plays the steady buzz, "at the limit". Only ABS working for more than *ABS thump after* (0.5 s) without a break thumps. Thumping every touch filled 23 % of braking time with "you are wrong" for the right technique, and drivers learned to ignore it. Lockups in cars without ABS thump at once.
- **ABS while trailing off is the corner, not the pedal.** With the pedal under 70 % of the stop's peak, ABS means the tyres are busy turning. Brushing it stays silent, and ABS that keeps working for *ABS thump after* plays the ease-off double pulse, not the buzz and the thump. In a race at the Norisring (Calibra DTM) 60 % of thump time came below 40 % pedal, turning into the hairpins, each time after half a second of "hold it here" while the driver was bleeding the pedal off. Replayed through the engine as it is now, that race has 13 thumps instead of 69, none of them below 40 % pedal.
- **Brake-point coach (training mode, off by default).** A short 30 Hz tap on the pedal where to brake for the next corner, felt one reaction time early so the foot lands on the point. It is an adaptive staircase: after a stop that kept the corner's usual minimum speed (median of the last five, within 1.5 km/h) the point moves 1.5 m later, after one that lost it 1.5 m earlier, so it settles where braking later starts to cost speed. Why: in A/B sessions braking later in the same corner went with a faster corner in every car, while braking harder did not. Corners are learned per session from where braking starts (lap distance); a stop that sheds less than 15 km/h is a kink, not a corner, and a corner is only coached after two clean passes. Braking before the point counts as neither success nor failure, whether or not the tap had played yet. A pass only counts against the approach speed of the corner's recent passes, and two passes in a row that brake more than 10 m from the point on the same side (later ones only if both kept the minimum speed) move the point to the earlier of the two: the first pass is no anchor. In RaceRoom at Zandvoort a lap-1 pass at 175 km/h had left Tarzan's point 47 m past where every later lap braked at 251 km/h, and an out lap had left it 30 m early. A pass is dropped if the car leaves the track, the lap is invalidated during it, or the game pauses. Best used solo: it does not know about traffic.
- The cue looks ahead by your reaction time (0.2 s by default) at the current rate of approach, so it does not arrive late on the initial hit. The look-ahead is capped at +0.15 closeness: on the initial hit closeness rises several units a second, and an uncapped look-ahead called "at the limit" at half of it.
- Every signal plays for at least 0.25 s before it gives way (except to the thump, and to silence when the cue mutes): a rhythm cannot be read from a 100 ms burst.
- The pulses start at closeness 0.75, i.e. within a quarter of the limit. From 0.5 they ran through most of every stop.
- Learning is **fast and per session**: like a driver, it relearns grip every time out instead of trusting earlier sessions, since sim, car, track and conditions all change it.

## Not in v1

More sims and the slip layers (1–2), Simagic active pedal force-curve control, a native (e.g. Rust) core. C# handles 360 Hz comfortably.
