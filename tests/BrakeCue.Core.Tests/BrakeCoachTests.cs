using System;
using System.Collections.Generic;
using System.Linq;
using BrakeCue.Core;
using Xunit;

namespace BrakeCue.Core.Tests
{
    public class BrakeCoachTests
    {
        private const double Hz = 60;
        private const double Cruise = 60; // m/s
        private const double Reaction = 0.2;

        /// <summary>What the driver does on one lap: brake at a point, or on the tap (NaN), down to vMin.</summary>
        private sealed class LapPlan
        {
            public double BrakeAt = double.NaN;
            public double VMin = 25;
            public double Approach = Cruise; // m/s on the straight before the corner
        }

        private sealed class LapResult
        {
            public double BrakeStart = double.NaN;
            public double TapAt = double.NaN;
        }

        /// <summary>
        /// Laps of one corner on a track of length <paramref name="length"/>, driven continuously
        /// (braking may run over the start/finish line). Following the tap, the driver brakes one
        /// reaction time after it starts, or at <paramref name="fallback"/> if it never comes.
        /// </summary>
        private static List<LapResult> Drive(CueEngine e, IList<LapPlan> plans, double length = 3000, double fallback = 1000, double start = 0)
        {
            var results = plans.Select(_ => new LapResult()).ToList();
            double dist = start, v = Cruise, t = 0, tapT = double.NaN;
            int lap = 0, phase = 0; // 0 cruise, 1 braking, 2 accelerating
            while (lap < plans.Count)
            {
                var plan = plans[lap];
                var r = results[lap];
                // The driver decides first, so the recorded brake point is the first tick with brake on.
                if (phase == 0 && double.IsNaN(r.BrakeStart))
                {
                    bool go = double.IsNaN(plan.BrakeAt)
                        ? (!double.IsNaN(tapT) && t >= tapT + Reaction - 1e-9) || (double.IsNaN(tapT) && Math.Abs(dist - fallback - 30) < 0.6)
                        : Math.Abs(dist - plan.BrakeAt) < 0.6;
                    if (go) { phase = 1; r.BrakeStart = dist; tapT = double.NaN; }
                }
                else if (phase == 1 && v <= plan.VMin) phase = 2;
                else if (phase == 2 && v >= plan.Approach) phase = 0;
                if (phase == 0) v = plan.Approach;

                double decel = phase == 1 ? 20 : phase == 2 ? -6 : 0;
                e.Update(new TelemetrySample
                {
                    Time = t, Brake = phase == 1 ? 0.6 : 0, SpeedMs = v, LongAccel = -decel,
                    AbsAvailable = true, YawRate = 0, LapDistM = dist, TrackLengthM = length,
                });
                if (e.State.Signal == CueSignal.BrakeHere && double.IsNaN(r.TapAt)) { r.TapAt = dist; tapT = t; }

                v -= decel / Hz;
                dist += v / Hz;
                t += 1 / Hz;
                if (dist >= length) { dist -= length; lap++; }
            }
            return results;
        }

        private static CueEngine NewEngine(bool enabled = true)
        {
            var e = new CueEngine(new BrakeCueSettings { BrakeCoachEnabled = enabled });
            e.SetProfile(new CarProfile("test", 40));
            return e;
        }

        private static List<LapPlan> Laps(int n, double brakeAt = double.NaN, double vMin = 25)
        {
            return Enumerable.Range(0, n).Select(_ => new LapPlan { BrakeAt = brakeAt, VMin = vMin }).ToList();
        }

        [Fact]
        public void SilentUntilTheCornerIsKnownAndWhenSwitchedOff()
        {
            var off = Drive(NewEngine(enabled: false), Laps(5));
            Assert.All(off, r => Assert.True(double.IsNaN(r.TapAt)));

            var on = Drive(NewEngine(), Laps(4, brakeAt: 1000));
            Assert.True(double.IsNaN(on[0].TapAt) && double.IsNaN(on[1].TapAt), "tapped before two clean passes");
            Assert.False(double.IsNaN(on[2].TapAt), "no tap once the corner was known");
        }

        [Fact]
        public void TapComesOneReactionTimeBeforeTheTarget()
        {
            var r = Drive(NewEngine(), Laps(3, brakeAt: 1000));
            // Target: the good brake point (1000 m) plus one step, felt a reaction time early.
            double expected = 1000 + new BrakeCueSettings().CoachStepM - Cruise * Reaction;
            Assert.InRange(r[2].TapAt, expected - 1.5, expected + 1.5);
        }

