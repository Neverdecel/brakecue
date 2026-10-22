namespace BrakeCue.Core
{
    /// <summary>
    /// All user-visible tuning values. Serialised by SimHub's common settings (Newtonsoft.Json),
    /// so keep everything as public read/write properties with sensible defaults.
    /// </summary>
    public class BrakeCueSettings
    {
        // --- Braking zone detection ---

        /// <summary>Brake input above which a braking zone starts.</summary>
        public double ZoneStartBrake { get; set; } = 0.05;

        /// <summary>Brake input below which the zone ends (hysteresis below the start threshold).</summary>
        public double ZoneEndBrake { get; set; } = 0.02;

        /// <summary>Minimum speed (m/s) for a zone to start; avoids pit-lane / parking noise.</summary>
        public double ZoneMinSpeedMs { get; set; } = 8.0;

        // --- Deceleration gain (layer 3) ---

        /// <summary>Brake input below which the gain is not measured (pedal bite / deadzone).</summary>
        public double GainMinBrake { get; set; } = 0.10;

        /// <summary>Minimum brake increase between two gain measurements; smaller steps are too noisy.</summary>
        public double GainBrakeStep { get; set; } = 0.02;

        /// <summary>EMA factor for the decel gain (0..1, higher = less smoothing).</summary>
        public double GainSmoothing { get; set; } = 0.35;

        // --- Over-limit detection (layer 4 and lockup) ---

        /// <summary>Minimum decel drop (m/s²) inside the lockup window that counts as a lockup.</summary>
        public double LockupDropMs2 { get; set; } = 2.5;

        /// <summary>Minimum decel drop as a fraction of the recent decel that counts as a lockup.</summary>
        public double LockupDropFraction { get; set; } = 0.18;

        /// <summary>Window (s) over which a lockup decel drop is measured.</summary>
        public double LockupWindowSec { get; set; } = 0.15;

        /// <summary>How long (s) the decel drop must last to be a lockup rather than a bump. Cars without ABS only.</summary>
        public double LockupConfirmSec { get; set; } = 0.08;

        /// <summary>ABS must be active this long (s) within the last 0.15 s to count as past the limit; 0 = any tick.</summary>
        public double AbsConfirmSec { get; set; } = 0.05;

        /// <summary>Minimum time (s) OverLimit stays on once triggered, so the thump is perceivable.</summary>
        public double OverLimitHoldSec { get; set; } = 0.12;

        /// <summary>Brake input treated as the limit when no decel channel exists and nothing is learned yet.</summary>
        public double FallbackBrakeThreshold { get; set; } = 0.85;

        // --- Speed-banded limit model ---

        /// <summary>Width of a speed band in km/h. Changing it resets learned data for a car on next load.</summary>
        public int SpeedBandWidthKmh { get; set; } = 40;


        // --- Self-learning (per session, starting empty) ---

        public bool LearningEnabled { get; set; } = true;

        /// <summary>Write every braking zone, tick by tick, to PluginsData\Common\BrakeCue\Recordings.</summary>
        public bool RecordZones { get; set; } = true;

        /// <summary>
        /// Recent zones (and ABS / lockup events) per band the learned limit is taken from. Small
        /// enough to follow changing grip within a few corners, large enough that one odd zone
        /// does not decide it.
        /// </summary>
        public int LearningWindow { get; set; } = 6;

        /// <summary>Zones a band needs before its learned limit is used at all.</summary>
        public int MinSamplesPerBand { get; set; } = 3;

        /// <summary>Zones at which the learned limit is fully trusted over the gain-based value.</summary>
        public int FullTrustSamples { get; set; } = 6;

        /// <summary>Decel at or above this fraction of the limit counts as "near peak" for zone scoring.</summary>
        public double NearPeakFraction { get; set; } = 0.92;

        // --- Cue shaping (a feel choice, not learned) ---

        /// <summary>Closeness at which the approach pulses start: within a quarter of the limit.</summary>
        public double CueOnset { get; set; } = 0.75;

        /// <summary>Closeness at which the pulses turn into a steady buzz.</summary>
        public double CuePeak { get; set; } = 0.95;

        /// <summary>Shortest time (s) a signal plays before it can change, so its rhythm can be felt.</summary>
        public double MinSignalSec { get; set; } = 0.25;

        /// <summary>How far ahead (s) the cue looks, to cover reaction time and SimHub / pedal latency.</summary>
        public double CueLeadTimeSec { get; set; } = 0.2;

        /// <summary>Double-pulse "ease off" while releasing with more pedal than the grip at this speed allows.</summary>
        public bool TrailCueEnabled { get; set; } = true;

        /// <summary>Pedal relative to the learned ABS / lockup pedal at the current speed that triggers "ease off".</summary>
        public double TrailWarnRatio { get; set; } = 0.95;

        // --- Haptic output (HapticLevel / HapticFrequency, one SimHub effect) ---

        /// <summary>Frequency (Hz) of the "approaching the limit" buzz. Simagic pedals play 10..50 Hz.</summary>
        public double BuzzFrequencyHz { get; set; } = 50;

        /// <summary>Strength (0..100) of the buzz pulses and the steady buzz.</summary>
        public double BuzzStrength { get; set; } = 100;

        /// <summary>Frequency (Hz) of the "past the limit" thump; keep it well below the buzz.</summary>
        public double ThumpFrequencyHz { get; set; } = 18;

        /// <summary>Strength (0..100) of the thump.</summary>
        public double ThumpStrength { get; set; } = 100;

        /// <summary>
        /// Below this speed (m/s) there is no over-limit and no cue: coming to rest with the brake
        /// held drops decel to zero, which would otherwise look like a lockup (pit box, grid).
        /// </summary>
        public double MinCueSpeedMs { get; set; } = 8.0;

        // --- Outlier rejection ---

        public double MinZoneDurationSec { get; set; } = 0.4;

        /// <summary>Decel above this (m/s²) is treated as contact / bad data, ~6 g.</summary>
        public double MaxPlausibleDecelMs2 { get; set; } = 60.0;

        /// <summary>Yaw rate (rad/s) above which the zone is treated as a spin.</summary>
        public double MaxYawRate { get; set; } = 1.2;

        /// <summary>Telemetry gap (s) that ends the zone and marks it invalid (pause, replay jump, tow).</summary>
        public double MaxSampleGapSec { get; set; } = 0.25;

        public const int CurrentSettingsVersion = 3;

        /// <summary>0 for settings saved before versioning (missing from the file).</summary>
        public int SettingsVersion { get; set; }

        /// <summary>
        /// Brings older saved settings up to date. Version 2 learns per session, so the old slow
        /// trust thresholds (8 / 30 zones) would leave a session on the gain layer for most of it.
        /// </summary>
        public void Migrate()
        {
            if (SettingsVersion < 2)
            {
                var d = new BrakeCueSettings();
                MinSamplesPerBand = d.MinSamplesPerBand;
                FullTrustSamples = d.FullTrustSamples;
            }
            // Version 3: pulses from 0.5 ran through most of every stop (RaceRoom recording: the
            // pedal was busy 45 % of braking time). Only an untouched old default is moved.
            if (SettingsVersion < 3 && CueOnset == 0.5) CueOnset = new BrakeCueSettings().CueOnset;
            SettingsVersion = CurrentSettingsVersion;
        }

        public BrakeCueSettings Clone()
        {
            return (BrakeCueSettings)MemberwiseClone();
        }
    }
}
