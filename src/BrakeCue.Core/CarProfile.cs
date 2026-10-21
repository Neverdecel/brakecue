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

        /// <summary>Learned Closeness at which the cue starts. Null until learned.</summary>
        public double? CueOnset { get; set; }

        /// <summary>Learned Closeness at which the cue is strongest. Null until learned.</summary>
        public double? CuePeak { get; set; }

        /// <summary>Scores of recent accepted zones, newest last, used to pick out the good ones.</summary>
        public List<double> RecentScores { get; set; } = new List<double>();

        /// <summary>Best achievable decel in this band: the higher of the clean peak and the ABS onset.</summary>
        public double BestDecel()
        {
            return Math.Max(PeakDecel, LimitDecel);
        }

        public BandStats Clone()
        {
            var c = (BandStats)MemberwiseClone();
            c.RecentScores = new List<double>(RecentScores);
            return c;
        }
    }

    /// <summary>Everything learned for one car, persisted as JSON.</summary>
    public class CarProfile
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;
        public string CarId { get; set; } = "";
        public int SpeedBandWidthKmh { get; set; } = 40;
        public int ZonesLearned { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public List<BandStats> Bands { get; set; } = new List<BandStats>();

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
            return c;
        }
    }
}
