using System;
using System.Globalization;
using BrakeCue.Core;
using GameReaderCommon;
using SimHub.Plugins;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Reads Forza Motorsport (2023, SimHub's "FM8") from SimHub's raw copy of the Data Out UDP packet
    /// (<c>FM8Packet</c>). Data Out has no ABS flag, so every car is treated as having no ABS: over the
    /// limit is a lockup seen as a drop in deceleration. The accelerometer is calibrated like
    /// RaceRoom's (<see cref="AccelCalibration"/>); until then the engine runs on the pedal layer.
    /// There is no lap distance either, so the brake-point coach stays idle.
    /// </summary>
    internal sealed class ForzaMotorsportTelemetry : ISimTelemetry
    {
        private readonly AccelCalibration _calibration = new AccelCalibration();

        public string GameName => "FM8";

        public string DecelChannel { get; private set; } = "none";

        public TelemetrySample Read(PluginManager pm, StatusDataBase d, double time)
        {
            object raw = d.GetRawDataObject();
            // IsRaceOn is 0 in menus and while paused.
            if (RawFields.GetDouble(raw, "IsRaceOn") == 0) return null;

            var x = new TelemetrySample { Time = time };
            double? brake = RawFields.GetDouble(raw, "Brake"); // 0..255
            x.Brake = Clamp01(brake.HasValue ? brake.Value / 255.0 : d.Brake / 100.0);
            x.SpeedMs = RawFields.GetDouble(raw, "Speed") ?? d.SpeedKmh / 3.6;

            double? accel = RawFields.GetDouble(raw, "AccelerationZ");
            if (accel.HasValue && _calibration.Add(time, x.SpeedMs, accel.Value))
            {
                SimHub.Logging.Current.Info(string.Format(CultureInfo.InvariantCulture,
                    "BrakeCue: Forza AccelerationZ calibrated, factor {0} (fitted {1:F2})", _calibration.Factor, _calibration.Slope));
            }
            if (accel.HasValue && _calibration.Factor.HasValue)
            {
                x.LongAccel = accel.Value * _calibration.Factor.Value;
                DecelChannel = "AccelerationZ × " + _calibration.Factor.Value.ToString("0.##", CultureInfo.InvariantCulture);
            }
            else
            {
                DecelChannel = accel.HasValue ? "calibrating (brake hard once or twice)" : "none";
            }

            x.YawRate = RawFields.GetDouble(raw, "AngularVelocityY");
            x.WheelSlip = Wheels(raw, "TireSlipRatio");
            x.WheelSpeed = Wheels(raw, "WheelRotationSpeed");
            x.InPitLane = d.IsInPitLane != 0;
            x.YellowFlag = d.Flag_Yellow != 0;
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
            double? ordinal = RawFields.GetDouble(d.GetRawDataObject(), "CarOrdinal");
            return ordinal.HasValue ? "car " + ordinal.Value.ToString(CultureInfo.InvariantCulture) : "";
        }

        /// <summary>Data Out has no session id; car, track and SimHub's session type are what there is.</summary>
        public string SessionKey(PluginManager pm, StatusDataBase d, string car)
        {
            return string.Join(" | ", GameName, car, d.TrackId, d.SessionTypeName,
                RawFields.GetDouble(d.GetRawDataObject(), "TrackOrdinal"));
        }

        private static readonly string[] Corners = { "FrontLeft", "FrontRight", "RearLeft", "RearRight" };

        private static double[] Wheels(object raw, string prefix)
        {
            var v = new double[4];
            for (int i = 0; i < 4; i++)
            {
                double? w = RawFields.GetDouble(raw, prefix + Corners[i]);
                if (!w.HasValue) return null;
                v[i] = w.Value;
            }
            return v;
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
