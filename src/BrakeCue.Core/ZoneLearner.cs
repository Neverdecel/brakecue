using System;
using System.Collections.Generic;
using System.Linq;

namespace BrakeCue.Core
{
    /// <summary>Result of scoring a finished zone.</summary>
    public sealed class ZoneResult
    {
        public double Score;
        public string RejectReason = "";
        public bool Learned;

        /// <summary>The finished zone itself, for recording.</summary>
        public BrakingZone Zone;
    }

    /// <summary>
    /// End-of-zone scoring and self-learning. Each band keeps the last few zones' best decel and
    /// ABS / lockup onsets, and the learned limit is a robust pick from those, so it follows
    /// changing grip within a few corners, up or down, while one odd zone cannot decide it.
    /// </summary>
    public static class ZoneLearner
    {
        private const double SustainWindowSec = 0.1;
        private const double HardBrakeMin = 0.3;
        private const int GripEvidenceZones = 3;
        private const double GripDeadband = 0.08; // zone-to-zone spread; smaller drift is left to the band windows
        private const double GripMaxStep = 0.25;
        private const double OverLimitPenalty = 2.0;

        public static ZoneResult Finish(BrakingZone zone, CarProfile profile, BrakeCueSettings s)
        {
            var result = new ZoneResult { RejectReason = zone.RejectReason, Zone = zone };
            var samples = zone.Samples;

            if (string.IsNullOrEmpty(result.RejectReason))
                result.RejectReason = CheckOutliers(zone, s);

            result.Score = Score(samples, profile, s);

            if (!string.IsNullOrEmpty(result.RejectReason) || !s.LearningEnabled || profile == null)
                return result;

            var groups = samples.GroupBy(x => x.BandStartKmh).Select(g => g.ToList()).ToList();
            UpdateGrip(profile, groups, s);
            foreach (var inBand in groups)
                UpdateBand(profile.GetOrAddBand(inBand[0].BandStartKmh), inBand, s);

            profile.ZonesLearned++;
            profile.UpdatedUtc = DateTime.UtcNow;
            result.Learned = true;
            return result;
        }

        private static string CheckOutliers(BrakingZone zone, BrakeCueSettings s)
        {
            if (zone.Duration < s.MinZoneDurationSec) return "too short";
            foreach (var x in zone.Samples)
                if (x.Decel > s.MaxPlausibleDecelMs2) return "implausible decel (contact?)";
            return "";
        }

        /// <summary>
        /// Share of the hard-braking time spent near the limit without ABS / lockup, minus a
        /// penalty for time over the limit. 0..1, higher = better stop.
        /// </summary>
        public static double Score(IReadOnlyList<ZoneSample> samples, CarProfile profile, BrakeCueSettings s)
        {
            if (samples.Count < 2) return 0;

            double maxBrake = 0, zoneBest = 0;
            foreach (var x in samples)
            {
                if (x.Brake > maxBrake) maxBrake = x.Brake;
                if (!x.OverLimit && x.Decel > zoneBest) zoneBest = x.Decel;
            }

            double hardTime = 0, nearPeak = 0, over = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                var x = samples[i];
                double dt = x.Time - samples[i - 1].Time;
                if (dt <= 0) continue;
                if (x.Brake < 0.5 * maxBrake) continue;
                hardTime += dt;
                if (x.OverLimit) { over += dt; continue; }
                double reference = Reference(profile, x.SpeedMs, s, zoneBest);
                if (reference > 0 && x.Decel >= s.NearPeakFraction * reference) nearPeak += dt;
            }

            if (hardTime <= 0) return 0;
            double score = (nearPeak - OverLimitPenalty * over) / hardTime;
            return score < 0 ? 0 : score > 1 ? 1 : score;
        }

        private static double Reference(CarProfile profile, double speedMs, BrakeCueSettings s, double zoneBest)
        {
            double learned = profile == null ? 0 : LimitModel.LimitDecel(profile, speedMs, s);
            return learned > 0 ? learned : zoneBest;
        }

        private static void UpdateBand(BandStats band, List<ZoneSample> inBand, BrakeCueSettings s)
        {
            double timeInBand = inBand.Count > 1 ? inBand[inBand.Count - 1].Time - inBand[0].Time : 0;
            if (timeInBand < SustainWindowSec) return; // passed through too quickly to say anything

            band.Samples++;
            int window = Math.Max(1, s.LearningWindow);

            // Typical best sustained decel without going over the limit. Only count hard braking:
            // trail braking at low speed is deliberately below the limit and would drag it down.
            double sustained = SustainedMax(inBand, x => !x.OverLimit && x.Brake >= HardBrakeMin);
            if (sustained > 0)
            {
                Push(band.RecentPeaks, sustained, window);
                band.PeakDecel = SecondHighest(band.RecentPeaks);
            }

            if (LimitOnset(inBand, s, out double limitDecel, out double limitBrake))
            {
                Push(band.RecentLimitDecels, limitDecel, window);
                Push(band.RecentLimitBrakes, limitBrake, window);
                band.LimitDecel = Median(band.RecentLimitDecels);
                band.LimitBrake = Median(band.RecentLimitBrakes);
                band.LimitSamples++;
            }
        }

