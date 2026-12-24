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
        public void PausingWhileTheCuePlaysSilencesThePedal()
        {
            // The plugin stops feeding the engine while the game is paused, so whatever is left in
            // the outputs is what the pedal keeps playing until the driver is back on track.
            var car = new SimCar { HasAbs = true };
            var e = NewEngine();
            foreach (var x in car.Zone(200, 1.3))
            {
                e.Update(x);
                if (e.State.HapticLevel > 0) break;
            }
            Assert.True(e.State.HapticLevel > 0);

            e.Interrupt();

            Assert.Equal(0, e.State.HapticLevel);
            Assert.Equal(CueSignal.None, e.State.Signal);
            Assert.False(e.State.OverLimit);
            Assert.False(e.State.InZone);
        }

        [Fact]
        public void HapticSwitchesBetweenBuzzAndThump()
        {
            // AbsThumpAfterSec = 0 and no ease-off cue: every over-limit tick thumps, also while
            // trailing off, so the mapping is tested on its own.
            var s = new BrakeCueSettings { BuzzFrequencyHz = 45, BuzzStrength = 80, ThumpFrequencyHz = 15, ThumpStrength = 90, AbsThumpAfterSec = 0, TrailCueEnabled = false };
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
        public void WheelSlipDecidesLockupsWhereTheSimReportsIt()
        {
            // Forza TCR, wet, zone 21: all four wheels locked at 98 % pedal, decel steady at 14-15.
            var e = NewEngine();
            double t = 0;
            bool locked = false;
            for (int i = 0; i < 60; i++, t += 1 / 60.0)
            {
                double slip = i < 20 ? -0.8 : -9;
                e.Update(new TelemetrySample { Time = t, Brake = 0.98, SpeedMs = 55, LongAccel = -14.5, WheelSlip = new[] { slip, slip, -0.6, -0.6 } });
                if (i < 24) Assert.False(e.State.OverLimit, $"thump at {t:F2}s");
                locked |= e.State.OverLimit;
            }
            Assert.True(locked);
        }

        [Fact]
        public void ContactIsNotALockupWhenSlipIsKnown()
        {
            // Forza zone 19: a hit spiked decel to 39, then back to 12 at a held pedal. Slip stayed normal.
            var e = NewEngine();
            double t = 0;
            for (int i = 0; i < 60; i++, t += 1 / 60.0)
            {
                double d = i < 20 ? 14 : i < 26 ? 39 : 12;
                e.Update(new TelemetrySample { Time = t, Brake = 0.69, SpeedMs = 30, LongAccel = -d, WheelSlip = new[] { -0.9, -1.0, -0.8, -1.1 } });
                Assert.False(e.State.OverLimit, $"thump at {t:F2}s");
            }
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
            bool over = false;
            for (int i = 0; i < 6; i++, t += 1 / 60.0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.5, SpeedMs = 44, LongAccel = -12, AbsActive = true, AbsAvailable = true });
                over |= e.State.OverLimit;
            }
            Assert.True(over);
        }

        [Fact]
        public void WorkingAbsBuzzesFirstAndThumpsOnlyWhenHeld()
        {
            var e = NewEngine(new BrakeCueSettings { AbsThumpAfterSec = 0.5 });
            double t = 0;
            var signals = new List<CueSignal>();
            for (int i = 0; i < 60; i++, t += 1 / 60.0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.5, SpeedMs = 44, LongAccel = -12, AbsActive = i >= 5, AbsAvailable = true });
                signals.Add(e.State.Signal);
            }
            // Brushing ABS is at the limit, not past it: the buzz, for the first half second.
            int firstAbs = signals.FindIndex(x => x == CueSignal.AtLimit);
            int firstThump = signals.IndexOf(CueSignal.OverLimit);
            Assert.True(firstAbs >= 0, "no buzz on ABS");
            Assert.True(firstThump > 0, "ABS held for 0.9 s never thumped");
            Assert.InRange((firstThump - 5) / 60.0, 0.5, 0.6);
        }

        [Fact]
        public void AbsLettingGoNeverStartsAThump()
        {
            var e = NewEngine(new BrakeCueSettings { AbsThumpAfterSec = 0.3 });
            double t = 0;
            for (int i = 0; i < 60; i++, t += 1 / 60.0)
            {
                // ABS works just under the delay, then lets go: the over-limit hold must stay a buzz.
                e.Update(new TelemetrySample { Time = t, Brake = 0.5, SpeedMs = 44, LongAccel = -12, AbsActive = i >= 5 && i < 22, AbsAvailable = true });
                Assert.NotEqual(CueSignal.OverLimit, e.State.Signal);
            }
        }

        /// <summary>Feeds a pedal held for a time against a car slowing at 18 m/s² per full pedal.</summary>
        private sealed class Drive
        {
            public readonly CueEngine Engine = NewEngine();
            public readonly List<ZoneResult> Finished = new List<ZoneResult>();
            public double Time, SpeedMs = 60;

            public Drive()
            {
                Engine.ZoneFinished += Finished.Add;
            }

            public void Hold(double brake, double seconds, double gainMsPerTick = 0)
            {
                for (int i = 0; i < (int)System.Math.Round(seconds * 60); i++)
                {
                    Engine.Update(new TelemetrySample { Time = Time, Brake = brake, SpeedMs = SpeedMs, LongAccel = -18 * brake, AbsAvailable = true });
                    SpeedMs += gainMsPerTick - 18 * brake / 60;
                    Time += 1 / 60.0;
                }
            }
        }

        [Fact]
        public void PressingAgainStraightAfterComingOffIsTheSameStop()
        {
            // Norisring, last hairpin: off the brake at 77 km/h, back on at 15-33 % 0.3 s later.
            var d = new Drive();
            d.Hold(0.9, 1.5);
            d.Hold(0, 0.3);
            Assert.Empty(d.Finished);
            Assert.False(d.Engine.State.InZone); // off the pedal there is nothing to say
            d.Hold(0.25, 0.5);
            Assert.True(d.Engine.State.InZone);
            d.Hold(0, 1.0);

            var stop = Assert.Single(d.Finished);
            Assert.Equal(2, stop.Presses);
            Assert.Equal(2, d.Engine.State.ZonePresses);
            Assert.InRange(stop.Zone.Duration, 2.2, 2.35); // both presses and the gap between them
            Assert.True(stop.Learned);
        }

        [Fact]
        public void PressingAgainLaterOrAfterSpeedingUpIsTheNextCorner()
        {
            var late = new Drive();
            late.Hold(0.9, 1.0);
            late.Hold(0, 1.0);
            late.Hold(0.4, 0.5);
            late.Hold(0, 1.0);
            Assert.Equal(2, late.Finished.Count);
            Assert.All(late.Finished, z => Assert.Equal(1, z.Presses));

            // A chicane: on the throttle between its two parts, so the second press is a new stop
            // however soon it comes.
            var chicane = new Drive();
            chicane.Hold(0.9, 1.0);
            chicane.Hold(0, 0.3, gainMsPerTick: 0.1);
            chicane.Hold(0.4, 0.5);
            chicane.Hold(0, 1.0);
            Assert.Equal(2, chicane.Finished.Count);
        }

        [Fact]
        public void AFootBouncingOffThePedalIsNotASecondPress()
        {
            var d = new Drive();
            d.Hold(0.9, 1.5);
            d.Hold(0, 0.05);
            d.Hold(0.07, 0.05);
            d.Hold(0, 1.0);
            var stop = Assert.Single(d.Finished);
            Assert.Equal(1, stop.Presses);
        }

        [Fact]
        public void AStopTheDriverHadComeOffIsKeptWhenTelemetryStops()
        {
            var done = new Drive();
            done.Hold(0.9, 1.0);
            done.Hold(0, 0.1);
            done.Engine.Interrupt(); // paused straight after the corner
            Assert.Equal("", Assert.Single(done.Finished).RejectReason);

            var cut = new Drive();
            cut.Hold(0.9, 1.0);
            cut.Engine.Interrupt(); // paused with the foot still on the brake
            Assert.Equal("telemetry interrupted", Assert.Single(cut.Finished).RejectReason);
        }

        [Fact]
        public void AbsWhileTrailingOffIsEaseOffNotTheBuzzOrTheThump()
        {
            // Norisring: 60 % of thump time came below 40 % pedal, turning into the hairpins.
            var e = NewEngine();
            double t = 0;
            for (int i = 0; i < 30; i++, t += 1 / 60.0)
                e.Update(new TelemetrySample { Time = t, Brake = 0.9, SpeedMs = 50, LongAccel = -16, AbsAvailable = true });
            var signals = new List<CueSignal>();
            for (int i = 0; i < 90; i++, t += 1 / 60.0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.3, SpeedMs = 25, LongAccel = -8, AbsActive = true, AbsAvailable = true });
                signals.Add(e.State.Signal);
            }
            Assert.DoesNotContain(CueSignal.OverLimit, signals);
            Assert.DoesNotContain(CueSignal.AtLimit, signals);
            // Brushing ABS on the way out is normal: silent. Kept up for half a second, ease off.
            int first = signals.IndexOf(CueSignal.EaseOff);
            Assert.InRange(first / 60.0, 0.5, 0.65);
            Assert.All(signals.Take(first), s => Assert.Equal(CueSignal.None, s));
        }

        [Fact]
        public void AbsWithThePedalStillHardKeepsTheBuzzAndTheThump()
        {
            // Eased a little from the peak, still braking hard: the straight-line rules apply.
            var e = NewEngine();
            double t = 0;
            for (int i = 0; i < 30; i++, t += 1 / 60.0)
                e.Update(new TelemetrySample { Time = t, Brake = 1.0, SpeedMs = 60, LongAccel = -18, AbsAvailable = true });
            var signals = new List<CueSignal>();
            for (int i = 0; i < 60; i++, t += 1 / 60.0)
            {
                e.Update(new TelemetrySample { Time = t, Brake = 0.8, SpeedMs = 45, LongAccel = -17, AbsActive = true, AbsAvailable = true });
                signals.Add(e.State.Signal);
            }
            Assert.Contains(CueSignal.AtLimit, signals);
            Assert.Contains(CueSignal.OverLimit, signals);
            Assert.DoesNotContain(CueSignal.EaseOff, signals);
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
