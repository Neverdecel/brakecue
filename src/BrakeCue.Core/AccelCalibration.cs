using System;
using System.Collections.Generic;

namespace BrakeCue.Core
{
    /// <summary>
    /// Works out how a sim's raw longitudinal accelerometer maps to m/s², positive forward, by
    /// comparing it with the change in ground speed. Sims differ in axis direction and units, and
    /// a wrong sign would turn every stop into "accelerating", so a channel is only used once the
    /// car itself has shown how it behaves. Only clear braking or acceleration counts as evidence.
    /// </summary>
    public sealed class AccelCalibration
    {
        private const double WindowSec = 0.1;
        private const double MaxGapSec = 0.25;
        private const double MinAccel = 3.0;
        private const int SamplesNeeded = 60;
        private const double StandardGravity = 9.80665;
        private const double MinCorrelation = 0.8;

        private readonly Queue<Point> _recent = new Queue<Point>();
        private double _sumXY, _sumXX, _sumYY;
        private int _n;

        private struct Point
        {
            public double Time, Speed, Raw;
        }

        /// <summary>Multiply the raw channel by this to get m/s², positive forward. Null until known.</summary>
        public double? Factor { get; private set; }

        /// <summary>Fitted m/s² per raw unit so far (0 before any evidence), for logging.</summary>
        public double Slope => _sumXX > 0 ? _sumXY / _sumXX : 0;

        /// <summary>Adds one tick; returns true on the tick the factor becomes known.</summary>
        public bool Add(double time, double speedMs, double raw)
        {
            if (Factor.HasValue) return false;

            if (_recent.Count > 0)
            {
                Point last = default(Point);
                foreach (var p in _recent) last = p;
                if (time - last.Time > MaxGapSec || time <= last.Time) _recent.Clear();
            }
            _recent.Enqueue(new Point { Time = time, Speed = speedMs, Raw = raw });
            while (_recent.Count > 1 && time - _recent.Peek().Time > WindowSec) _recent.Dequeue();

            var first = _recent.Peek();
            double span = time - first.Time;
            if (span < 0.8 * WindowSec) return false;

            double accel = (speedMs - first.Speed) / span;
            if (Math.Abs(accel) < MinAccel) return false;

            double meanRaw = 0;
            foreach (var p in _recent) meanRaw += p.Raw;
            meanRaw /= _recent.Count;

            _sumXY += meanRaw * accel;
            _sumXX += meanRaw * meanRaw;
            _sumYY += accel * accel;
            if (++_n < SamplesNeeded) return false;

            // The channel must actually follow the speed change; noise can land on any slope.
            double correlation = _sumXX > 0 ? Math.Abs(_sumXY) / Math.Sqrt(_sumXX * _sumYY) : 0;
            double k = Slope;
            double magnitude = Math.Abs(k);
            if (correlation < MinCorrelation) Factor = null;
            else if (magnitude > 0.7 && magnitude < 1.4) Factor = Math.Sign(k);
            else if (magnitude > 0.7 * StandardGravity && magnitude < 1.4 * StandardGravity) Factor = Math.Sign(k) * StandardGravity;
            if (!Factor.HasValue)
            {
                // Not following speed, or neither m/s² nor g: not a channel we understand. Keep the decel layer off and look again.
                _sumXY = _sumXX = _sumYY = 0;
                _n = 0;
                return false;
            }
            return true;
        }
    }
}
