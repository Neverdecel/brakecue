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
        }

        private static int Main(string[] args)
        {
            if (args.Length < 1 || !Directory.Exists(args[0]))
            {
                Console.Error.WriteLine("usage: BrakeCue.Replay <recording folder>");
                return 1;
            }
            var ticks = Load(args[0]);
            bool absCar = ticks.Any(t => t.Abs);

            var settings = new BrakeCueSettings();
            foreach (var arg in args.Skip(1))
            {
                var kv = arg.Split('=');
                var prop = typeof(BrakeCueSettings).GetProperty(kv[0]);
                if (prop == null || kv.Length != 2) { Console.Error.WriteLine("unknown setting: " + arg); return 1; }
                prop.SetValue(settings, Convert.ChangeType(kv[1], prop.PropertyType, CultureInfo.InvariantCulture));
            }
            var engine = new CueEngine(settings);
            engine.SetProfile(new CarProfile("replay", 40));
            var replayed = new List<(Tick tick, CueState state)>();
            foreach (var zone in ticks.GroupBy(t => t.Zone))
            {
                Tick last = null;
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
                    });
                    replayed.Add((t, engine.State.Clone()));
                    last = t;
                }
                // The tick that ended the zone (pedal released) is not in the recording.
                engine.Update(new TelemetrySample { Time = last.Time + 1 / 60.0, SpeedMs = last.SpeedKmh / 3.6, LongAccel = 0, AbsAvailable = absCar });
            }

            Console.WriteLine($"{ticks.Count} ticks in {ticks.Select(t => t.Zone).Distinct().Count()} zones, ABS car: {absCar}");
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
            return 0;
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

        private static double D(string s)
        {
            return double.Parse(s, CultureInfo.InvariantCulture);
        }
    }
}
