using System;
using System.Collections.Generic;
using System.Linq;

namespace BrakeCue.Core
{
    /// <summary>What has been learned for one speed band of one car.</summary>
    public class BandStats
    {
        /// <summary>Lower edge of the band in km/h.</summary>
        public int BandStartKmh { get; set; }

        /// <summary>Accepted braking zones that passed through this band.</summary>
        public int Samples { get; set; }

        /// <summary>Typical best sustained decel reached here without ABS/lockup (m/s²).</summary>
        public double PeakDecel { get; set; }

        /// <summary>Decel at which ABS / lockup fires here (m/s²), 0 if never seen.</summary>
        public double LimitDecel { get; set; }

        /// <summary>Brake input at which ABS / lockup fires here, 0 if never seen.</summary>
        public double LimitBrake { get; set; }

        public int LimitSamples { get; set; }

        /// <summary>Best sustained decel of the most recent zones, newest last.</summary>
        public List<double> RecentPeaks { get; set; } = new List<double>();

        /// <summary>Decel at the most recent ABS / lockup onsets, newest last.</summary>
        public List<double> RecentLimitDecels { get; set; } = new List<double>();

        /// <summary>Brake input at the most recent ABS / lockup onsets, newest last.</summary>
        public List<double> RecentLimitBrakes { get; set; } = new List<double>();

        /// <summary>Best achievable decel in this band: the higher of the clean peak and the ABS onset.</summary>
        public double BestDecel()
        {
            return Math.Max(PeakDecel, LimitDecel);
        }

        public BandStats Clone()
        {
            var c = (BandStats)MemberwiseClone();
            c.RecentPeaks = new List<double>(RecentPeaks);
            c.RecentLimitDecels = new List<double>(RecentLimitDecels);
            c.RecentLimitBrakes = new List<double>(RecentLimitBrakes);
            return c;
        }
    }

    /// <summary>
    /// Everything learned for one car in the current session. Every session starts empty; the
    /// file on disk is a record of the last session, never loaded back into the engine.
    /// </summary>
    public class CarProfile
    {
        public const int CurrentVersion = 2;

        public int Version { get; set; } = CurrentVersion;
        public string CarId { get; set; } = "";
        public int SpeedBandWidthKmh { get; set; } = 40;
        public int ZonesLearned { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public List<BandStats> Bands { get; set; } = new List<BandStats>();

        /// <summary>Grip relative to the start of the session's learning (1 = unchanged), for display.</summary>
        public double Grip { get; set; } = 1.0;

        /// <summary>Recent zones' measured limit relative to the learned one, newest last.</summary>
        public List<double> GripEvidence { get; set; } = new List<double>();

        public CarProfile() { }

        public CarProfile(string carId, int bandWidthKmh)
        {
            CarId = carId;
            SpeedBandWidthKmh = bandWidthKmh;
        }

        public int BandStartFor(double speedMs)
        {
            double kmh = Math.Max(0, speedMs * 3.6);
            return (int)Math.Floor(kmh / SpeedBandWidthKmh) * SpeedBandWidthKmh;
        }

        public BandStats FindBand(int bandStartKmh)
        {
            for (int i = 0; i < Bands.Count; i++)
                if (Bands[i].BandStartKmh == bandStartKmh) return Bands[i];
            return null;
        }

        public BandStats GetOrAddBand(int bandStartKmh)
        {
            var b = FindBand(bandStartKmh);
            if (b != null) return b;
            b = new BandStats { BandStartKmh = bandStartKmh };
            Bands.Add(b);
            Bands.Sort((x, y) => x.BandStartKmh.CompareTo(y.BandStartKmh));
            return b;
        }

        public bool ResetBand(int bandStartKmh)
        {
            return Bands.RemoveAll(b => b.BandStartKmh == bandStartKmh) > 0;
        }

        public CarProfile Clone()
        {
            var c = (CarProfile)MemberwiseClone();
            c.Bands = Bands.Select(b => b.Clone()).ToList();
            c.GripEvidence = new List<double>(GripEvidence);
            return c;
        }
    }
}
