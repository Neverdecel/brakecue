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
            x.OffTrack = AnyTyreOff(raw);
            double? lapValid = RawFields.GetDouble(raw, "CurrentLapValid");
            x.LapValid = lapValid == 1 ? true : lapValid == 0 ? false : (bool?)null;
            x.InPitLane = d.IsInPitLane != 0;
            x.YellowFlag = d.Flag_Yellow != 0;
            x.IsReplay = RawFields.GetDouble(raw, "GameInReplay") == 1;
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

        public string SessionKey(PluginManager pm, StatusDataBase d, string car)
        {
            return string.Join(" | ", GameName, car, d.TrackIdWithConfig, d.SessionTypeName,
                RawFields.GetDouble(d.GetRawDataObject(), "SessionIteration"));
        }

        /// <summary>
        /// The physics clock and lap counter raceroom-mcp's recorder writes to its .r3t files as
        /// SessionTime and Lap (completed laps + 1). RaceRoom has no session number: every session is
        /// a file of its own.
        /// </summary>
        public bool TryReadLapClock(PluginManager pm, StatusDataBase d, out int sessionNum, out double sessionTime, out int lap)
        {
            object raw = d.GetRawDataObject();
            double? time = RawFields.GetDouble(raw, "Player.GameSimulationTime");
            double? completed = RawFields.GetDouble(raw, "CompletedLaps");
            sessionNum = 0;
            sessionTime = time ?? -1;
            lap = (int)(completed ?? -1) + 1;
            return time.HasValue && completed.HasValue;
        }

        private static readonly string[] TyreSurfaces =
        {
            "TireOnMtrl.FrontLeft", "TireOnMtrl.FrontRight", "TireOnMtrl.RearLeft", "TireOnMtrl.RearRight",
        };

        /// <summary>
        /// A tyre on grass, dirt or gravel (TireOnMtrl: 1 tarmac, 2 grass, 3 dirt, 4 gravel, 5 rumble
        /// strip, -1 not available), as Assetto Corsa EVO's numberOfTyresOut counts any tyre. In
        /// recorded RaceRoom races no tyre left the tarmac while braking except in an off or a spin.
        /// </summary>
        private static bool AnyTyreOff(object raw)
        {
            foreach (var path in TyreSurfaces)
            {
                double? m = RawFields.GetDouble(raw, path);
                if (m >= 2 && m <= 4) return true;
            }
            return false;
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }
    }
}
