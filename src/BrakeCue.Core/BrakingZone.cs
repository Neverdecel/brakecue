using System;
using System.Collections.Generic;

namespace BrakeCue.Core
{
    /// <summary>One recorded tick inside a braking zone, kept for end-of-zone scoring, learning and recording.</summary>
    public struct ZoneSample
    {
        public double Time;
        public double Brake;
        public double SpeedMs;
        public double Decel;
        public double Closeness;
        public bool OverLimit;
        public int BandStartKmh;

        // For recording only: what the sim reported and what the pedal said.
        public bool AbsActive;
        public double PredictedCloseness;
        public CueSignal Signal;
        public double HapticLevel;
        public double LearnedLimit;
        public double LearnedLimitBrake;
        public double[] WheelSlip;
        public double[] WheelSpeed;

        /// <summary>
        /// Trailing off: the pedal is well below the stop's peak. ABS here is the corner taking the
        /// grip, so it says nothing about how hard the pedal can be pressed in a straight line.
        /// </summary>
        public bool Trail;
    }

    /// <summary>
    /// Live state of one braking zone: decel-gain tracking while the brake is being applied,
    /// lockup detection, and a record of the zone for learning once it ends.
    /// </summary>
    public sealed class BrakingZone
    {
        private const int MaxRecordedSamples = 4000; // > 60 s at 60 Hz

        private readonly BrakeCueSettings _s;
        private readonly List<ZoneSample> _samples = new List<ZoneSample>();
        private readonly Queue<KeyValuePair<double, double>> _recentDecel = new Queue<KeyValuePair<double, double>>();

        private double _anchorBrake = double.NaN;
        private double _anchorDecel;
        private bool _hasGain;

        private bool _lockupLatched;
        private double _lockupBrake;
        private double _lockupRefDecel;
        private double _dropSince = double.NaN;
        private double _dropRefDecel;
        private bool _rejoined;

        public BrakingZone(BrakeCueSettings settings, double startTime, double startSpeedMs)
        {
            _s = settings;
            StartTime = startTime;
            StartSpeedMs = startSpeedMs;
        }

        public double StartTime { get; }
        public double StartSpeedMs { get; }
        public double EndTime { get; private set; }
        public double MaxBrake { get; private set; }

        /// <summary>Times the pedal was pressed in this stop: 1, plus one for every press again after coming off.</summary>
        public int Presses { get; private set; } = 1;

        /// <summary>Smoothed extra decel per extra brake input (m/s² per unit pedal).</summary>
        public double Gain { get; private set; }

        /// <summary>Highest smoothed gain seen in this zone.</summary>
        public double PeakGain { get; private set; }

        public bool BrakeRising { get; private set; }

        /// <summary>Set when the zone should not be used for learning; the cue still works.</summary>
        public string RejectReason { get; private set; } = "";

        public IReadOnlyList<ZoneSample> Samples => _samples;

        public double Duration => EndTime - StartTime;

        /// <summary>1 − gain/peakGain: 0 while each bit of pedal still buys decel, 1 once it buys nothing.</summary>
        public double GainCloseness
        {
            get
            {
                if (!_hasGain || PeakGain <= 1e-6) return 0;
                return Clamp01(1.0 - Gain / PeakGain);
            }
        }

        public void Reject(string reason)
        {
            if (string.IsNullOrEmpty(RejectReason)) RejectReason = reason;
        }

        /// <summary>
        /// Feeds the decel channel: updates gain and returns true if a lockup is detected. A car with
        /// working ABS cannot lock its wheels, so there a decel drop is a bump or kerb, never a lockup.
        /// </summary>
        public bool UpdateDecel(double time, double brake, double decel, bool absActive, bool absAvailable)
        {
            UpdateGain(brake, decel);
            if (absAvailable) return false;
            return UpdateLockup(time, brake, decel, absActive);
        }

        /// <summary>Tracks brake direction when there is no decel channel.</summary>
        public void UpdateBrakeOnly(double brake)
        {
            if (double.IsNaN(_anchorBrake) || brake < _anchorBrake) _anchorBrake = brake;
            BrakeRising = brake - _anchorBrake >= _s.GainBrakeStep * 0.5;
            if (BrakeRising) _anchorBrake = brake;
        }

