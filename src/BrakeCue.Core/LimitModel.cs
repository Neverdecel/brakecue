using System;

namespace BrakeCue.Core
{
    /// <summary>
    /// Read side of the speed-banded limit model: answers "what is the limit at this speed"
    /// from a car profile, interpolating between band centres so the value does not step
    /// at band edges. Bands below the minimum sample count are ignored.
    /// </summary>
    public static class LimitModel
    {
        /// <summary>Weight (0..1) the learned limit gets for a band with this many samples.</summary>
        public static double TrustWeight(int samples, BrakeCueSettings s)
        {
            if (samples < s.MinSamplesPerBand) return 0;
            int full = Math.Max(s.FullTrustSamples, s.MinSamplesPerBand);
            return Math.Min(1.0, (double)samples / full);
        }

        /// <summary>Learned best decel at this speed, or 0 if no trusted band is near.</summary>
        public static double LimitDecel(CarProfile p, double speedMs, BrakeCueSettings s)
        {
            return Interpolate(p, speedMs, s, b => b.BestDecel(), b => b.Samples);
        }

        /// <summary>Learned brake input at which ABS / lockup fires at this speed, or 0 if unknown.</summary>
        public static double LimitBrake(CarProfile p, double speedMs, BrakeCueSettings s)
        {
            return Interpolate(p, speedMs, s, b => b.BestLimitBrake(), b => b.LimitSamples);
        }

        /// <summary>Trust weight for the band containing this speed.</summary>
        public static double Weight(CarProfile p, double speedMs, BrakeCueSettings s)
        {
            if (p == null) return 0;
            var b = p.FindBand(p.BandStartFor(speedMs));
            return b == null ? 0 : TrustWeight(b.Samples, s);
        }

        private static double Interpolate(CarProfile p, double speedMs, BrakeCueSettings s,
            Func<BandStats, double> value, Func<BandStats, int> count)
        {
            if (p == null || p.Bands.Count == 0) return 0;

            double kmh = speedMs * 3.6;
            double w = p.SpeedBandWidthKmh;
            BandStats below = null, above = null;
            double belowCentre = 0, aboveCentre = 0;

            foreach (var b in p.Bands)
            {
                if (count(b) < s.MinSamplesPerBand || value(b) <= 0) continue;
                double centre = b.BandStartKmh + w / 2;
                if (centre <= kmh)
                {
                    if (below == null || centre > belowCentre) { below = b; belowCentre = centre; }
                }
                else
                {
                    if (above == null || centre < aboveCentre) { above = b; aboveCentre = centre; }
                }
            }

            // Only interpolate across a gap of at most one missing band; further than that, the
            // nearest trusted band is a better guess than a long straight line.
            if (below != null && above != null && aboveCentre - belowCentre <= 2 * w + 1e-6)
            {
                double t = (kmh - belowCentre) / (aboveCentre - belowCentre);
                return value(below) + t * (value(above) - value(below));
            }

            BandStats nearest = null;
            if (below != null && kmh - belowCentre <= w) nearest = below;
            if (above != null && aboveCentre - kmh <= w && (nearest == null || aboveCentre - kmh < kmh - belowCentre)) nearest = above;
            return nearest == null ? 0 : value(nearest);
        }
    }
}
