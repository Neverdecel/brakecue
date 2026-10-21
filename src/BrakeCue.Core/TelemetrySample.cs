namespace BrakeCue.Core
{
    /// <summary>
    /// One telemetry tick, already converted to SI units by the sim-specific adapter.
    /// Optional channels are null when the sim (or SimHub) does not provide them; the
    /// engine picks the best available signal layer from what is present.
    /// </summary>
    public sealed class TelemetrySample
    {
        /// <summary>Monotonic time in seconds.</summary>
        public double Time;

        /// <summary>Brake pedal input, 0..1.</summary>
        public double Brake;

        /// <summary>Ground speed in m/s.</summary>
        public double SpeedMs;

        /// <summary>Longitudinal acceleration in m/s², positive forward (negative while braking). Null if unavailable.</summary>
        public double? LongAccel;

        /// <summary>True while the car's ABS is intervening.</summary>
        public bool AbsActive;

        /// <summary>True when the sim reports an ABS state at all (car has ABS and the channel exists).</summary>
        public bool AbsAvailable;

        /// <summary>Yaw rate in rad/s, used for spin rejection. Null if unavailable.</summary>
        public double? YawRate;

        public bool InPitLane;
        public bool YellowFlag;
        public bool OffTrack;

        /// <summary>Telemetry comes from a replay, not live driving: cue still works, nothing is learned.</summary>
        public bool IsReplay;
    }
}
