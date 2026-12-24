using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BrakeCue.Core;

namespace BrakeCue.Replay
{
    /// <summary>
    /// Usage: BrakeCue.Replay &lt;recording folder&gt; [Setting=value ...], e.g. CueOnset=0.7
    /// Feeds every recorded tick back through a fresh engine (as a new session would) and prints how
    /// busy the pedal was, next to what was recorded live. The live numbers come from the code that
    /// was running then; the replay ones from the code as it is now.
    /// </summary>
    internal static class Program
    {
        private sealed class Tick
        {
            public int Zone;
            public double Time, Brake, SpeedKmh, Decel;
            public bool Abs;
            public string Signal;
            public double Haptic;
            public double[] WheelSlip; // null in recordings without per-wheel data
        }

        private static int Main(string[] args)
        {
            bool coach = args.Length >= 1 && File.Exists(args[0]) && args[0].EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            if (args.Length < 1 || !(coach || Directory.Exists(args[0])))
            {
                Console.Error.WriteLine("usage: BrakeCue.Replay <recording folder> | <ticks.csv>  [Setting=value ...]");
                return 1;
            }

            var settings = new BrakeCueSettings();
            foreach (var arg in args.Skip(1))
            {
                var kv = arg.Split('=');
                var prop = typeof(BrakeCueSettings).GetProperty(kv[0]);
                if (prop == null || kv.Length != 2) { Console.Error.WriteLine("unknown setting: " + arg); return 1; }
                prop.SetValue(settings, Convert.ChangeType(kv[1], prop.PropertyType, CultureInfo.InvariantCulture));
            }
            if (coach) return CoachReplay.Run(args[0], settings);

            var ticks = Load(args[0]);
            bool absCar = ticks.Any(t => t.Abs);
            var engine = new CueEngine(settings);
            engine.SetProfile(new CarProfile("replay", 40));
            var replayed = new List<(Tick tick, CueState state)>();
            var grip = new List<double>();
            var results = new List<ZoneResult>();
            string dump = Environment.GetEnvironmentVariable("REPLAY_DUMP");
            engine.ZoneFinished += r =>
            {
                grip.Add(engine.Profile.Grip);
                results.Add(r);
                if (!string.IsNullOrEmpty(dump)) Dump(dump, results.Count, r, engine.Profile.Grip);
            };
            if (!string.IsNullOrEmpty(dump))
            {
                Directory.CreateDirectory(dump);
                File.Delete(Path.Combine(dump, "samples.csv"));
                File.Delete(Path.Combine(dump, "zones.csv"));
            }
            Tick last = null;
            foreach (var zone in ticks.GroupBy(t => t.Zone))
            {
                // The recording holds the ticks on the pedal only. Off it, the car coasted from the
                // last speed to the next: the engine needs those ticks to tell a second press in the
                // same stop from the next corner.
                if (last != null) Coast(engine, last, zone.First(), absCar);
                foreach (var t in zone)
                {
                    engine.Update(new TelemetrySample
                    {
                        Time = t.Time,
                        Brake = t.Brake,
                        SpeedMs = t.SpeedKmh / 3.6,
                        LongAccel = -t.Decel,
                        AbsActive = t.Abs,
                        AbsAvailable = absCar,
                        WheelSlip = t.WheelSlip,
                    });
                    replayed.Add((t, engine.State.Clone()));
                    last = t;
                }
            }
            if (last != null) Coast(engine, last, null, absCar);
            engine.Interrupt();

            Console.WriteLine($"{ticks.Count} ticks in {ticks.Select(t => t.Zone).Distinct().Count()} zones, ABS car: {absCar}");
            Console.WriteLine($"as the engine splits them now: {results.Count} zones, {results.Count(r => r.Presses > 1)} with a second press, {results.Count(r => r.Learned)} learned from");
            Console.WriteLine();
            Console.WriteLine("                         live     replay");
            Report("pedal active", ticks.Select(t => t.Haptic > 0), replayed.Select(r => r.state.HapticLevel > 0));
            foreach (var s in new[] { "Approach", "AtLimit", "EaseOff", "OverLimit" })
                Report(s, ticks.Select(t => t.Signal == s), replayed.Select(r => r.state.Signal.ToString() == s));
            Console.WriteLine($"{"thumps (no ABS in it)",-22} {Thumps(ticks.Select(t => (t.Zone, t.Signal, t.Abs))),8} {Thumps(replayed.Select(r => (r.tick.Zone, r.state.Signal.ToString(), r.tick.Abs))),9}");
            if (Environment.GetEnvironmentVariable("REPLAY_LIST_THUMPS") == "1")
            {
                Console.WriteLine("live thumps:   " + ListThumps(ticks.Select(t => (t.Zone, t.Time, t.Signal))));
                Console.WriteLine("replay thumps: " + ListThumps(replayed.Select(r => (r.tick.Zone, r.tick.Time, r.state.Signal.ToString()))));
            }
            Console.WriteLine($"{"signal changes / zone",-22} {Changes(ticks.Select(t => (t.Zone, t.Signal))),8:F1} {Changes(replayed.Select(r => (r.tick.Zone, r.state.Signal.ToString()))),9:F1}");
            Console.WriteLine($"{"shortest signals < 0.25 s",-22} {Short(ticks.Select(t => (t.Zone, t.Signal))),8} {Short(replayed.Select(r => (r.tick.Zone, r.state.Signal.ToString()))),9}");
            Console.WriteLine($"{"ABS warned (buzz first)",-22} {Warned(ticks.Select(t => (t.Zone, t.Signal, t.Abs))),8:P0} {Warned(replayed.Select(r => (r.tick.Zone, r.state.Signal.ToString(), r.tick.Abs))),9:P0}");
            if (grip.Count > 0)
                Console.WriteLine($"{"grip min / max / end",-22} {"",8} {grip.Min(),5:F2} / {grip.Max():F2} / {grip[grip.Count - 1]:F2}");

            Console.WriteLine();
            Console.WriteLine("learned at the end   zones  best decel  ABS decel  ABS pedal (onsets, held clean)");
            foreach (var b in engine.Profile.Bands)
                Console.WriteLine($"  {b.BandStartKmh,3}-{b.BandStartKmh + 40,-3} km/h {b.Samples,8} {b.PeakDecel,11:F1} {b.LimitDecel,10:F1} {b.BestLimitBrake(),10:F2} ({b.LimitBrake:F2} from {b.LimitSamples}, {b.CleanBrake:F2})");
            return 0;
        }

