using System;
using System.Globalization;
using BrakeCue.Core;
using GameReaderCommon;
using SimHub.Plugins;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Reads RaceRoom (R3E) telemetry from SimHub's raw shared-memory copy (<c>R3E.Data.Shared</c>).
    /// The longitudinal accelerometer's axis direction is not relied on: <see cref="AccelCalibration"/>
    /// learns it from the change in speed in the first hard stops and launches. Until then the engine
    /// runs on the ABS / pedal layer, so a wrong sign can never reach the pedal.
    /// </summary>
    internal sealed class RaceRoomTelemetry : ISimTelemetry
    {
        // AidSettings.Abs: -1 = not available, 0 = off, 1 = on, 5 = intervening now.
        private const int AbsOn = 1;
        private const int AbsIntervening = 5;

        private readonly AccelCalibration _calibration = new AccelCalibration();

        public string GameName => "RRRE";

        public string DecelChannel { get; private set; } = "none";

        public TelemetrySample Read(PluginManager pm, StatusDataBase d, double time)
        {
            object raw = d.GetRawDataObject();
            if (RawFields.GetDouble(raw, "GameInMenus") == 1 || RawFields.GetDouble(raw, "GamePaused") == 1) return null;

            var x = new TelemetrySample { Time = time };
            x.Brake = Clamp01(RawFields.GetDouble(raw, "BrakeRaw") ?? RawFields.GetDouble(raw, "Brake") ?? d.Brake / 100.0);
            x.SpeedMs = RawFields.GetDouble(raw, "CarSpeed") ?? d.SpeedKmh / 3.6;

            double? accel = RawFields.GetDouble(raw, "LocalAcceleration.Z");
            if (accel.HasValue && _calibration.Add(time, x.SpeedMs, accel.Value))
            {
                SimHub.Logging.Current.Info(string.Format(CultureInfo.InvariantCulture,
                    "BrakeCue: RaceRoom LocalAcceleration.Z calibrated, factor {0} (fitted {1:F2})", _calibration.Factor, _calibration.Slope));
            }
            if (accel.HasValue && _calibration.Factor.HasValue)
            {
                x.LongAccel = accel.Value * _calibration.Factor.Value;
                DecelChannel = "LocalAcceleration.Z × " + _calibration.Factor.Value.ToString("0.##", CultureInfo.InvariantCulture);
            }
            else
            {
                DecelChannel = accel.HasValue ? "calibrating (brake hard once or twice)" : "none";
            }

            double? abs = RawFields.GetDouble(raw, "AidSettings.Abs");
            x.AbsAvailable = abs.HasValue && abs.Value >= AbsOn;
            x.AbsActive = abs == AbsIntervening;

            x.YawRate = RawFields.GetDouble(raw, "Player.LocalAngularVelocity.Y");
            x.InPitLane = d.IsInPitLane != 0;
            x.YellowFlag = d.Flag_Yellow != 0;
            x.IsReplay = RawFields.GetDouble(raw, "GameInReplay") == 1;
            return x;
        }

        public string CarKey(StatusDataBase d)
        {
            if (!string.IsNullOrWhiteSpace(d.CarId)) return d.CarId.Trim();
            if (!string.IsNullOrWhiteSpace(d.CarModel)) return d.CarModel.Trim();
            return "";
        }

        public string SessionKey(PluginManager pm, StatusDataBase d, string car)
        {
            return string.Join(" | ", GameName, car, d.TrackIdWithConfig, d.SessionTypeName,
                RawFields.GetDouble(d.GetRawDataObject(), "SessionIteration"));
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }
    }
}
