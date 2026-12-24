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

        /// <summary>Times the pedal was pressed in this stop (see <see cref="BrakingZone.Presses"/>).</summary>
        public int Presses = 1;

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
        private const int GripAgreeZones = 5;
        private const int MinOnsetsForGrip = 2;
        // As wide as the zone-to-zone spread it has to ignore: in one dry band the decel ABS held
        // ranged from 10.6 to 18.2 m/s² (Zandvoort, 911 GT3 R), as some onsets come with the wheel
        // turned. At 8 % (and three zones agreeing) the factor moved in 11 of 54 recorded sessions,
        // all of them dry. Rain is a 30-40 % change; drift smaller than this is left to the band
        // windows.
        private const double GripDeadband = 0.20;
        // One step has to cover dry to wet, since what is left over then falls inside the deadband.
        private const double GripMaxStep = 0.40;
        private const int AbsHeldTicks = 9; // 0.15 s at 60 Hz: long enough for a median to mean something
        private const double CleanHoldSec = 0.25;

        public static ZoneResult Finish(BrakingZone zone, CarProfile profile, BrakeCueSettings s)
        {
            var result = new ZoneResult { RejectReason = zone.RejectReason, Zone = zone, Presses = zone.Presses };
            var samples = zone.Samples;

            if (string.IsNullOrEmpty(result.RejectReason))
                result.RejectReason = CheckOutliers(zone, s);

            result.Score = Score(samples, profile, s);

            if (!string.IsNullOrEmpty(result.RejectReason) || !s.LearningEnabled || profile == null)
                return result;

            var groups = samples.GroupBy(x => x.BandStartKmh).Select(g => g.ToList()).ToList();
            UpdateGrip(profile, groups, s);
            foreach (var inBand in groups)
                UpdateBand(profile.GetOrAddBand(inBand[0].BandStartKmh), inBand, s, profile.ZonesLearned);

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
        /// How much of the decel on offer the hard phase of the stop used: the time average of
        /// decel / limit at that speed, 0..1, higher = shorter stop. ABS and lockups are not
        /// penalised by name: where they cost decel the score falls by itself, and where they do not
        /// the stop was a good one. Norisring, Calibra DTM: counting ABS time against the stop scored
        /// the best one of the race (17.4 m/s², pedal pinned) 0 and a 0.8 s dab at 23 % pedal 0.71.
        /// </summary>
        public static double Score(IReadOnlyList<ZoneSample> samples, CarProfile profile, BrakeCueSettings s)
        {
            if (samples.Count < 2) return 0;

            double maxBrake = 0;
            foreach (var x in samples)
                if (x.Brake > maxBrake) maxBrake = x.Brake;
            // Nothing learned yet: measure the stop against its own best, which shows how steadily
            // the driver held what they found.
            double zoneBest = SustainedMax(samples.ToList(), x => true);

            double hardTime = 0, used = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                var x = samples[i];
                double dt = x.Time - samples[i - 1].Time;
                if (dt <= 0) continue;
                if (x.Brake < 0.5 * maxBrake) continue; // trailing off is below the limit on purpose
                hardTime += dt;
                double reference = Reference(profile, x.SpeedMs, s, zoneBest);
                if (reference > 0 && x.Decel > 0) used += dt * Math.Min(1, x.Decel / reference);
            }

            return hardTime <= 0 ? 0 : used / hardTime;
        }

        private static double Reference(CarProfile profile, double speedMs, BrakeCueSettings s, double zoneBest)
        {
            double learned = profile == null ? 0 : LimitModel.LimitDecel(profile, speedMs, s);
            return learned > 0 ? learned : zoneBest;
        }

        private static void UpdateBand(BandStats band, List<ZoneSample> inBand, BrakeCueSettings s, int zone)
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
                Push(band.RecentPeakZones, zone, window);
                band.PeakDecel = SecondHighest(band.RecentPeaks);
            }

            if (LimitOnset(inBand, s, out double limitDecel, out double limitBrake))
            {
                Push(band.RecentLimitDecels, limitDecel, window);
                Push(band.RecentLimitZones, zone, window);
                Push(band.RecentLimitBrakes, limitBrake, window);
                band.LimitDecel = Median(band.RecentLimitDecels);
                band.LimitBrake = Median(band.RecentLimitBrakes);
                band.LimitSamples++;
            }

            // The other side of the limit pedal: what was held without ABS / lockup. Long enough
            // that it is not just ABS taking a moment to come in after a stab at the pedal.
            double clean = SustainedMax(inBand, x => !x.OverLimit && !x.Trail, x => x.Brake, CleanHoldSec);
            if (clean > 0)
            {
                Push(band.RecentCleanBrakes, clean, window);
                band.CleanBrake = SecondHighest(band.RecentCleanBrakes);
            }
        }

        /// <summary>
        /// Where the limit was: decel and brake input as ABS / lockup kicked in (the first time in
        /// this band and zone). Two kinds of onset do not count. With the pedal in its bite range, ABS
        /// is kerbs or bumps. And while trailing off, it is the corner taking the grip: Norisring
        /// taught "ABS at 18 % pedal" for 40-80 km/h that way, and the ease-off cue then fired at
        /// 75-100 % pedal in the middle of the stop.
        /// The decel is what ABS then held in this band: it keeps the car at its limit, so the
        /// median of that is the limit, whatever happened on the way in. As ABS comes in, decel dips
        /// and overshoots for a few ticks (Norisring: 19 m/s² down to 6 and up to 25 within 0.15 s),
        /// and the dip sits right before the confirmed onset: read as "the limit", it gave 2-14 m/s²
        /// for the same 200-240 km/h band and moved the grip factor on a dry track. A lockup holds
        /// nothing, and neither does ABS that only brushed: there the limit is the decel held before.
        /// </summary>
        private static bool LimitOnset(List<ZoneSample> inBand, BrakeCueSettings s, out double decel, out double brake)
        {
            decel = brake = 0;
            for (int i = 1; i < inBand.Count; i++)
            {
                if (!inBand[i].OverLimit || inBand[i - 1].OverLimit) continue;
                if (inBand[i].Brake < s.GainMinBrake || inBand[i].Trail) continue;
                brake = inBand[i].Brake;
                var held = inBand.Skip(i).Where(x => x.OverLimit && !x.Trail).ToList();
                if (held.Count >= AbsHeldTicks && held.Any(x => x.AbsActive))
                    decel = Median(held.Select(x => x.Decel).ToList());
                else
                    decel = SustainedMax(inBand.Take(i).ToList(), x => !x.OverLimit && !x.AbsActive);
                return decel > 0;
            }
            return false;
        }

        /// <summary>
        /// Car-wide grip: high-speed bands see one or two zones a lap, so on their own they would
        /// take laps to notice rain or a drying line. A zone is evidence only when it shows the
        /// limit itself: ABS / lockup at a different decel than learned (either way), or more
        /// clean decel than any recent zone (more grip). Light braking proves nothing. Once the last few
        /// zones agree, what every band learned before them is rescaled at once. What those zones
        /// taught is left as it is: it was measured on the new grip already, and rescaling it too
        /// put the limit 16 % past the car on the way back from wet to dry.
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
                    // One earlier onset is no yardstick: Zandvoort had 1.9 m/s² learned from a single
                    // brush of ABS, and the next real onset then read as 4.8 times the grip.
                    if (band.LimitDecel > 0 && band.RecentLimitDecels.Count >= MinOnsetsForGrip)
                        ratios.Add(limitDecel / band.LimitDecel);
                    continue;
                }
                // More grip only if it beats every recent zone (beating the robust pick happens by
                // chance alone) and where ABS / lockup has been coming in. A band that has never
                // shown its limit has no say: after a run of light braking, as in traffic, the next
                // ordinary stop beats every recent zone, and three of those raised the grip factor
                // to 1.35 in a dry race (Zandvoort, 911 GT3 R).
                if (band.LimitDecel <= 0) continue;
                double best = Math.Max(band.LimitDecel, band.RecentPeaks.Count > 0 ? band.RecentPeaks.Max() : 0);
                double sustained = SustainedMax(inBand, x => !x.OverLimit && x.Brake >= HardBrakeMin);
                if (sustained > best) ratios.Add(sustained / best);
            }
            if (ratios.Count == 0) return;

            Push(profile.GripEvidence, Median(ratios), GripAgreeZones);
            Push(profile.GripEvidenceZones, profile.ZonesLearned, GripAgreeZones);
            if (profile.GripEvidence.Count < GripAgreeZones) return;

            // Every zone must agree, not just the median, and five of them: ABS onsets scatter
            // ±20-30 % from stop to stop, more in a car that is on its ABS into every corner. With
            // three, the factor went from 1.00 to 1.40 on a dry track (Mantorp, A110 Cup), and across
            // the recorded sessions it moved in 28 of 336 replays; with five, in 6, none of them in
            // RaceRoom. Real rain moves every zone the same way, and by more than that scatter.
            bool allLower = profile.GripEvidence.All(r => r < 1 - GripDeadband);
            bool allHigher = profile.GripEvidence.All(r => r > 1 + GripDeadband);
            if (!allLower && !allHigher) return;
            double scale = Median(profile.GripEvidence);
            scale = Math.Max(1 - GripMaxStep, Math.Min(1 + GripMaxStep, scale));

            int since = profile.GripEvidenceZones.Min();
            foreach (var band in profile.Bands)
            {
                RescaleBefore(band.RecentPeaks, band.RecentPeakZones, since, scale);
                RescaleBefore(band.RecentLimitDecels, band.RecentLimitZones, since, scale);
                if (band.RecentPeaks.Count > 0) band.PeakDecel = SecondHighest(band.RecentPeaks);
                if (band.RecentLimitDecels.Count > 0) band.LimitDecel = Median(band.RecentLimitDecels);
            }
            // The evidence was measured against the old values: it has had its say. Another move
            // takes as many zones again, measured against the new ones.
            profile.GripEvidence.Clear();
            profile.GripEvidenceZones.Clear();
            profile.Grip *= scale;
        }

        /// <summary>Rescales the values learned before zone <paramref name="since"/>; a value of unknown age counts as old.</summary>
        private static void RescaleBefore(List<double> xs, List<int> zones, int since, double scale)
        {
            for (int i = 0; i < xs.Count; i++)
                if (i >= zones.Count || zones[i] < since) xs[i] *= scale;
        }

        private static void Push(List<int> recent, int value, int window)
        {
            recent.Add(value);
            while (recent.Count > window) recent.RemoveAt(0);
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
        private static double SustainedMax(List<ZoneSample> xs, Func<ZoneSample, bool> include,
            Func<ZoneSample, double> value = null, double windowSec = SustainWindowSec)
        {
            if (value == null) value = x => x.Decel;
            double best = 0;
            for (int i = 0; i < xs.Count; i++)
            {
                if (!include(xs[i])) continue;
                double min = value(xs[i]);
                bool covered = false;
                for (int j = i - 1; j >= 0; j--)
                {
                    if (!include(xs[j])) break;
                    if (value(xs[j]) < min) min = value(xs[j]);
                    if (xs[i].Time - xs[j].Time >= windowSec - CueEngine.TickSlack) { covered = true; break; }
                }
                if (covered && min > best) best = min;
            }
            return best;
        }

    }
}
