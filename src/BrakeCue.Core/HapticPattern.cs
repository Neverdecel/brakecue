using System;

namespace BrakeCue.Core
{
    /// <summary>
    /// The only things the pedal ever says. Each belongs to one phase of the stop, so two never
    /// compete: approaching / at the limit while applying, ease off while releasing, over the
    /// limit at any time.
    /// </summary>
    public enum CueSignal
    {
        None = 0,
        /// <summary>Applying, getting close: pulses that speed up with closeness.</summary>
        Approach = 1,
        /// <summary>Applying, at the optimum: a steady buzz. Hold it here.</summary>
        AtLimit = 2,
        /// <summary>Releasing with more pedal than the falling grip allows: a double pulse.</summary>
        EaseOff = 3,
        /// <summary>Past the limit (ABS / lockup): the low thump.</summary>
        OverLimit = 4,
        /// <summary>Brake-point coach, before the stop: one short tap, brake here.</summary>
        BrakeHere = 5,
    }

    /// <summary>
    /// Turns a <see cref="CueSignal"/> into the one level + frequency pair the SimHub effect plays.
    /// Meaning is carried by rhythm, never by strength: people judge pulse rate far better than
    /// vibration strength, least of all through a foot that is pressing harder at the same time.
    /// </summary>
    public sealed class HapticPattern
    {
        // Simagic pedals update at SimHub's frame rate, so pulses shorter than ~3 frames blur.
        public const double MinPulseRateHz = 2;
        public const double MaxPulseRateHz = 8;
        private const double PulseDuty = 0.45;

        // Ease off: two short pulses, then a pause, repeated while it applies.
        private const double EaseOffPulseSec = 0.06;
        private const double EaseOffPeriodSec = 0.45;

        private CueSignal _signal;
        private double _signalStart;
        private double _phase;
        private double _lastTime = double.NaN;

        public double Level { get; private set; }
        public double Frequency { get; private set; }

        /// <param name="intensity">0..1 progress towards the limit; only used for <see cref="CueSignal.Approach"/>.</param>
        public void Render(CueSignal signal, double intensity, double time, BrakeCueSettings s)
        {
            double dt = double.IsNaN(_lastTime) ? 0 : Math.Max(0, time - _lastTime);
            _lastTime = time;
            if (signal != _signal)
            {
                // Every new signal starts with its first pulse, so it is felt without delay.
                _signal = signal;
                _signalStart = time;
                _phase = 0;
            }

            bool on;
            switch (signal)
            {
                case CueSignal.Approach:
                    on = _phase % 1.0 < PulseDuty;
                    _phase += dt * (MinPulseRateHz + (MaxPulseRateHz - MinPulseRateHz) * Clamp01(intensity));
                    break;
                case CueSignal.AtLimit:
                case CueSignal.OverLimit:
                case CueSignal.BrakeHere: // its length is the coach's tap length
                    on = true;
                    break;
                case CueSignal.EaseOff:
                    double t = (time - _signalStart) % EaseOffPeriodSec;
                    on = t < EaseOffPulseSec || (t >= 2 * EaseOffPulseSec && t < 3 * EaseOffPulseSec);
                    break;
                default:
                    on = false;
                    break;
            }

            bool thump = signal == CueSignal.OverLimit;
            bool tap = signal == CueSignal.BrakeHere;
            Level = on ? Clamp100(thump ? s.ThumpStrength : tap ? s.CoachTapStrength : s.BuzzStrength) : 0;
            Frequency = thump ? s.ThumpFrequencyHz : tap ? s.CoachTapFrequencyHz : s.BuzzFrequencyHz;
        }

        /// <summary>Back to silence, e.g. at the end of a zone.</summary>
        public void Reset(BrakeCueSettings s)
        {
            _signal = CueSignal.None;
            _lastTime = double.NaN;
            Level = 0;
            Frequency = s.BuzzFrequencyHz;
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }

        private static double Clamp100(double v)
        {
            return v < 0 ? 0 : v > 100 ? 100 : v;
        }
    }
}
