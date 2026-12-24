using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BrakeCue.Core;

namespace BrakeCue.Replay
{
    /// <summary>
    /// Usage: BrakeCue.Replay &lt;ticks.csv&gt; [Setting=value ...]
    /// Runs a whole session, every tick and not only the braking zones, through a fresh engine
    /// to see what the brake-point coach makes of real driving: which corners it finds, where it
    /// would tap, and where the driver braked. The csv (t, brake, speed, long_accel, abs, lap_dist,
    /// track_length, yaw, pit, off_track, lap, and optionally lap_valid and yellow) comes from an
    /// iRacing .ibt or a raceroom-mcp .r3t; see tools/ab/export_ticks.py.
    /// The driver did not feel these taps, so this shows placement, not the effect.
    /// </summary>
    internal static class CoachReplay
    {
        public static int Run(string path, BrakeCueSettings settings)
        {
            settings.BrakeCoachEnabled = true;
            var engine = new CueEngine(settings);
            engine.SetProfile(new CarProfile("replay", settings.SpeedBandWidthKmh));
            var header = new Dictionary<string, int>();
            int lastLap = int.MinValue;
            double tapAt = double.NaN;
            bool wasBraking = false;
            var perLap = new List<string>();
            var deltas = new List<double>();

            foreach (var line in File.ReadLines(path))
            {
                var c = line.Split(',');
                if (header.Count == 0) { for (int i = 0; i < c.Length; i++) header[c[i]] = i; continue; }
                double D(string k) => double.Parse(c[header[k]], CultureInfo.InvariantCulture);
                var x = new TelemetrySample
                {
                    Time = D("t"), Brake = D("brake"), SpeedMs = D("speed"), LongAccel = D("long_accel"),
                    AbsActive = D("abs") > 0, AbsAvailable = true, YawRate = D("yaw"),
                    LapDistM = D("lap_dist"), TrackLengthM = D("track_length"),
                    InPitLane = D("pit") > 0, OffTrack = D("off_track") > 0,
                    LapValid = header.ContainsKey("lap_valid") ? D("lap_valid") > 0.5 : (bool?)null,
                    YellowFlag = header.ContainsKey("yellow") && D("yellow") > 0,
                };
                int lap = (int)D("lap");
                if (lap != lastLap)
                {
                    if (lastLap != int.MinValue) perLap.Add($"lap {lastLap}: {engine.Coach.Corners} corners, gain so far {engine.Coach.LastGainM:+0.0;-0.0} m");
                    lastLap = lap;
                }
                engine.Update(x);
                if (engine.State.Signal == CueSignal.BrakeHere && double.IsNaN(tapAt)) tapAt = x.LapDistM.Value;
                bool braking = x.Brake > settings.ZoneStartBrake;
                if (braking && !wasBraking && !double.IsNaN(tapAt))
                {
                    // Where the foot hit against where the tap asked (tap + one reaction time).
                    deltas.Add(x.LapDistM.Value - (tapAt + x.SpeedMs * settings.CueLeadTimeSec));
                    tapAt = double.NaN;
                }
                if (!braking && engine.State.Signal != CueSignal.BrakeHere && double.IsNaN(engine.Coach.NextTargetM)) tapAt = double.NaN;
                wasBraking = braking;
            }
            perLap.ForEach(Console.WriteLine);
            Console.WriteLine("corners (coached brake point m: passes): " + string.Join("  ",
                engine.Coach.CornerList.OrderBy(k => k.Key).Select(k => $"{k.Key:F0}:{k.Value}")));
            if (deltas.Count > 0)
            {
                var s = deltas.OrderBy(v => v).ToList();
                Console.WriteLine($"taps followed by braking: {s.Count}; driver braked vs the coach's point (m, + = later): "
                    + $"median {s[s.Count / 2]:+0.0;-0.0}, 10-90 % {s[s.Count / 10]:+0.0;-0.0} .. {s[s.Count * 9 / 10]:+0.0;-0.0}");
            }
            return 0;
        }
    }
}
