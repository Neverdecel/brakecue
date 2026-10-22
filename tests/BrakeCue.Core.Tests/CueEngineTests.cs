using System.Collections.Generic;
using System.Linq;
using BrakeCue.Core;
using Xunit;

namespace BrakeCue.Core.Tests
{
    public class CueEngineTests
    {
        private static CueEngine NewEngine(BrakeCueSettings s = null, CarProfile p = null)
        {
            var e = new CueEngine(s ?? new BrakeCueSettings());
            e.SetProfile(p ?? new CarProfile("test", 40));
            return e;
        }

        private static List<CueState> Run(CueEngine e, IEnumerable<TelemetrySample> xs)
        {
            var states = new List<CueState>();
            foreach (var x in xs)
            {
                e.Update(x);
                states.Add(e.State.Clone());
            }
            return states;
        }

        [Fact]
        public void NoZoneBelowStartThresholdOrAtLowSpeed()
        {
            var e = NewEngine();
            e.Update(new TelemetrySample { Time = 0, Brake = 0.04, SpeedMs = 50, LongAccel = -1 });
            Assert.False(e.State.InZone);
            e.Update(new TelemetrySample { Time = 0.02, Brake = 0.5, SpeedMs = 5, LongAccel = -5 });
            Assert.False(e.State.InZone);
            e.Update(new TelemetrySample { Time = 0.04, Brake = 0.5, SpeedMs = 30, LongAccel = -5 });
            Assert.True(e.State.InZone);
            Assert.Equal(SignalSource.DecelGain, e.State.Source);
            e.Update(new TelemetrySample { Time = 0.06, Brake = 0.0, SpeedMs = 30, LongAccel = 0 });
            Assert.False(e.State.InZone);
            Assert.Equal(0, e.State.Closeness);
        }

        [Fact]
        public void ClosenessRisesAsDecelGainFlattens()
        {
            var car = new SimCar();
            var e = NewEngine();
            var states = Run(e, car.Zone(200, 0.98, rampSec: 0.6));

            var ramp = states.Where(s => s.InZone).Take((int)(0.6 * SimCar.Hz)).ToList();
            double early = ramp[ramp.Count / 3].Closeness;
            double late = ramp.Last().Closeness;
            Assert.True(late > early + 0.2, $"early {early:F2} late {late:F2}");
            Assert.True(late > 0.5, $"late {late:F2}");
            Assert.True(ramp.Last().PeakGain > ramp.Last().DecelGain);
        }

        [Fact]
        public void AbsMeansOverLimitAndSilencesTheBuzz()
        {
            var car = new SimCar { HasAbs = true };
            var e = NewEngine();
            var states = Run(e, car.Zone(200, 1.3));
            var over = states.Where(s => s.OverLimit).ToList();
            Assert.NotEmpty(over);
            Assert.All(over, s => Assert.Equal(0, s.CueIntensity));
            Assert.All(over, s => Assert.Equal(1, s.Closeness));
        }

        [Fact]
        public void HapticSwitchesBetweenBuzzAndThump()
        {
            var s = new BrakeCueSettings { BuzzFrequencyHz = 45, BuzzStrength = 80, ThumpFrequencyHz = 15, ThumpStrength = 90 };
            var car = new SimCar { HasAbs = true };
            var states = Run(NewEngine(s), car.Zone(200, 1.3));

            Assert.All(states.Where(x => x.OverLimit), x =>
            {
                Assert.Equal(CueSignal.OverLimit, x.Signal);
                Assert.Equal(90, x.HapticLevel);
                Assert.Equal(15, x.HapticFrequency);
            });
            // The buzz never varies in strength: it is on or off, and rhythm carries the meaning.
            var buzzing = states.Where(x => x.Signal == CueSignal.Approach || x.Signal == CueSignal.AtLimit).ToList();
            Assert.NotEmpty(buzzing);
            Assert.All(buzzing, x =>
            {
                Assert.Contains(x.HapticLevel, new[] { 0.0, 80.0 });
                Assert.Equal(45, x.HapticFrequency);
            });
            Assert.Equal(0, states.Last().HapticLevel);
        }

