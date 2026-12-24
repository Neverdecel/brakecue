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

        /// <summary>
        /// Pressing the brake again within this time (s) of coming off it, without having gained speed,
        /// continues the same stop instead of starting a new zone. Norisring, Calibra DTM: 21 of 83
        /// stops had a second press, typically 0.3 s after coming off and at 15-25 % pedal; as zones
        /// of their own they taught the limit model cornering ABS at a fifth of the pedal. 0 = never.
        /// </summary>
        public double ZoneRejoinSec { get; set; } = 0.75;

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

        /// <summary>
        /// Normalised slip ratio past which a wheel is locked, where the sim reports slip (lasting
        /// LockupConfirmSec). Forza TCR, wet: braking at the limit stays within 1.35, lockups ran to 2.9 and 9.
        /// </summary>
        public double LockupSlipRatio { get; set; } = 2.0;

        /// <summary>ABS must be active this long (s) within the last 0.15 s to count as past the limit; 0 = any tick.</summary>
        public double AbsConfirmSec { get; set; } = 0.05;

        /// <summary>Minimum time (s) OverLimit stays on once triggered, so the thump is perceivable.</summary>
        public double OverLimitHoldSec { get; set; } = 0.12;

        /// <summary>
        /// ABS cars: working ABS first plays the at-limit buzz, and only thumps once it has worked
        /// this long (s) without a break. Brushing ABS is fast in an ABS car (Zandvoort A/B: corners with
        /// more ABS were quicker), so thumping every touch told the driver off for the right thing and
        /// got ignored. 0 = thump at once. Lockups always thump at once.
        /// </summary>
        public double AbsThumpAfterSec { get; set; } = 0.5;

        /// <summary>Brake input treated as the limit when no decel channel exists and nothing is learned yet.</summary>
        public double FallbackBrakeThreshold { get; set; } = 0.85;

        // --- Speed-banded limit model ---

        /// <summary>Width of a speed band in km/h. Changing it resets learned data for a car on next load.</summary>
        public int SpeedBandWidthKmh { get; set; } = 40;


        // --- Self-learning (per session, starting empty) ---

        public bool LearningEnabled { get; set; } = true;

        /// <summary>Write every braking zone, tick by tick, to PluginsData\Common\BrakeCue\Recordings.</summary>
        public bool RecordZones { get; set; } = true;

        // --- Brake-point coach (training mode) ---

        /// <summary>
        /// A tap on the pedal where to brake for the next corner, moved later while minimum speed
        /// holds. Training mode: it is a new signal to react to, so off unless asked for, and best
        /// used solo.
        /// </summary>
        public bool BrakeCoachEnabled { get; set; }

        /// <summary>How much later (m) each good stop moves the next target.</summary>
        public double CoachStepM { get; set; } = 1.5;

        /// <summary>Minimum speed (km/h) a later brake point may lose before it counts as too late.</summary>
        public double CoachMinSpeedToleranceKmh { get; set; } = 1.5;

        /// <summary>Length (s) of the tap. Long enough to feel through a moving foot, short enough to stay a point.</summary>
        public double CoachTapSec { get; set; } = 0.12;

        /// <summary>Strength (0..100) of the tap.</summary>
        public double CoachTapStrength { get; set; } = 100;

        /// <summary>Frequency (Hz) of the tap: between the thump and the buzz, so it is neither.</summary>
        public double CoachTapFrequencyHz { get; set; } = 30;

        // --- A/B test ---

        /// <summary>Switch the cue on and off in random lap blocks and log which laps had it (PluginsData\Common\BrakeCue\ABTest).</summary>
        public bool AbTestEnabled { get; set; }

        /// <summary>Laps per A/B block. Each pair of blocks is one on, one off, in random order.</summary>
        public int AbBlockLaps { get; set; } = 2;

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