        [Fact]
        public void FollowingTheTapMovesTheBrakePointLaterWhileMinimumSpeedHolds()
        {
            var plans = Laps(2, brakeAt: 1000).Concat(Laps(6)).ToList();
            var e = NewEngine();
            var r = Drive(e, plans);
            var starts = r.Skip(2).Select(x => x.BrakeStart).ToList();
            for (int i = 1; i < starts.Count; i++)
                Assert.True(starts[i] > starts[i - 1], $"lap {i + 2}: {starts[i]:F1} not later than {starts[i - 1]:F1}");
            // One step (1.5 m) a lap, plus up to a tick (1 m) of reaction past each target: the next
            // target builds on where the driver actually braked. Minimum speed is what stops it.
            Assert.InRange(starts.Last() - 1000, 6, 16);
            Assert.True(e.Coach.LastGainM > 5, $"gain {e.Coach.LastGainM:F1}");
        }

        [Fact]
        public void LosingMinimumSpeedSendsTheTargetBackToTheLastGoodPoint()
        {
            var plans = Laps(2, brakeAt: 1000).ToList();
            plans.Add(new LapPlan { VMin = 25 });     // follows the tap: 1001.5, holds
            plans.Add(new LapPlan { VMin = 23.5 });   // follows the tap: 1003, loses 5 km/h
            plans.Add(new LapPlan { VMin = 25 });
            var r = Drive(NewEngine(), plans);
            Assert.InRange(r[3].BrakeStart - r[2].BrakeStart, 0.5, 2.5);
            // After the slow pass the tap asks for the last brake point that held, not a later one.
            Assert.InRange(r[4].TapAt - r[2].TapAt, -1.5, 1.5);
        }

        [Fact]
        public void BrakingBeforeTheTapMeansNoTap()
        {
            var plans = Laps(2, brakeAt: 1000).Concat(Laps(1, brakeAt: 975)).ToList();
            var r = Drive(NewEngine(), plans);
            Assert.True(double.IsNaN(r[2].TapAt), $"tapped at {r[2].TapAt:F1} after braking at 975");
        }

        [Fact]
        public void BrakingBeforeTheTapIsNoEvidenceForALaterPoint()
        {
            // Every other lap the driver brakes 20 m early, before the tap could play. Only the laps
            // that followed the tap may move the point (a step each), not the early ones as well.
            var plans = Laps(2, brakeAt: 1000).ToList();
            for (int i = 0; i < 3; i++)
            {
                plans.Add(new LapPlan { BrakeAt = 980 });
                plans.Add(new LapPlan());
            }
            var r = Drive(NewEngine(), plans);
            Assert.All(new[] { 2, 4, 6 }, i => Assert.True(double.IsNaN(r[i].TapAt), $"lap {i} tapped"));
            double step = new BrakeCueSettings().CoachStepM;
            Assert.InRange(r[7].BrakeStart - r[3].BrakeStart, 2 * step - 1.5, 2 * step + 1.5);
        }

        [Fact]
        public void ARaceStartIsNoAnchor()
        {
            // Lap 1 reaches the corner at 144 km/h and brakes 40 m later than every lap at 216 km/h
            // after it (RaceRoom, Zandvoort: Tarzan's point stayed 47 m past where the driver braked).
            var plans = new List<LapPlan> { new LapPlan { BrakeAt = 1040, Approach = 40 } };
            plans.AddRange(Laps(2, brakeAt: 1000));
            plans.AddRange(Laps(2));
            var r = Drive(NewEngine(), plans);
            Assert.InRange(r[3].BrakeStart, 998, 1003);
            Assert.InRange(r[4].BrakeStart - r[3].BrakeStart, 0.5, 2.5); // and the staircase goes on
        }

        [Fact]
        public void ACautiousOutLapIsNoAnchor()
        {
            // The out lap brakes 30 m early; two laps braking at 1000 that keep the minimum speed
            // move the point there instead of 1.5 m a lap.
            var plans = new List<LapPlan> { new LapPlan { BrakeAt = 970 } };
            plans.AddRange(Laps(2, brakeAt: 1000));
            plans.AddRange(Laps(1));
            var r = Drive(NewEngine(), plans);
            Assert.InRange(r[3].BrakeStart, 998, 1003);
        }

        [Fact]
        public void OneLateLapIsNoAnchor()
        {
            var plans = Laps(2, brakeAt: 1000).ToList();
            plans.Add(new LapPlan { BrakeAt = 1030 }); // one lucky lap, 30 m later, keeps the speed
            plans.AddRange(Laps(1));
            var r = Drive(NewEngine(), plans);
            Assert.InRange(r[3].BrakeStart, 1001, 1006);
        }