        public void Record(ZoneSample sample)
        {
            EndTime = sample.Time;
            if (sample.Brake > MaxBrake) MaxBrake = sample.Brake;
            // A press counts once it leaves the bite range: a foot bouncing off the pedal is not one.
            if (_rejoined && sample.Brake >= _s.GainMinBrake)
            {
                Presses++;
                _rejoined = false;
            }
            if (_samples.Count < MaxRecordedSamples) _samples.Add(sample);
            else Reject("zone too long");
        }

        /// <summary>
        /// The driver pressed again shortly after coming off: the same stop goes on. The ticks in
        /// between are kept so the record has no hole, and the new press is measured on its own:
        /// the gain and decel of the first say nothing about it.
        /// </summary>
        public void Rejoin(IEnumerable<ZoneSample> offPedal)
        {
            foreach (var x in offPedal) Record(x);
            _rejoined = true;
            _anchorBrake = double.NaN;
            _hasGain = false;
            Gain = 0;
            PeakGain = 0;
            BrakeRising = false;
            _recentDecel.Clear();
            _lockupLatched = false;
            _dropSince = double.NaN;
        }

        private void UpdateGain(double brake, double decel)
        {
            if (brake < _s.GainMinBrake)
            {
                // Still in pedal bite: keep re-anchoring so the first gain is measured from here.
                _anchorBrake = brake;
                _anchorDecel = decel;
                BrakeRising = false;
                return;
            }

            if (double.IsNaN(_anchorBrake) || brake < _anchorBrake)
            {
                // Releasing (or first sample): the gain only means something while applying.
                _anchorBrake = brake;
                _anchorDecel = decel;
                BrakeRising = false;
                return;
            }

            double dBrake = brake - _anchorBrake;
            if (dBrake < _s.GainBrakeStep)
            {
                // Holding (or rising too slowly to measure): keep the last gain.
                BrakeRising = dBrake > 1e-4;
                return;
            }

            BrakeRising = true;
            double inst = (decel - _anchorDecel) / dBrake;
            Gain = _hasGain ? Gain + _s.GainSmoothing * (inst - Gain) : inst;
            _hasGain = true;
            if (Gain > PeakGain) PeakGain = Gain;
            _anchorBrake = brake;
            _anchorDecel = decel;
        }

        private bool UpdateLockup(double time, double brake, double decel, bool absActive)
        {
            _recentDecel.Enqueue(new KeyValuePair<double, double>(time, decel));
            while (_recentDecel.Count > 0 && time - _recentDecel.Peek().Key > _s.LockupWindowSec)
                _recentDecel.Dequeue();

            if (_lockupLatched)
            {
                // A locked wheel keeps decel low, so stay latched until the driver comes off the
                // brake or grip comes back.
                if (brake < _lockupBrake - 0.05 || decel >= 0.9 * _lockupRefDecel)
                    _lockupLatched = false;
                return _lockupLatched;
            }

            if (absActive) return false; // ABS owns over-limit; its modulation would look like lockups.

            // Reference: the highest decel held for two ticks running. A single-tick spike (kerb,
            // bump) would otherwise make the normal level after it look like a lockup.
            double recentMax = 0, previous = double.NaN;
            foreach (var kv in _recentDecel)
            {
                if (!double.IsNaN(previous)) recentMax = Math.Max(recentMax, Math.Min(previous, kv.Value));
                previous = kv.Value;
            }

            double drop = recentMax - decel;
            bool brakeHeld = brake >= MaxBrakeInWindow() - 0.03;
            bool dropping = brakeHeld && brake >= _s.GainMinBrake && recentMax > 0
                && drop >= _s.LockupDropMs2 && drop >= _s.LockupDropFraction * recentMax;
            if (!dropping)
            {
                _dropSince = double.NaN;
                return false;
            }

            // A locked wheel keeps decel down; a bump drops it for a tick or two.
            if (double.IsNaN(_dropSince))
            {
                _dropSince = time;
                _dropRefDecel = recentMax;
            }
            if (time - _dropSince >= _s.LockupConfirmSec)
            {
                _lockupLatched = true;
                _lockupBrake = brake;
                _lockupRefDecel = _dropRefDecel;
            }
            return _lockupLatched;
        }

        private double MaxBrakeInWindow()
        {
            // Brake for the decel window is approximated by the latest recorded samples.
            double max = 0;
            double since = _recentDecel.Count > 0 ? _recentDecel.Peek().Key : double.MaxValue;
            for (int i = _samples.Count - 1; i >= 0 && _samples[i].Time >= since; i--)
                if (_samples[i].Brake > max) max = _samples[i].Brake;
            return max;
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }
    }
}
