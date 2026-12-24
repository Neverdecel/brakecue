using System;
using System.Collections;
using BrakeCue.Core;
using GameReaderCommon;
using SimHub.Plugins;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Reads iRacing telemetry through SimHub's property system and converts it to a
    /// <see cref="TelemetrySample"/>. Raw iRacing variables are exposed by SimHub under
    /// <c>DataCorePlugin.GameRawData.Telemetry.*</c>; going through property names keeps the
    /// plugin independent of the iRacing reader assembly's internal types.
    /// </summary>
    internal sealed class IRacingTelemetry : ISimTelemetry
    {
        public string GameName => "IRacing";

        private const string Raw = "DataCorePlugin.GameRawData.Telemetry.";

        // irsdk_Flags
        private const int FlagYellow = 0x0008;
        private const int FlagYellowWaving = 0x0100;
        private const int FlagCaution = 0x4000;
        private const int FlagCautionWaving = 0x8000;

        // irsdk_TrkLoc
        private const int TrackSurfaceOffTrack = 0;

        /// <summary>Which decel channel was used on the last read, for the settings page.</summary>
        public string DecelChannel { get; private set; } = "none";

        public TelemetrySample Read(PluginManager pm, StatusDataBase d, double time)
        {
            var x = new TelemetrySample { Time = time };

            // Brake: raw 0..1, falling back to SimHub's normalised 0..100.
            double? brake = GetDouble(pm, Raw + "Brake");
            x.Brake = Clamp01(brake ?? d.Brake / 100.0);

            double? speed = GetDouble(pm, Raw + "Speed");
            x.SpeedMs = speed ?? d.SpeedKmh / 3.6;

            x.LongAccel = ReadLongAccel(pm);

            object abs = pm.GetPropertyValue(Raw + "BrakeABSactive");
            x.AbsAvailable = abs != null;
            x.AbsActive = ToBool(abs);

            x.YawRate = GetDouble(pm, Raw + "YawRate");

            x.InPitLane = ToBool(pm.GetPropertyValue(Raw + "OnPitRoad")) || d.IsInPitLane != 0;

            double? surface = GetDouble(pm, Raw + "PlayerTrackSurface");
            x.OffTrack = surface.HasValue && (int)surface.Value == TrackSurfaceOffTrack;

            double? flags = GetDouble(pm, Raw + "SessionFlags");
            if (flags.HasValue)
            {
                int f = (int)(long)flags.Value;
                x.YellowFlag = (f & (FlagYellow | FlagYellowWaving | FlagCaution | FlagCautionWaving)) != 0;
            }
            else
            {
                x.YellowFlag = d.Flag_Yellow != 0;
            }

            x.IsReplay = ToBool(pm.GetPropertyValue(Raw + "IsReplayPlaying"));

            // The raw lap distance is what the .ibt carries too; the length follows from it.
            double? lapDist = GetDouble(pm, Raw + "LapDist");
            double? lapPct = GetDouble(pm, Raw + "LapDistPct");
            if (lapDist.HasValue && lapDist.Value >= 0)
            {
                x.LapDistM = lapDist;
                x.TrackLengthM = lapPct.HasValue && lapPct.Value > 0.05 ? lapDist / lapPct : (d.TrackLength > 0 ? d.TrackLength : (double?)null);
            }
            return x;
        }

        /// <summary>
        /// Longitudinal acceleration in m/s². Prefers the 360 Hz sub-samples (<c>LongAccel_ST</c>,
        /// six values per 60 Hz tick), averaged to cut noise without adding lag; then the 60 Hz
        /// value. Null (so the engine drops to the ABS / threshold layer) if neither exists.
        /// </summary>
        private double? ReadLongAccel(PluginManager pm)
        {
            var st = pm.GetPropertyValue(Raw + "LongAccel_ST") as IEnumerable;
            if (st != null && !(st is string))
            {
                double sum = 0;
                int n = 0;
                foreach (var v in st)
                {
                    double? dv = ToDouble(v);
                    if (dv.HasValue) { sum += dv.Value; n++; }
                }
                if (n > 0)
                {
                    DecelChannel = "LongAccel_ST (360 Hz)";
                    return sum / n;
                }
            }

            double? la = GetDouble(pm, Raw + "LongAccel");
            if (la.HasValue)
            {
                DecelChannel = "LongAccel (60 Hz)";
                return la;
            }

            DecelChannel = "none";
            return null;
        }

        /// <summary>Stable per-car key: SimHub's car id (the iRacing car path), else the car model name.</summary>
        public string CarKey(StatusDataBase d)
        {
            if (!string.IsNullOrWhiteSpace(d.CarId)) return d.CarId.Trim();
            if (!string.IsNullOrWhiteSpace(d.CarModel)) return d.CarModel.Trim();
            return "";
        }

        /// <summary>
        /// Identifies the session: sim, track, session type and iRacing's session number and id,
        /// plus the car. Any change means a new session, which starts learning from scratch.
        /// </summary>
        public string SessionKey(PluginManager pm, StatusDataBase d, string car)
        {
            return string.Join(" | ", GameName, car, d.TrackId, d.SessionTypeName,
                GetDouble(pm, Raw + "SessionUniqueID"), GetDouble(pm, Raw + "SessionNum"));
        }

        /// <summary>iRacing's raw lap counter and session time are what the .ibt is split on.</summary>
        public bool TryReadLapClock(PluginManager pm, StatusDataBase d, out int sessionNum, out double sessionTime, out int lap)
        {
            double? rawLap = GetDouble(pm, Raw + "Lap");
            sessionNum = (int)(GetDouble(pm, Raw + "SessionNum") ?? 0);
            sessionTime = GetDouble(pm, Raw + "SessionTime") ?? -1;
            lap = (int)(rawLap ?? 0);
            return rawLap.HasValue;
        }

        private static double? GetDouble(PluginManager pm, string name)
        {
            return ToDouble(pm.GetPropertyValue(name));
        }

        private static double? ToDouble(object v)
        {
            if (v == null) return null;
            if (v is bool b) return b ? 1 : 0;
            try
            {
                double d = Convert.ToDouble(v);
                return double.IsNaN(d) || double.IsInfinity(d) ? (double?)null : d;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool ToBool(object v)
        {
            if (v == null) return false;
            if (v is bool b) return b;
            double? d = ToDouble(v);
            return d.HasValue && d.Value != 0;
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }
    }
}