        /// <summary>
        /// Off-pedal ticks from the end of one recorded zone to the start of the next (or for a
        /// second after the last one), at 60 Hz with the speed drawn straight between the two.
        /// A long gap is only filled for its first second: by then the stop is over either way.
        /// </summary>
        private static void Coast(CueEngine engine, Tick from, Tick to, bool absCar)
        {
            const double dt = 1 / 60.0;
            double gap = to == null ? 1.0 : to.Time - from.Time;
            double toKmh = to == null ? from.SpeedKmh : to.SpeedKmh;
            for (double t = dt; t < Math.Min(gap, 1.0) - dt / 2; t += dt)
            {
                double kmh = from.SpeedKmh + (toKmh - from.SpeedKmh) * t / gap;
                engine.Update(new TelemetrySample { Time = from.Time + t, SpeedMs = kmh / 3.6, LongAccel = 0, AbsAvailable = absCar });
            }
        }

        /// <summary>Writes a zone as the plugin's recorder would, so the replay can be analysed like a recording.</summary>
        private static void Dump(string dir, int zone, ZoneResult r, double grip)
        {
            string F(double v, int d) => v.ToString("F" + d, CultureInfo.InvariantCulture);
            var z = r.Zone;
            var lines = new List<string>();
            double absTime = 0;
            for (int i = 0; i < z.Samples.Count; i++)
            {
                var x = z.Samples[i];
                if (i > 0 && x.AbsActive) absTime += x.Time - z.Samples[i - 1].Time;
                lines.Add(string.Join(",", zone, F(x.Time - z.StartTime, 3), F(x.Brake, 3), F(x.SpeedMs * 3.6, 1), F(x.Decel, 2),
                    x.AbsActive ? 1 : 0, x.OverLimit ? 1 : 0, F(x.Closeness, 3), F(x.PredictedCloseness, 3), x.Signal,
                    F(x.HapticLevel, 0), x.BandStartKmh, F(x.LearnedLimit, 2), F(x.LearnedLimitBrake, 3), ",,,", ",,,"));
            }
            Append(Path.Combine(dir, "samples.csv"), "zone,t,brake,speed_kmh,decel,abs,over_limit,closeness,predicted,signal,haptic,band,learned_limit,learned_limit_brake,"
                + "slip_fl,slip_fr,slip_rl,slip_rr,wheel_fl,wheel_fr,wheel_rl,wheel_rr", lines);
            Append(Path.Combine(dir, "zones.csv"), "zone,start,duration,entry_kmh,exit_kmh,max_brake,peak_decel,abs_time,score,learned,reject,grip,presses", new[]
            {
                string.Join(",", zone, F(z.StartTime, 2), F(z.Duration, 2), F(z.StartSpeedMs * 3.6, 1), F(z.Samples[z.Samples.Count - 1].SpeedMs * 3.6, 1),
                    F(z.MaxBrake, 3), F(z.Samples.Max(x => x.Decel), 2), F(absTime, 2), F(r.Score, 3), r.Learned ? 1 : 0,
                    string.IsNullOrEmpty(r.RejectReason) ? "" : "\"" + r.RejectReason + "\"", F(grip, 3), r.Presses),
            });
        }

        private static void Append(string path, string header, IEnumerable<string> lines)
        {
            if (!File.Exists(path)) File.WriteAllText(path, header + Environment.NewLine);
            File.AppendAllLines(path, lines);
        }

        private static void Report(string name, IEnumerable<bool> live, IEnumerable<bool> replay)
        {
            var l = live.ToList();
            var r = replay.ToList();
            Console.WriteLine($"{name,-22} {(double)l.Count(x => x) / l.Count,8:P0} {(double)r.Count(x => x) / r.Count,9:P0}");
        }