        [Fact]
        public void LeadTimeBringsTheCueForward()
        {
            int FirstPulse(double lead)
            {
                var car = new SimCar();
                var states = Run(NewEngine(new BrakeCueSettings { CueLeadTimeSec = lead, CueOnset = 0.5 }), car.Zone(200, 0.98, rampSec: 0.6));
                return states.FindIndex(x => x.Signal != CueSignal.None);
            }
            int now = FirstPulse(0), ahead = FirstPulse(0.2);
            Assert.True(ahead >= 0 && now >= 0, $"now {now} ahead {ahead}");
            Assert.True(ahead < now, $"now {now} ahead {ahead}");
        }

        [Fact]
        public void ReleasingIsQuietUnlessTooMuchPedal()
        {
            // No learned limit pedal yet, so nothing can be "too much": the release must be silent.
            var car = new SimCar();
            var states = Run(NewEngine(), car.Zone(200, 0.98, trailKmh: 120, trailSec: 1.5));
            int peak = states.FindIndex(x => x.Signal == CueSignal.AtLimit || x.Signal == CueSignal.Approach);
            Assert.True(peak >= 0);
            var release = states.Skip(states.Count - (int)(1.2 * SimCar.Hz)).ToList();
            Assert.All(release, x => Assert.Equal(CueSignal.None, x.Signal));
        }

        [Fact]
        public void LockupWithoutAbsIsDetectedFromDecelDrop()
        {
            var car = new SimCar { HasAbs = false };
            var e = NewEngine();
            var states = Run(e, car.Zone(200, 1.3));
            Assert.Contains(states, s => s.OverLimit);
        }

