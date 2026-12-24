using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrakeCue.Core;
using Xunit;

namespace BrakeCue.Core.Tests
{
    public class LearningTests
    {
        private static readonly double[] EntrySpeeds = { 200, 170, 140, 115 };

        /// <summary>Drives a mix of corners, so every band sees zones that start in it.</summary>
        private static CueEngine Train(SimCar car, CarProfile p, BrakeCueSettings s, int zones, Func<int, double> pedal)
        {
            var e = new CueEngine(s);
            e.SetProfile(p);
            for (int i = 0; i < zones; i++)
                foreach (var x in car.Zone(EntrySpeeds[i % EntrySpeeds.Length], pedal(i / EntrySpeeds.Length), trailKmh: 70))
                    e.Update(x);
            e.Interrupt(); // the last stop stays open for a second press until told the driving is over
            return e;
        }

        [Fact]
        public void LearnsPerBandLimitThatFallsWithSpeed()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            // Mix of near-limit and over-limit stops so both peak and ABS onset are seen.
            Train(car, p, s, 40, i => i % 3 == 0 ? 1.2 : 0.97);

            var high = p.FindBand(160);
            var mid = p.FindBand(120);
            Assert.NotNull(high);
            Assert.NotNull(mid);
            Assert.True(high.Samples >= s.MinSamplesPerBand);

            double highLimit = LimitModel.LimitDecel(p, 180 / 3.6, s);
            double midLimit = LimitModel.LimitDecel(p, 140 / 3.6, s);
            Assert.InRange(highLimit, 0.9 * car.PeakDecel(180 / 3.6), 1.05 * car.PeakDecel(180 / 3.6));
            Assert.True(highLimit > midLimit, $"high {highLimit:F2} mid {midLimit:F2}");
            Assert.True(high.LimitSamples > 0);
            Assert.True(p.ZonesLearned >= 40);
        }

        [Fact]
        public void LearnedLimitTakesOverClosenessOnceTrusted()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var e = Train(car, p, s, 160, i => i % 3 == 0 ? 1.2 : 0.97);