        [Fact]
        public void TheApproachSpeedToCompareWithFollowsTheDriver()
        {
            // Lap 1 is slower onto the straight; the brake point is the same. Compared with lap 1's
            // speed forever, no later pass counted and the point never moved.
            var plans = new List<LapPlan> { new LapPlan { BrakeAt = 1000, Approach = 50 } };
            plans.AddRange(Laps(1, brakeAt: 1000));
            plans.AddRange(Laps(6));
            var r = Drive(NewEngine(), plans);
            Assert.InRange(r.Last().BrakeStart - 1000, 4, 12);
        }

        /// <summary>One corner at 1000 m on a 3000 m track; <paramref name="during"/> runs on each braking tick.</summary>
        private static void DriveStops(CueEngine e, int laps, Func<int, double, TelemetrySample, bool> during)
        {
            double t = 0, dist = 0, v = Cruise;
            bool Tick(int lap, double brake, double decel)
            {
                var x = new TelemetrySample
                {
                    Time = t, Brake = brake, SpeedMs = v, LongAccel = -decel,
                    AbsAvailable = true, YawRate = 0, LapDistM = dist % 3000, TrackLengthM = 3000, LapValid = true,
                };
                bool interrupt = brake > 0 && during(lap, v, x);
                e.Update(x);
                if (interrupt) { e.Interrupt(); t += 30; }
                v -= decel / Hz;
                dist += v / Hz;
                t += 1 / Hz;
                return interrupt;
            }
            for (int lap = 0; lap < laps; lap++)
            {
                while (dist < lap * 3000 + 1000) Tick(lap, 0, 0);
                while (v > 25) Tick(lap, 0.6, 20);
                while (v < Cruise) Tick(lap, 0, -6);
            }
        }

        [Fact]
        public void APauseInTheMiddleOfAStopIsNotAPass()
        {
            var e = NewEngine();
            bool paused = false;
            DriveStops(e, 3, (lap, v, x) =>
            {
                if (lap != 2 || paused || v > 45) return false;
                return paused = true; // the game pauses at 162 km/h, braking; 30 s later it goes on
            });
            var corner = Assert.Single(e.Coach.CornerList);
            Assert.Equal(2, corner.Value);
            Assert.InRange(corner.Key, 1000.5, 1003); // one step from lap 2, none from the paused stop
        }

        [Fact]
        public void ALapInvalidatedInTheCornerIsNotAPass()
        {
            var e = NewEngine();
            DriveStops(e, 3, (lap, v, x) =>
            {
                if (lap == 2 && v < 40) x.LapValid = false; // cut at the apex
                return false;
            });
            Assert.Equal(2, Assert.Single(e.Coach.CornerList).Value);
        }

        [Fact]
        public void ADabToFinishSlowingDownIsNotACornerOfItsOwn()
        {
            // Norisring, last hairpin: off the brake at 82 km/h, back on 0.3 s later down to 60.
            var e = NewEngine();
            double t = 0, dist = 0, v = 60;
            void Tick(double brake, double decel)
            {
                e.Update(new TelemetrySample
                {
                    Time = t, Brake = brake, SpeedMs = v, LongAccel = -decel,
                    AbsAvailable = true, YawRate = 0, LapDistM = dist % 3000, TrackLengthM = 3000,
                });
                v -= decel / Hz;
                dist += v / Hz;
                t += 1 / Hz;
            }
            for (int lap = 0; lap < 3; lap++)
            {
                while (dist < lap * 3000 + 1000) Tick(0, 0);
                while (v > 25) Tick(0.8, 20);
                for (int i = 0; i < 18; i++) Tick(0, 1);
                while (v > 19) Tick(0.25, 8);
                while (v < 60) Tick(0, -6);
            }
            Assert.Equal(1, e.Coach.Corners);
        }

        [Fact]
        public void ACornerOverTheStartFinishLineIsOneCorner()
        {
            // Braking starts 10 m before the line and carries over it.
            var e = NewEngine();
            var r = Drive(e, Laps(4, brakeAt: 2990), start: 100);
            Assert.Equal(1, e.Coach.Corners);
            double expected = 2990 + new BrakeCueSettings().CoachStepM - Cruise * Reaction;
            Assert.InRange(r[2].TapAt, expected - 1.5, expected + 1.5);
        }
    }
}
