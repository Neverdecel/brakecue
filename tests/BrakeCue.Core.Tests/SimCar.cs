using System;
using System.Collections.Generic;
using BrakeCue.Core;

namespace BrakeCue.Core.Tests
{
    /// <summary>
    /// Minimal longitudinal car model for driving the engine with plausible traces:
    /// grip rises with speed (downforce), decel saturates smoothly towards the limit, and
    /// past it either ABS holds decel just under the peak or the tyres lock and decel drops.
    /// </summary>
    public sealed class SimCar
    {
        public const double Hz = 60;
        public double MechanicalGrip = 13.0;      // m/s² at zero speed
        public double DownforcePerV2 = 0.0012;    // extra m/s² per (m/s)²
        public double FullPedalDemand = 40.0;     // m/s² the brakes could ask for at 100 % pedal
        public bool HasAbs = true;

        public double Time;
        public double SpeedMs;

        private const double Stiffness = 1.3;
        private const double LockRatio = 1.15; // demand / grip at which the tyre gives up

        public double Limit(double speedMs) => MechanicalGrip + DownforcePerV2 * speedMs * speedMs;

        /// <summary>Highest decel actually reachable without ABS / lockup at this speed.</summary>
        public double PeakDecel(double speedMs) => Limit(speedMs) * Math.Tanh(Stiffness * LockRatio);

        /// <summary>Pedal at which ABS / lockup starts at this speed.</summary>
        public double LimitPedal(double speedMs) => LockRatio * Limit(speedMs) / FullPedalDemand;

        public TelemetrySample Step(double brake, bool inPit = false)
        {
            double limit = Limit(SpeedMs);
            double demand = brake * FullPedalDemand;
            double decel = limit * Math.Tanh(Stiffness * demand / limit);
            bool abs = false;
            if (demand > LockRatio * limit)
            {
                if (HasAbs) { abs = true; decel = 0.95 * PeakDecel(SpeedMs); }
                else decel = 0.7 * limit;
            }

            var x = new TelemetrySample
            {
                Time = Time,
                Brake = brake,
                SpeedMs = SpeedMs,
                LongAccel = -decel,
                AbsActive = abs,
                AbsAvailable = HasAbs,
                InPitLane = inPit,
                YawRate = 0,
            };
            SpeedMs = Math.Max(0, SpeedMs - decel / Hz);
            Time += 1 / Hz;
            return x;
        }

        public TelemetrySample Coast()
        {
            var x = new TelemetrySample { Time = Time, Brake = 0, SpeedMs = SpeedMs, LongAccel = 0, AbsAvailable = HasAbs };
            Time += 1 / Hz;
            return x;
        }

        /// <summary>
        /// A full braking zone from <paramref name="fromKmh"/>: ramp to <paramref name="pedalFraction"/>
        /// of the limit pedal, keep following that fraction as the limit falls with speed until
        /// <paramref name="trailKmh"/>, then trail off linearly.
        /// </summary>
        public IEnumerable<TelemetrySample> Zone(double fromKmh, double pedalFraction, double rampSec = 0.35,
            double trailKmh = 90, double trailSec = 1.2, bool inPit = false)
        {
            SpeedMs = fromKmh / 3.6;
            for (int i = 0; i < 5; i++) yield return Coast();

            int rampN = (int)(rampSec * Hz);
            double target = 0;
            for (int i = 1; i <= rampN; i++)
            {
                target = pedalFraction * LimitPedal(SpeedMs);
                yield return Step(Math.Min(1, target * i / rampN), inPit);
            }
            while (SpeedMs * 3.6 > trailKmh)
            {
                target = pedalFraction * LimitPedal(SpeedMs);
                yield return Step(Math.Min(1, target), inPit);
            }
            int trailN = (int)(trailSec * Hz);
            for (int i = trailN; i >= 0; i--)
                yield return Step(Math.Min(1, target * i / trailN), inPit);
            for (int i = 0; i < 5; i++) yield return Coast();
        }
    }
}