        [Fact]
        public void StoppingWithTheBrakeHeldIsNotALockup()
        {
            // Pit box: brake held while the car comes to rest, so decel falls to zero.
            var e = NewEngine();
            var states = new List<CueState>();
            double t = 0, v = 20;
            while (v > 0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.5, SpeedMs = v, LongAccel = -8 });
                states.Add(e.State.Clone());
                v = System.Math.Max(0, v - 8 / 60.0);
                t += 1 / 60.0;
            }
            for (int i = 0; i < 120; i++, t += 1 / 60.0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.5, SpeedMs = 0, LongAccel = 0 });
                states.Add(e.State.Clone());
            }
            Assert.DoesNotContain(states, s => s.OverLimit);
            Assert.Equal(0, states.Last().HapticLevel);
        }

        [Fact]
        public void PitLaneIsSilent()
        {
            var car = new SimCar { HasAbs = true };
            var states = Run(NewEngine(), car.Zone(200, 1.3, inPit: true));
            Assert.All(states, s => Assert.Equal(0, s.HapticLevel));
        }

        [Fact]
        public void ASingleTickSpikeIsNotALockup()
        {
            // F3 at Zandvoort: decel 8, one tick of 14 over a kerb, back to 9. Measured against the
            // spike, the normal level looked like a 35 % drop and thumped.
            var e = NewEngine();
            double t = 0;
            var decels = new List<double>();
            for (int i = 0; i < 20; i++) decels.Add(8);
            decels.Add(14);
            for (int i = 0; i < 30; i++) decels.Add(9);
            foreach (double d in decels)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.3, SpeedMs = 50, LongAccel = -d });
                Assert.False(e.State.OverLimit, $"thump at {t:F2}s");
                t += 1 / 60.0;
            }
        }

        [Fact]
        public void ASustainedDropWithThePedalHeldIsALockup()
        {
            var e = NewEngine();
            double t = 0;
            bool locked = false;
            for (int i = 0; i < 60; i++, t += 1 / 60.0)
            {
                double d = i < 20 ? 9 : 3.5; // F3, zone 13: 8-9 down to ~3 at a steady pedal
                e.Update(new TelemetrySample { Time = t, Brake = 0.17, SpeedMs = 40, LongAccel = -d });
                locked |= e.State.OverLimit;
            }
            Assert.True(locked);
        }

        [Fact]
        public void CleanStopNeverReportsOverLimit()
        {
            var car = new SimCar { HasAbs = false };
            var e = NewEngine();
            var states = Run(e, car.Zone(200, 0.7, trailKmh: 150));
            Assert.DoesNotContain(states, s => s.OverLimit);
        }

        [Fact]
        public void OverLimitIsHeldLongEnoughToFeel()
        {
            // Any ABS tick counts here (AbsConfirmSec = 0), to test the hold on its own.
            var s = new BrakeCueSettings { OverLimitHoldSec = 0.1, AbsConfirmSec = 0 };
            var e = NewEngine(s);
            double t = 0;
            for (int i = 0; i < 10; i++, t += 1 / 60.0)
                e.Update(new TelemetrySample { Time = t, Brake = 0.6, SpeedMs = 40, LongAccel = -15, AbsActive = i == 5, AbsAvailable = true });
            // ABS was active for one tick at i=5 (t≈0.083); still held 4 ticks later (t≈0.15).
            Assert.True(e.State.OverLimit);
            for (int i = 0; i < 5; i++, t += 1 / 60.0)
                e.Update(new TelemetrySample { Time = t, Brake = 0.6, SpeedMs = 40, LongAccel = -15, AbsAvailable = true });
            Assert.False(e.State.OverLimit);
        }

        [Fact]
        public void AnAbsBlipIsNotPastTheLimitButWorkingAbsIs()
        {
            // Nordschleife: most ABS events lasted one tick (16 ms) as a wheel unloaded over a bump.
            var e = NewEngine();
            double t = 0;
            for (int i = 0; i < 30; i++, t += 1 / 60.0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.4, SpeedMs = 45, LongAccel = -11, AbsActive = i == 10 || i == 20, AbsAvailable = true });
                Assert.False(e.State.OverLimit, $"blip thumped at tick {i}");
            }
            // ABS working: on for several ticks running.
            bool thump = false;
            for (int i = 0; i < 6; i++, t += 1 / 60.0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.5, SpeedMs = 44, LongAccel = -12, AbsActive = true, AbsAvailable = true });
                thump |= e.State.Signal == CueSignal.OverLimit;
            }
            Assert.True(thump);
        }

        [Fact]
        public void WithoutDecelChannelFallsBackToBrakeThreshold()
        {
            var s = new BrakeCueSettings { FallbackBrakeThreshold = 0.8, AbsConfirmSec = 0 };
            var e = NewEngine(s);
            e.Update(new TelemetrySample { Time = 0, Brake = 0.4, SpeedMs = 40, AbsAvailable = true });
            Assert.Equal(SignalSource.AbsThreshold, e.State.Source);
            Assert.Equal(0.5, e.State.Closeness, 3);
            Assert.False(e.State.OverLimit);
            e.Update(new TelemetrySample { Time = 0.02, Brake = 0.7, SpeedMs = 40, AbsActive = true, AbsAvailable = true });
            Assert.True(e.State.OverLimit);
        }

        [Fact]
        public void WithoutDecelOrAbsTheThresholdMarksOverLimit()
        {
            var s = new BrakeCueSettings { FallbackBrakeThreshold = 0.8 };
            var e = NewEngine(s);
            e.Update(new TelemetrySample { Time = 0, Brake = 0.9, SpeedMs = 40 });
            Assert.True(e.State.OverLimit);
        }

        [Fact]
        public void TelemetryGapRejectsZone()
        {
            var e = NewEngine();
            e.Update(new TelemetrySample { Time = 0, Brake = 0.5, SpeedMs = 40, LongAccel = -10 });
            e.Update(new TelemetrySample { Time = 5, Brake = 0.5, SpeedMs = 40, LongAccel = -10 });
            Assert.Equal("telemetry gap", e.State.LastZoneRejectReason);
        }

        [Theory]
        [InlineData(0.4, 0.5, 0.9, 0.0)]
        [InlineData(0.5, 0.5, 0.9, 0.0)]
        [InlineData(0.7, 0.5, 0.9, 0.5)]
        [InlineData(0.9, 0.5, 0.9, 1.0)]
        [InlineData(1.0, 0.5, 0.9, 1.0)]
        public void ShapeIsSilentBelowOnsetAndFullAtPeak(double c, double onset, double peak, double expected)
        {
            Assert.Equal(expected, CueEngine.Shape(c, onset, peak), 3);
        }

        [Fact]
        public void CueThresholdsComeFromSettings()
        {
            var s = new BrakeCueSettings { CueOnset = 0.33, CuePeak = 0.8 };
            var e = NewEngine(s);
            e.Update(new TelemetrySample { Time = 0, Brake = 0.5, SpeedMs = 40, LongAccel = -5 });
            Assert.Equal(0.33, e.State.CueOnset);
            Assert.Equal(0.8, e.State.CuePeak);
        }
    }
}