        private static double Changes(IEnumerable<(int zone, string signal)> xs)
        {
            var list = xs.ToList();
            int zones = list.Select(x => x.zone).Distinct().Count();
            int changes = 0;
            for (int i = 1; i < list.Count; i++)
                if (list[i].zone == list[i - 1].zone && list[i].signal != list[i - 1].signal) changes++;
            return (double)changes / Math.Max(1, zones);
        }

        /// <summary>Where each thump episode starts: zone and seconds into it.</summary>
        private static string ListThumps(IEnumerable<(int zone, double time, string signal)> xs)
        {
            var list = xs.ToList();
            var starts = new List<string>();
            double zoneStart = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (i == 0 || list[i].zone != list[i - 1].zone) zoneStart = list[i].time;
                bool starts_ = list[i].signal == "OverLimit" && (i == 0 || list[i - 1].zone != list[i].zone || list[i - 1].signal != "OverLimit");
                if (starts_) starts.Add($"z{list[i].zone}@{list[i].time - zoneStart:F2}");
            }
            return string.Join(" ", starts);
        }

        /// <summary>Thump episodes, and in brackets how many had no ABS at all (a bump or false lockup).</summary>
        private static string Thumps(IEnumerable<(int zone, string signal, bool abs)> xs)
        {
            var list = xs.ToList();
            int episodes = 0, withoutAbs = 0;
            bool sawAbs = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].signal != "OverLimit") continue;
                bool starts = i == 0 || list[i - 1].zone != list[i].zone || list[i - 1].signal != "OverLimit";
                if (starts) { episodes++; sawAbs = false; }
                sawAbs |= list[i].abs;
                bool ends = i == list.Count - 1 || list[i + 1].zone != list[i].zone || list[i + 1].signal != "OverLimit";
                if (ends && !sawAbs) withoutAbs++;
            }
            return $"{episodes} ({withoutAbs})";
        }

        /// <summary>Share of zones with ABS where the at-limit buzz played before ABS first came on: warned in time.</summary>
        private static double Warned(IEnumerable<(int zone, string signal, bool abs)> xs)
        {
            var list = xs.ToList();
            int onsets = 0, warned = 0;
            bool buzz = false, sawAbs = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (i == 0 || list[i].zone != list[i - 1].zone) buzz = sawAbs = false;
                if (list[i].abs && !sawAbs) { sawAbs = true; onsets++; if (buzz) warned++; }
                buzz |= list[i].signal == "AtLimit";
            }
            return onsets == 0 ? 0 : (double)warned / onsets;
        }

        /// <summary>Signals (other than silence) that lasted under 0.25 s: too short to read a rhythm from.</summary>
        private static int Short(IEnumerable<(int zone, string signal)> xs)
        {
            var list = xs.ToList();
            int count = 0, run = 0;
            for (int i = 0; i < list.Count; i++)
            {
                bool same = i > 0 && list[i].zone == list[i - 1].zone && list[i].signal == list[i - 1].signal;
                run = same ? run + 1 : 1;
                bool endsHere = i == list.Count - 1 || list[i + 1].zone != list[i].zone || list[i + 1].signal != list[i].signal;
                if (endsHere && list[i].signal != "None" && run < 15) count++;
            }
            return count;
        }

        private static List<Tick> Load(string dir)
        {
            var starts = new Dictionary<int, double>();
            foreach (var row in Rows(Path.Combine(dir, "zones.csv")))
                starts[int.Parse(row["zone"])] = D(row["start"]);
            var ticks = new List<Tick>();
            foreach (var row in Rows(Path.Combine(dir, "samples.csv")))
            {
                int zone = int.Parse(row["zone"]);
                ticks.Add(new Tick
                {
                    Zone = zone,
                    Time = starts[zone] + D(row["t"]),
                    Brake = D(row["brake"]),
                    SpeedKmh = D(row["speed_kmh"]),
                    Decel = D(row["decel"]),
                    Abs = row["abs"] == "1",
                    Signal = row["signal"],
                    Haptic = D(row["haptic"]),
                    WheelSlip = Wheels(row, "slip_"),
                });
            }
            return ticks;
        }

        private static IEnumerable<Dictionary<string, string>> Rows(string path)
        {
            string[] header = null;
            foreach (var line in File.ReadLines(path))
            {
                var cells = line.TrimStart('﻿').Split(',');
                if (header == null) { header = cells; continue; }
                var row = new Dictionary<string, string>();
                for (int i = 0; i < header.Length && i < cells.Length; i++) row[header[i]] = cells[i];
                yield return row;
            }
        }

        private static double[] Wheels(Dictionary<string, string> row, string prefix)
        {
            var v = new double[4];
            string[] corners = { "fl", "fr", "rl", "rr" };
            for (int i = 0; i < 4; i++)
            {
                if (!row.TryGetValue(prefix + corners[i], out string cell) || cell == "") return null;
                v[i] = D(cell);
            }
            return v;
        }

        private static double D(string s)
        {
            return double.Parse(s, CultureInfo.InvariantCulture);
        }
    }
}