        /// <summary>
        /// Where the limit was: decel and brake input just as ABS / lockup kicked in (the first
        /// time in this band and zone). Onsets with the pedal in its bite range do not count: ABS
        /// at a nearly released pedal is kerbs or bumps, not how hard the pedal can be pressed.
        /// </summary>
        private static bool LimitOnset(List<ZoneSample> inBand, BrakeCueSettings s, out double decel, out double brake)
        {
            decel = brake = 0;
            for (int i = 1; i < inBand.Count; i++)
            {
                if (!inBand[i].OverLimit || inBand[i - 1].OverLimit) continue;
                if (inBand[i].Brake < s.GainMinBrake) continue;
                decel = SustainedMax(inBand.Take(i).ToList(), x => !x.OverLimit);
                brake = inBand[i].Brake;
                return decel > 0;
            }
            return false;
        }

        /// <summary>
        /// Car-wide grip: high-speed bands see one or two zones a lap, so on their own they would
        /// take laps to notice rain or a drying line. A zone is evidence only when it shows the
        /// limit itself: ABS / lockup at a different decel than learned (either way), or more
        /// clean decel than any recent zone (more grip). Light braking proves nothing. Once the last few
        /// zones agree, every band is rescaled at once, before this zone's own values are added.
        /// </summary>
        private static void UpdateGrip(CarProfile profile, List<List<ZoneSample>> groups, BrakeCueSettings s)
        {
            var ratios = new List<double>();
            foreach (var inBand in groups)
            {
                var band = profile.FindBand(inBand[0].BandStartKmh);
                // Only settled bands: until a band's window is full, its zones mostly show the driver
                // building up to the limit, and the window itself already follows that.
                if (band == null || band.Samples < Math.Max(s.MinSamplesPerBand, s.LearningWindow)) continue;
                // Compare like with like: an ABS onset against learned ABS onsets.
                if (LimitOnset(inBand, s, out double limitDecel, out _))
                {
                    if (band.LimitDecel > 0) ratios.Add(limitDecel / band.LimitDecel);
                    continue;
                }
                // More grip only if it beats every recent zone: beating the robust pick happens
                // by chance alone.
                double best = band.RecentPeaks.Count > 0 ? band.RecentPeaks.Max() : 0;
                double sustained = SustainedMax(inBand, x => !x.OverLimit && x.Brake >= HardBrakeMin);
                if (best > 0 && sustained > best) ratios.Add(sustained / best);
            }
            if (ratios.Count == 0) return;

            Push(profile.GripEvidence, Median(ratios), GripEvidenceZones);
            if (profile.GripEvidence.Count < 2) return;

            double scale = Median(profile.GripEvidence);
            if (Math.Abs(scale - 1) < GripDeadband) return;
            scale = Math.Max(1 - GripMaxStep, Math.Min(1 + GripMaxStep, scale));

            foreach (var band in profile.Bands)
            {
                Rescale(band.RecentPeaks, scale);
                Rescale(band.RecentLimitDecels, scale);
                band.PeakDecel *= scale;
                band.LimitDecel *= scale;
            }
            // The evidence was measured against the old values; restate it against the new ones.
            Rescale(profile.GripEvidence, 1 / scale);
            profile.Grip *= scale;
        }

        private static void Rescale(List<double> xs, double scale)
        {
            for (int i = 0; i < xs.Count; i++) xs[i] *= scale;
        }

        private static void Push(List<double> recent, double value, int window)
        {
            recent.Add(value);
            while (recent.Count > window) recent.RemoveAt(0);
        }

        /// <summary>The best recent zone but one, so a single spike (kerb, bump) is never the limit.</summary>
        private static double SecondHighest(List<double> xs)
        {
            if (xs.Count < 2) return xs.Count == 1 ? xs[0] : 0;
            var sorted = xs.OrderByDescending(x => x).ToList();
            return sorted[1];
        }

        private static double Median(List<double> xs)
        {
            if (xs.Count == 0) return 0;
            var sorted = xs.OrderBy(x => x).ToList();
            int n = sorted.Count;
            return n % 2 == 1 ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
        }

        /// <summary>
        /// Highest decel held for at least <see cref="SustainWindowSec"/> (max of a rolling minimum),
        /// so single-tick spikes from kerbs or noise do not count as the limit.
        /// </summary>
        private static double SustainedMax(List<ZoneSample> xs, Func<ZoneSample, bool> include)
        {
            double best = 0;
            for (int i = 0; i < xs.Count; i++)
            {
                if (!include(xs[i])) continue;
                double min = xs[i].Decel;
                bool covered = false;
                for (int j = i - 1; j >= 0; j--)
                {
                    if (!include(xs[j])) break;
                    if (xs[j].Decel < min) min = xs[j].Decel;
                    if (xs[i].Time - xs[j].Time >= SustainWindowSec) { covered = true; break; }
                }
                if (covered && min > best) best = min;
            }
            return best;
        }

    }
}
