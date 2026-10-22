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

            // Rain: about two laps of four braking zones each.
            Train(wet, p, s, 8, pedal);
            Assert.InRange(LimitModel.LimitDecel(p, v, s), 0.9 * wet.PeakDecel(v), 1.1 * wet.PeakDecel(v));

            // And back to dry just as quickly.
            Train(dry, p, s, 8, pedal);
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
            Assert.NotEmpty(p.Bands);
            Assert.All(p.Bands, b => Assert.Equal(0, b.LimitSamples));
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