            // Hold steady at ~95 % of the limit in the 160–200 band.
            car.SpeedMs = 190 / 3.6;
            double decel = 0.95 * car.PeakDecel(car.SpeedMs);
            e.Update(new TelemetrySample { Time = 1000, Brake = 0.5, SpeedMs = car.SpeedMs, LongAccel = -decel, AbsAvailable = true });
            e.Update(new TelemetrySample { Time = 1000.02, Brake = 0.5, SpeedMs = car.SpeedMs, LongAccel = -decel, AbsAvailable = true });
            Assert.Equal(1.0, e.State.LearnedWeight);
            Assert.InRange(e.State.Closeness, 0.85, 1.0);
        }

        [Fact]
        public void SingleOddZoneDoesNotDecideTheLimit()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var e = Train(car, p, s, 30, i => 0.97);

            var before = p.Bands.ToDictionary(b => b.BandStartKmh, b => b.BestDecel());

            // One terrible stop: stab way past the limit.
            foreach (var x in car.Zone(200, 2.0, rampSec: 0.05)) e.Update(x);
            e.Interrupt();

            foreach (var b in p.Bands.Where(b => before.ContainsKey(b.BandStartKmh)))
                Assert.InRange(b.BestDecel(), 0.9 * before[b.BandStartKmh], 1.1 * before[b.BandStartKmh]);
        }

        [Fact]
        public void LimitFollowsGripChangesWithinAFewZones()
        {
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var dry = new SimCar();
            var wet = new SimCar { MechanicalGrip = 8.5, DownforcePerV2 = 0.0008 };
            double v = 180 / 3.6;
            Func<int, double> pedal = i => i % 3 == 0 ? 1.2 : 0.97;

            Train(dry, p, s, 24, pedal);
            Assert.InRange(LimitModel.LimitDecel(p, v, s), 0.9 * dry.PeakDecel(v), 1.1 * dry.PeakDecel(v));

            // Rain: about two laps of four braking zones each. Braking as in the dry, the driver is
            // on the ABS in every one of them, and five zones that all show the limit a fifth lower
            // or more are what it takes: fewer agreed by chance on a dry track (Mantorp, A110 Cup).
            Train(wet, p, s, 8, i => 1.2);
            Assert.InRange(LimitModel.LimitDecel(p, v, s), 0.9 * wet.PeakDecel(v), 1.1 * wet.PeakDecel(v));

            // And back to dry just as quickly.
            Train(dry, p, s, 8, i => 1.2);
            Assert.InRange(LimitModel.LimitDecel(p, v, s), 0.9 * dry.PeakDecel(v), 1.1 * dry.PeakDecel(v));
        }

        [Fact]
        public void AbsAtANearlyReleasedPedalIsNotTheLimit()
        {
            // RaceRoom raised its ABS flag at 2-4 % pedal at the end of releases; that is kerbs or
            // bumps, not how hard the pedal can be pressed.
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var e = new CueEngine(new BrakeCueSettings());
            e.SetProfile(p);
            for (int i = 0; i < 12; i++)
                foreach (var x in car.Zone(200, 0.97, trailKmh: 120, trailSec: 1.5))
                {
                    if (x.Brake > 0 && x.Brake < 0.06) x.AbsActive = true;
                    e.Update(x);
                }
            e.Interrupt();
            Assert.NotEmpty(p.Bands);
            Assert.All(p.Bands, b => Assert.Equal(0, b.LimitSamples));
        }

        [Fact]
        public void AbsWhileTrailingOffIsNotTheLimitPedal()
        {
            // Norisring: turning into the hairpins ABS came in at 15-30 % pedal. Learned as the
            // limit pedal for 40-80 km/h, it made the ease-off cue fire in the middle of the stop.
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var e = new CueEngine(new BrakeCueSettings());
            e.SetProfile(p);
            for (int i = 0; i < 12; i++)
            {
                double peak = 0;
                foreach (var x in car.Zone(200, 0.9, trailKmh: 120, trailSec: 1.5))
                {
                    peak = Math.Max(peak, x.Brake);
                    if (x.Brake > 0.1 && x.Brake < 0.5 * peak) x.AbsActive = true; // the corner takes the grip
                    e.Update(x);
                }
            }
            e.Interrupt();
            Assert.NotEmpty(p.Bands);
            Assert.All(p.Bands, b => Assert.Equal(0, b.LimitSamples));
        }

        [Fact]
        public void TheLimitPedalIsNeverBelowAPedalHeldClean()
        {
            // ABS over a kerb on the way up the pedal, at less than half of what is then held for
            // the rest of the stop without it: the hold says more about the limit than the onset.
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var e = new CueEngine(s);
            e.SetProfile(p);
            for (int i = 0; i < 12; i++)
            {
                bool rising = true;
                double last = 0;
                foreach (var x in car.Zone(195, 0.9, rampSec: 0.6, trailKmh: 100))
                {
                    rising &= x.Brake >= last;
                    last = x.Brake;
                    if (rising && x.Brake > 0.13 && x.Brake < 0.22) x.AbsActive = true;
                    e.Update(x);
                }
            }
            e.Interrupt();

            var band = p.FindBand(160);
            Assert.True(band.LimitSamples >= s.MinSamplesPerBand, $"onsets {band.LimitSamples}");
            Assert.InRange(band.LimitBrake, 0.1, 0.25);
            double held = 0.9 * car.LimitPedal(170 / 3.6);
            Assert.InRange(LimitModel.LimitBrake(p, 180 / 3.6, s), 0.95 * held, 1.1 * held);
        }

        /// <summary>
        /// A stop in an ABS car as RaceRoom reports it: the pedal goes past the limit, and as ABS
        /// comes in decel dips to <paramref name="dip"/> of the limit for a few ticks, then holds it.
        /// </summary>
        private static IEnumerable<TelemetrySample> StopWithAbsDip(double startTime, double dip, double limit = 18, double fromMs = 67.6)
        {
            // From 243 km/h by default, so the car drops into the 200-240 band a tenth of a second
            // before ABS: what that band then holds from before the onset is mostly the dip.
            double v = fromMs;
            int absTicks = 0, i = 0;
            for (; v > 30; i++)
            {
                double pedal = Math.Min(1, i / 18.0);
                bool abs = pedal * 22 > 1.05 * limit;
                if (abs) absTicks++;
                double decel = Math.Min(limit, pedal * 22);
                if (abs && absTicks <= 5) decel = dip * limit;
                yield return new TelemetrySample { Time = startTime + i / 60.0, Brake = pedal, SpeedMs = v, LongAccel = -decel, AbsActive = abs, AbsAvailable = true, YawRate = 0 };
                v -= decel / 60;
            }
            yield return new TelemetrySample { Time = startTime + i / 60.0, SpeedMs = v, LongAccel = 0, AbsAvailable = true, YawRate = 0 };
        }

        [Fact]
        public void TheDipAsAbsComesInDoesNotMoveTheGripFactor()
        {
            // Norisring, dry: the decel just before the confirmed ABS onset read anything from 2 to
            // 14 m/s² in one band, depending on how deep that stop's dip was, and three low ones in
            // a row took the grip factor from 1.00 to 0.84 during the best stops of the race.
            var p = new CarProfile("dtm", 40);
            var e = new CueEngine(new BrakeCueSettings());
            e.SetProfile(p);
            double t = 0;
            for (int i = 0; i < 16; i++, t += 20)
                foreach (var x in StopWithAbsDip(t, dip: i < 8 ? 0.9 : 0.35)) e.Update(x);
            e.Interrupt();

            Assert.Equal(1.0, p.Grip, 3);
            var band = p.FindBand(200);
            Assert.True(band.LimitSamples >= 6, $"onsets {band.LimitSamples}");
            Assert.InRange(band.LimitDecel, 0.9 * 18, 1.05 * 18);
        }

        [Fact]
        public void AFewHardStopsAfterCorneringAbsAreNotMoreGrip()
        {
            // Mantorp, A110 Cup, dry: a car that is on its ABS into every corner. With the wheel
            // turned ABS held 6-9 m/s² in the 120-160 km/h band, in a straight line 13-14. Three
            // straight stops in a row read as 1.3 to 1.7 times the grip learned from the others,
            // and the factor went from 1.00 to 1.40 in the middle of a session.
            var p = new CarProfile("cup", 40);
            var e = new CueEngine(new BrakeCueSettings());
            e.SetProfile(p);
            double t = 0;
            double[] held = { 8, 8.5, 8, 9, 8, 8.2, 8.6, 8, 13.5, 13.9, 12.8, 8, 8.5, 9, 13.6, 8.1 };
            foreach (double limit in held)
            {
                foreach (var x in StopWithAbsDip(t, dip: 0.9, limit: limit, fromMs: 62)) e.Update(x);
                t += 20;
            }
            e.Interrupt();

            Assert.True(p.FindBand(200).LimitSamples >= 10, $"onsets {p.FindBand(200).LimitSamples}");
            Assert.Equal(1.0, p.Grip, 3);
        }

        [Fact]
        public void ScoreIsTheShareOfTheLimitUsedAndAbsIsNoPenalty()
        {
            // Norisring: the best stop of the race (17.4 m/s², pedal pinned, ABS for 1.5 s) scored 0.
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var e = Train(car, p, s, 40, i => i % 3 == 0 ? 1.2 : 0.97);

            double Stop(double pedalFraction)
            {
                foreach (var x in car.Zone(200, pedalFraction, trailKmh: 70)) e.Update(x);
                e.Interrupt();
                return e.State.ZoneScore;
            }
            double onAbs = Stop(1.3), atTheLimit = Stop(0.97), timid = Stop(0.45);
            Assert.InRange(onAbs, 0.85, 1.0);
            Assert.InRange(atTheLimit, 0.85, 1.0);
            Assert.True(timid < 0.75, $"timid {timid:F2}");
            Assert.True(timid < onAbs - 0.15, $"timid {timid:F2} on ABS {onAbs:F2}");
        }

        [Fact]
        public void BuildingUpNeverPushesTheLimitPastTheCar()
        {
            // First laps: braking well short of the limit, then much harder. Raising every band is
            // fine while it approaches the real limit from below; overshooting it would make the
            // cue late, so that must never happen.
            var car = new SimCar { FullPedalDemand = 25 };
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            Train(car, p, s, 16, lap => lap < 2 ? 0.6 : 0.97);
            foreach (var b in p.Bands.Where(b => b.Samples >= s.MinSamplesPerBand && b.BestDecel() > 0))
            {
                double centre = (b.BandStartKmh + 20) / 3.6;
                Assert.True(LimitModel.LimitDecel(p, centre, s) <= 1.05 * car.PeakDecel(centre),
                    $"band {b.BandStartKmh}: learned {LimitModel.LimitDecel(p, centre, s):F2} real {car.PeakDecel(centre):F2} grip {p.Grip:F2}");
            }
        }

        [Fact]
        public void LearnedLimitIsUnusedUntilMinimumSamples()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings { MinSamplesPerBand = 3 };
            Train(car, p, s, 1, i => 0.97);
            Assert.Equal(0, LimitModel.LimitDecel(p, 180 / 3.6, s));

            Train(car, p, s, 8, i => 0.97);
            Assert.True(LimitModel.LimitDecel(p, 180 / 3.6, s) > 0);
        }

        [Fact]
        public void PitLaneZonesAreNotLearned()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var e = new CueEngine(new BrakeCueSettings());
            e.SetProfile(p);
            foreach (var x in car.Zone(200, 0.97, inPit: true)) e.Update(x);
            e.Interrupt();
            Assert.Equal("pit lane", e.State.LastZoneRejectReason);
            Assert.Empty(p.Bands);
            Assert.Equal(0, p.ZonesLearned);
        }

        [Fact]
        public void LearningOffKeepsProfileUntouched()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            Train(car, p, new BrakeCueSettings { LearningEnabled = false }, 5, i => 0.97);
            Assert.Empty(p.Bands);
        }

        [Fact]
        public void TrailRatioSeesHeldPedalOutgrowTheFallingLimit()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            // Some over-limit stops teach the ABS pedal per band.
            var e = Train(car, p, s, 80, i => i % 2 == 0 ? 1.2 : 0.97);

            double fastLimitPedal = LimitModel.LimitBrake(p, 180 / 3.6, s);
            double slowLimitPedal = LimitModel.LimitBrake(p, 100 / 3.6, s);
            Assert.True(slowLimitPedal > 0, $"slow {slowLimitPedal:F2}");
            Assert.True(fastLimitPedal > slowLimitPedal * 1.05, $"fast {fastLimitPedal:F2} slow {slowLimitPedal:F2}");

            // Holding the pedal that was right at 180 km/h is too much at 100 km/h. The trail ratio
            // sees it (it drives "ease off" once releasing); Closeness stays with the decel.
            double t = 2000;
            for (int i = 0; i < 3; i++)
                e.Update(new TelemetrySample { Time = t + i * 0.02, Brake = fastLimitPedal, SpeedMs = 100 / 3.6, LongAccel = -8, AbsAvailable = true });
            Assert.True(e.State.TrailRatio > 1, $"trail {e.State.TrailRatio:F2}");
            Assert.False(e.State.OverLimit);
            Assert.InRange(e.State.Closeness, 8 / e.State.LearnedLimit - 0.05, 8 / e.State.LearnedLimit + 0.05);
        }

        [Fact]
        public void EaseOffWhenTrailPedalOutgrowsTheFallingGrip()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var e = Train(car, p, s, 80, i => i % 2 == 0 ? 1.2 : 0.97);
            double slowLimitPedal = LimitModel.LimitBrake(p, 100 / 3.6, s);
            Assert.True(slowLimitPedal > 0);

            // Hard on the brake at 180, then release only a little: by 100 km/h that pedal is
            // more than the grip there allows.
            double t = 3000;
            double held = slowLimitPedal * 1.02;
            e.Update(new TelemetrySample { Time = t, Brake = held + 0.1, SpeedMs = 180 / 3.6, LongAccel = -12, AbsAvailable = true });
            // Long enough for whatever played before to finish its minimum time.
            for (int i = 1; i <= 25; i++)
                e.Update(new TelemetrySample { Time = t + i * 0.02, Brake = held, SpeedMs = 100 / 3.6, LongAccel = -8, AbsAvailable = true });
            Assert.Equal(CueSignal.EaseOff, e.State.Signal);
        }

        [Fact]
        public void NoEaseOffWhenAlreadyReleasingFasterThanTheGripFalls()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var e = Train(car, p, s, 80, i => i % 2 == 0 ? 1.2 : 0.97);
            double slowLimitPedal = LimitModel.LimitBrake(p, 100 / 3.6, s);

            // Above the limit pedal, but coming off it quickly: the driver is already doing it.
            double t = 4000, pedal = slowLimitPedal * 1.6;
            e.Update(new TelemetrySample { Time = t, Brake = pedal + 0.1, SpeedMs = 100 / 3.6, LongAccel = -10, AbsAvailable = true });
            var signals = new List<CueSignal>();
            for (int i = 1; i <= 25 && pedal > slowLimitPedal * 1.02; i++, pedal -= 0.01)
            {
                e.Update(new TelemetrySample { Time = t + i * 0.02, Brake = pedal, SpeedMs = 100 / 3.6, LongAccel = -8, AbsAvailable = true });
                signals.Add(e.State.Signal);
            }
            Assert.DoesNotContain(CueSignal.EaseOff, signals);
        }

        [Fact]
        public void ProfilesRoundTripAndResetOnBandWidthChange()
        {
            string dir = Path.Combine(Path.GetTempPath(), "brakecue-tests-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new ProfileStore(dir);
                var p = new CarProfile("cars/ferrari 296 gt3", 40);
                var b = p.GetOrAddBand(160);
                b.Samples = 12; b.PeakDecel = 17.5; b.RecentPeaks.Add(17.5);
                store.Save(p);

                Assert.Equal(new[] { "cars/ferrari 296 gt3" }, store.ListCars());
                var loaded = store.Load("cars/ferrari 296 gt3", 40);
                Assert.Equal(12, loaded.FindBand(160).Samples);
                Assert.Equal(new[] { 17.5 }, loaded.FindBand(160).RecentPeaks);
                Assert.Empty(loaded.FindBand(160).RecentLimitDecels);

                Assert.Empty(store.Load("cars/ferrari 296 gt3", 30, backupReplaced: false).Bands);
                Assert.False(File.Exists(store.PathFor("cars/ferrari 296 gt3") + ".bak"));

                var rebinned = store.Load("cars/ferrari 296 gt3", 30);
                Assert.Empty(rebinned.Bands);
                Assert.True(File.Exists(store.PathFor("cars/ferrari 296 gt3") + ".bak"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void OldSettingsGetSessionLearningDefaults()
        {
            var old = Newtonsoft.Json.JsonConvert.DeserializeObject<BrakeCueSettings>("{\"MinSamplesPerBand\":8,\"FullTrustSamples\":30,\"BuzzStrength\":70}");
            old.Migrate();
            Assert.Equal(3, old.MinSamplesPerBand);
            Assert.Equal(6, old.FullTrustSamples);
            Assert.Equal(70, old.BuzzStrength);
            Assert.Equal(0.75, old.CueOnset);

            var tuned = Newtonsoft.Json.JsonConvert.DeserializeObject<BrakeCueSettings>("{\"SettingsVersion\":2,\"CueOnset\":0.6}");
            tuned.Migrate();
            Assert.Equal(0.6, tuned.CueOnset);

            // Once migrated, the user's own choices stay.
            old.MinSamplesPerBand = 5;
            var again = Newtonsoft.Json.JsonConvert.DeserializeObject<BrakeCueSettings>(Newtonsoft.Json.JsonConvert.SerializeObject(old));
            again.Migrate();
            Assert.Equal(5, again.MinSamplesPerBand);
        }

        [Fact]
        public void LimitInterpolatesBetweenBandCentres()
        {
            var s = new BrakeCueSettings { MinSamplesPerBand = 1 };
            var p = new CarProfile("x", 40);
            p.GetOrAddBand(80).Samples = 5; p.FindBand(80).PeakDecel = 10;   // centre 100
            p.GetOrAddBand(120).Samples = 5; p.FindBand(120).PeakDecel = 14; // centre 140
            Assert.Equal(12, LimitModel.LimitDecel(p, 120 / 3.6, s), 3);
            Assert.Equal(10, LimitModel.LimitDecel(p, 90 / 3.6, s), 3);
            Assert.Equal(0, LimitModel.LimitDecel(p, 300 / 3.6, s));
        }
    }
}
