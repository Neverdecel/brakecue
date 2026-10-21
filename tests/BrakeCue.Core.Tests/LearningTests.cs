using System;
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
        public void SingleBadZoneBarelyMovesTheFeel()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings();
            var e = Train(car, p, s, 30, i => 0.97);

            var before = p.Bands.ToDictionary(b => b.BandStartKmh, b => (b.CueOnset, b.CuePeak, b.BestDecel()));

            // One terrible stop: stab way past the limit.
            foreach (var x in car.Zone(200, 2.0, rampSec: 0.05)) e.Update(x);

            foreach (var b in p.Bands.Where(b => before.ContainsKey(b.BandStartKmh)))
            {
                var old = before[b.BandStartKmh];
                if (old.CueOnset.HasValue) Assert.InRange(b.CueOnset.Value - old.CueOnset.Value, -s.MaxStepPerZone - 1e-9, s.MaxStepPerZone + 1e-9);
                if (old.CuePeak.HasValue) Assert.InRange(b.CuePeak.Value - old.CuePeak.Value, -s.MaxStepPerZone - 1e-9, s.MaxStepPerZone + 1e-9);
                Assert.InRange(b.BestDecel(), 0.9 * old.Item3, 1.1 * old.Item3);
            }
        }

        [Fact]
        public void ThresholdsLearnOnlyAfterMinimumSamples()
        {
            var car = new SimCar();
            var p = new CarProfile("gt3", 40);
            var s = new BrakeCueSettings { MinSamplesPerBand = 8 };
            Train(car, p, s, 5, i => 0.97);
            Assert.All(p.Bands, b => Assert.Null(b.CueOnset));

            Train(car, p, s, 30, i => 0.97);
            Assert.Contains(p.Bands, b => b.CuePeak.HasValue);
            Assert.All(p.Bands.Where(b => b.CueOnset.HasValue), b => Assert.InRange(b.CueOnset.Value, 0.1, 0.9));
            Assert.All(p.Bands.Where(b => b.CuePeak.HasValue), b => Assert.True(b.CuePeak.Value > (b.CueOnset ?? s.DefaultCueOnset)));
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
        public void TrailLayerWarnsWhenHeldPedalOutgrowsTheFallingLimit()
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

            // Holding the pedal that was right at 180 km/h is too much at 100 km/h: the cue should
            // already be at full closeness, before any ABS / lockup.
            double t = 2000;
            for (int i = 0; i < 3; i++)
                e.Update(new TelemetrySample { Time = t + i * 0.02, Brake = fastLimitPedal, SpeedMs = 100 / 3.6, LongAccel = -8, AbsAvailable = true });
            Assert.True(e.State.TrailRatio > 1, $"trail {e.State.TrailRatio:F2}");
            Assert.False(e.State.OverLimit);
            Assert.True(e.State.Closeness > 0.9, $"closeness {e.State.Closeness:F2}");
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
                b.Samples = 12; b.PeakDecel = 17.5; b.CueOnset = 0.62; b.RecentScores.Add(0.4);
                store.Save(p);

                Assert.Equal(new[] { "cars/ferrari 296 gt3" }, store.ListCars());
                var loaded = store.Load("cars/ferrari 296 gt3", 40);
                Assert.Equal(12, loaded.FindBand(160).Samples);
                Assert.Equal(0.62, loaded.FindBand(160).CueOnset);
                Assert.Null(loaded.FindBand(160).CuePeak);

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
