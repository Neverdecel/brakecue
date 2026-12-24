using System;
using System.Globalization;
using BrakeCue.Core;
using GameReaderCommon;
using SimHub.Plugins;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Reads Assetto Corsa EVO (SimHub's "AssettoCorsaEVO") from SimHub's raw copy of the game's
    /// shared memory (<c>ACEVORawData</c>: Graphics, Physics, StaticInfo). Knocked kerbs and bumps
    /// are not a lockup signal here: the physics page's longitudinal accelerometer is calibrated
    /// like RaceRoom's (<see cref="AccelCalibration"/>), and ABS comes from the game's own
    /// <c>absInAction</c> flag. Until the accelerometer is calibrated the engine runs on the
    /// ABS / pedal layer. The game reports lap position, so the brake-point coach works.
    /// </summary>
    internal sealed class AssettoCorsaEvoTelemetry : ISimTelemetry
    {
        // ACEVO_STATUS: 0 = off, 1 = replay, 2 = live, 3 = paused.
        private const double StatusReplay = 1;
        private const double StatusPaused = 3;
        private const double StatusOff = 0;

        private readonly AccelCalibration _calibration = new AccelCalibration();

        public string GameName => "AssettoCorsaEVO";

        public string DecelChannel { get; private set; } = "none";

        public TelemetrySample Read(PluginManager pm, StatusDataBase d, double time)
        {
            object raw = d.GetRawDataObject();
            if (raw == null) return null;

            double? status = RawFields.GetDouble(raw, "Graphics.status");
            if (status == StatusOff || status == StatusPaused) return null;

            object physics = RawFields.Get(raw, "Physics");
            object graphics = RawFields.Get(raw, "Graphics");

            var x = new TelemetrySample { Time = time };

            // Physics.brake is 0..1, the raw pedal the game uses.
            x.Brake = Clamp01(RawFields.GetDouble(physics, "brake") ?? d.Brake / 100.0);
            x.SpeedMs = (RawFields.GetDouble(physics, "speedKmh") ?? d.SpeedKmh) / 3.6;

            // accG is [lateral, vertical, longitudinal] in g for EVO; the calibration learns the
            // sign and scale from the change in speed, so a future swap of axes stays safe.
            double? accel = ArrayValue(physics, "accG", 2);
            if (accel.HasValue && _calibration.Add(time, x.SpeedMs, accel.Value))
            {
                SimHub.Logging.Current.Info(string.Format(CultureInfo.InvariantCulture,
                    "BrakeCue: Assetto Corsa EVO accG[2] calibrated, factor {0} (fitted {1:F2})", _calibration.Factor, _calibration.Slope));
            }
            if (accel.HasValue && _calibration.Factor.HasValue)
            {
                x.LongAccel = accel.Value * _calibration.Factor.Value;
                DecelChannel = "accG[2] × " + _calibration.Factor.Value.ToString("0.##", CultureInfo.InvariantCulture);
            }
            else
            {
                DecelChannel = accel.HasValue ? "calibrating (brake hard once or twice)" : "none";
            }

            // absInAction is ABS actually modulating the brakes. abs is its 0..1 intensity.
            double? absInAction = RawFields.GetDouble(physics, "absInAction");
            double? abs = RawFields.GetDouble(physics, "abs");
            x.AbsActive = (absInAction ?? 0) > 0.5 || (abs ?? 0) > 0.01;

            // The driver's ABS level lives in the graphics page. A car without ABS, or with the
            // aid switched off, reports 0, and then a decel drop is a real lockup.
            double? absLevel = RawFields.GetDouble(graphics, "electronics.abs_level");
            x.AbsAvailable = (absLevel ?? d.ABSLevel) > 0;

            double yaw = d.OrientationYawVelocity * Math.PI / 180.0;
            x.YawRate = double.IsNaN(yaw) || double.IsInfinity(yaw) ? (double?)null : yaw;

            x.WheelSpeed = DoubleArray(physics, "wheelAngularSpeed"); // recording only
            x.OffTrack = (RawFields.GetDouble(physics, "numberOfTyresOut") ?? 0) > 0.5;
            // ACEVO_CAR_LOCATION: 1 = pit lane, 2 = pit entry, 3 = pit exit, 4 = track.
            double? location = RawFields.GetDouble(graphics, "car_location");
            x.InPitLane = d.IsInPitLane != 0 || (location.HasValue && location.Value >= 1 && location.Value <= 3);
            x.YellowFlag = d.Flag_Yellow != 0;
            x.IsReplay = status == StatusReplay || d.IsGameReplay;
            if (d.TrackLength > 0)
            {
                x.LapDistM = d.TrackPositionMeters;
                x.TrackLengthM = d.TrackLength;
            }
            return x;
        }

        public string CarKey(StatusDataBase d)
        {
            if (!string.IsNullOrWhiteSpace(d.CarId)) return d.CarId.Trim();
            if (!string.IsNullOrWhiteSpace(d.CarModel)) return d.CarModel.Trim();
            return "";
        }

        /// <summary>The game has no session id; car, track and session type are what there is.</summary>
        public string SessionKey(PluginManager pm, StatusDataBase d, string car)
        {
            return string.Join(" | ", GameName, car, d.TrackIdWithConfig, d.SessionTypeName);
        }

        private static double? ArrayValue(object owner, string field, int index)
        {
            Array values = RawFields.Get(owner, field) as Array;
            if (values == null || index < 0 || index >= values.Length) return null;
            try
            {
                double v = Convert.ToDouble(values.GetValue(index));
                return double.IsNaN(v) || double.IsInfinity(v) ? (double?)null : v;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static double[] DoubleArray(object owner, string field)
        {
            Array values = RawFields.Get(owner, field) as Array;
            if (values == null) return null;

            var result = new double[values.Length];
            try
            {
                for (int i = 0; i < values.Length; i++)
                {
                    double v = Convert.ToDouble(values.GetValue(i));
                    if (double.IsNaN(v) || double.IsInfinity(v)) return null;
                    result[i] = v;
                }
            }
            catch (Exception)
            {
                return null;
            }
            return result;
        }

        /// <summary>No session clock of its own that a telemetry file could be matched on.</summary>
        public bool TryReadLapClock(PluginManager pm, StatusDataBase d, out int sessionNum, out double sessionTime, out int lap)
        {
            sessionNum = 0;
            sessionTime = -1;
            lap = 0;
            return false;
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }
    }
}
