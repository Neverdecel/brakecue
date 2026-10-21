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
    }

    /// <summary>
    /// End-of-zone scoring and self-learning. Everything here moves in small, capped steps,
    /// and the cue thresholds only follow zones that scored well for their band, so one bad
    /// lap cannot change the feel.
    /// </summary>
    public static class ZoneLearner
    {
        private const int ScoreHistory = 20;
        private const double SustainWindowSec = 0.1;
        private const double PeakRiseRate = 0.15;
        private const double PeakFallRate = 0.02;
        private const double PeakMaxStepFraction = 0.05;
        private const double LimitRate = 0.2;
        private const double HardBrakeMin = 0.3;
        private const double OverLimitPenalty = 2.0;

        public static ZoneResult Finish(BrakingZone zone, CarProfile profile, BrakeCueSettings s)
        {
            var result = new ZoneResult { RejectReason = zone.RejectReason };
            var samples = zone.Samples;

            if (string.IsNullOrEmpty(result.RejectReason))
                result.RejectReason = CheckOutliers(zone, s);

            result.Score = Score(samples, profile, s);

            if (!string.IsNullOrEmpty(result.RejectReason) || !s.LearningEnabled || profile == null)
                return result;

            int onsetIndex = FindOnset(samples, profile, s);

            foreach (var group in samples.GroupBy(x => x.BandStartKmh))
            {
                var band = profile.GetOrAddBand(group.Key);
                var list = group.ToList();
                UpdateBand(band, list, samples, onsetIndex, result.Score, profile, s);
            }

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

        /// <summary>First sample where decel reaches the onset fraction of the limit, or -1.</summary>
        private static int FindOnset(IReadOnlyList<ZoneSample> samples, CarProfile profile, BrakeCueSettings s)
        {
            double zoneBest = 0;
            foreach (var x in samples) if (!x.OverLimit && x.Decel > zoneBest) zoneBest = x.Decel;
            for (int i = 0; i < samples.Count; i++)
            {
                var x = samples[i];
                if (x.OverLimit) return -1; // went straight past the limit; no clean onset to learn from
                double reference = Reference(profile, x.SpeedMs, s, zoneBest);
                if (reference > 0 && x.Decel >= s.OnsetDecelFraction * reference) return i;
            }
            return -1;
        }

        private static void UpdateBand(BandStats band, List<ZoneSample> inBand, IReadOnlyList<ZoneSample> all,
            int onsetIndex, double score, CarProfile profile, BrakeCueSettings s)
        {
            double timeInBand = inBand.Count > 1 ? inBand[inBand.Count - 1].Time - inBand[0].Time : 0;
            if (timeInBand < SustainWindowSec) return; // passed through too quickly to say anything

            band.Samples++;

            // Typical best sustained decel without going over the limit. Only count hard braking:
            // trail braking at low speed is deliberately below the limit and would drag it down.
            double sustained = SustainedMax(inBand, x => !x.OverLimit && x.Brake >= HardBrakeMin);
            if (sustained > 0)
            {
                if (band.PeakDecel <= 0) band.PeakDecel = sustained;
                else
                {
                    double rate = sustained > band.PeakDecel ? PeakRiseRate : PeakFallRate;
                    double step = rate * (sustained - band.PeakDecel);
                    double cap = PeakMaxStepFraction * band.PeakDecel;
                    band.PeakDecel += Math.Max(-cap, Math.Min(cap, step));
                }
            }

            // Where the limit was: decel and brake input just as ABS / lockup kicked in.
            for (int i = 1; i < inBand.Count; i++)
            {
                if (!inBand[i].OverLimit || inBand[i - 1].OverLimit) continue;
                double limitDecel = SustainedMax(inBand.Take(i).ToList(), x => !x.OverLimit);
                double limitBrake = inBand[i].Brake;
                if (limitDecel <= 0) break;
                if (band.LimitSamples == 0)
                {
                    band.LimitDecel = limitDecel;
                    band.LimitBrake = limitBrake;
                }
                else
                {
                    band.LimitDecel += LimitRate * (limitDecel - band.LimitDecel);
                    band.LimitBrake += LimitRate * (limitBrake - band.LimitBrake);
                }
                band.LimitSamples++;
                break; // one limit observation per band per zone
            }

            bool goodZone = IsGoodZone(band, score, s);
            band.RecentScores.Add(score);
            if (band.RecentScores.Count > ScoreHistory) band.RecentScores.RemoveAt(0);
            if (!goodZone) return;

            // Cue onset: Closeness at the moment decel reached the onset fraction of the limit.
            if (onsetIndex >= 0 && all[onsetIndex].BandStartKmh == band.BandStartKmh)
            {
                double current = band.CueOnset ?? s.DefaultCueOnset;
                band.CueOnset = Step(current, all[onsetIndex].Closeness, s);
            }

            // Cue peak: typical Closeness while holding near-peak decel cleanly.
            double zoneBest = 0;
            foreach (var x in all) if (!x.OverLimit && x.Decel > zoneBest) zoneBest = x.Decel;
            var nearPeak = inBand.Where(x => !x.OverLimit
                && x.Decel >= s.NearPeakFraction * Reference(profile, x.SpeedMs, s, zoneBest)).ToList();
            if (nearPeak.Count > 0)
            {
                double current = band.CuePeak ?? s.DefaultCuePeak;
                band.CuePeak = Step(current, nearPeak.Average(x => x.Closeness), s);
            }

            // Keep a usable ramp: onset must stay below peak.
            double onset = band.CueOnset ?? s.DefaultCueOnset;
            double peak = band.CuePeak ?? s.DefaultCuePeak;
            if (band.CueOnset.HasValue) band.CueOnset = Clamp(onset, 0.1, 0.9);
            if (band.CuePeak.HasValue) band.CuePeak = Clamp(peak, Math.Min(1.0, (band.CueOnset ?? s.DefaultCueOnset) + 0.05), 1.0);
        }

        private static bool IsGoodZone(BandStats band, double score, BrakeCueSettings s)
        {
            if (band.Samples < s.MinSamplesPerBand) return false;
            if (band.RecentScores.Count < Math.Min(s.MinSamplesPerBand, ScoreHistory) / 2) return false;
            var sorted = band.RecentScores.OrderBy(x => x).ToList();
            int idx = (int)Math.Floor(Clamp(s.GoodZonePercentile, 0, 1) * (sorted.Count - 1));
            return score >= sorted[idx];
        }

        private static double Step(double current, double target, BrakeCueSettings s)
        {
            double step = s.LearningRate * (target - current);
            step = Math.Max(-s.MaxStepPerZone, Math.Min(s.MaxStepPerZone, step));
            return current + step;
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

        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : v > hi ? hi : v;
        }
    }
}
