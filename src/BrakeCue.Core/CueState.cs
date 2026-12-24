namespace BrakeCue.Core
{
    /// <summary>
    /// Which layer of the fallback chain produced the current Closeness. Every layer is
    /// normalised to the same 0..1 Closeness plus OverLimit, so the haptic feel does not
    /// depend on the source.
    /// </summary>
    public enum SignalSource
    {
        None = 0,
        /// <summary>Layer 1: direct tyre slip ratio (not implemented in v1).</summary>
        DirectSlip = 1,
        /// <summary>Layer 2: slip derived from wheel speed vs ground speed (not implemented in v1).</summary>
        DerivedSlip = 2,
        /// <summary>Layer 3: deceleration gain per brake input, blended with the learned limit.</summary>
        DecelGain = 3,
        /// <summary>Layer 4: ABS flag or brake-input threshold only.</summary>
        AbsThreshold = 4,
    }

    /// <summary>Snapshot of everything the engine exposes, refreshed every update.</summary>
    public sealed class CueState
    {
        public bool InZone;

        /// <summary>0..1, how close the driver is to the grip limit (1 = at the optimum).</summary>
        public double Closeness;

        /// <summary>Closeness a moment ahead (the cue's lead time), from the current rate of approach.</summary>
        public double PredictedCloseness;

        /// <summary>Predicted closeness shaped by the cue onset/peak: 0 below onset, 1 at peak, 0 while over the limit.</summary>
        public double CueIntensity;

        /// <summary>What the pedal is saying right now.</summary>
        public CueSignal Signal;

        /// <summary>Past the limit (ABS / lockup / over the brake threshold).</summary>
        public bool OverLimit;

        /// <summary>0..100 strength for the single SimHub effect, already pulsed by <see cref="Signal"/>'s rhythm.</summary>
        public double HapticLevel;

        /// <summary>Frequency (Hz) that goes with <see cref="HapticLevel"/>: the buzz or the thump frequency.</summary>
        public double HapticFrequency;

        public SignalSource Source;

        public double Decel;
        public double DecelGain;
        public double PeakGain;

        /// <summary>Lower edge of the current speed band in km/h.</summary>
        public int SpeedBand;

        /// <summary>Learned decel limit (m/s²) at the current speed, 0 when not yet trusted.</summary>
        public double LearnedLimit;

        /// <summary>Learned brake input that triggers ABS / lockup at the current speed, 0 when unknown.</summary>
        public double LearnedLimitBrake;

        public int BandSamples;

        /// <summary>Weight (0..1) given to the learned limit over the gain-based value.</summary>
        public double LearnedWeight;

        /// <summary>Brake input relative to the learned lockup brake while trail braking (0 when inactive).</summary>
        public double TrailRatio;

        public double CueOnset;
        public double CuePeak;

        /// <summary>Score of the last finished zone, 0..1: the share of the decel on offer that its hard phase used.</summary>
        public double ZoneScore;

        /// <summary>Times the pedal was pressed in the last finished zone; above 1 the driver came off and went back on.</summary>
        public int ZonePresses;

        /// <summary>Empty when the last zone was used for learning, otherwise why it was rejected.</summary>
        public string LastZoneRejectReason = "";

        public int ZonesLearned;

        public CueState Clone()
        {
            return (CueState)MemberwiseClone();
        }
    }
}
