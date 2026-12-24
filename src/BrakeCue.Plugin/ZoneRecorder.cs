using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BrakeCue.Core;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Writes every braking zone of a session to its own folder: <c>samples.csv</c> (each tick:
    /// pedal, speed, decel, the sim's ABS flag, what the cue said, and per-wheel slip and speed where
    /// the sim has them) and <c>zones.csv</c> (one line
    /// per zone). It shows what a sim actually reports, and it is the measurement for judging whether
    /// the cue helps. Files are appended off SimHub's data thread, in order.
    /// </summary>
    internal sealed class ZoneRecorder
    {
        private const string SampleHeader = "zone,t,brake,speed_kmh,decel,abs,over_limit,closeness,predicted,signal,haptic,band,learned_limit,learned_limit_brake,"
            + "slip_fl,slip_fr,slip_rl,slip_rr,wheel_fl,wheel_fr,wheel_rl,wheel_rr";
        private const string ZoneHeader = "zone,start,duration,entry_kmh,exit_kmh,max_brake,peak_decel,abs_time,score,learned,reject,grip,presses";

        private readonly string _root;
        private string _dir;
        private int _zone;
        private Task _write = Task.FromResult(0);
        private bool _failed;

        public ZoneRecorder(string root)
        {
            _root = root;
        }

        /// <summary>Starts a new folder; nothing is written until the first zone ends.</summary>
        public void StartSession(string sessionKey)
        {
            string name = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + " " + sessionKey;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            _dir = Path.Combine(_root, name.Length > 150 ? name.Substring(0, 150) : name);
            _zone = 0;
        }

        public void Add(ZoneResult r, double grip)
        {
            if (_dir == null || r.Zone == null || r.Zone.Samples.Count == 0) return;
            int zone = ++_zone;
            var z = r.Zone;
            var samples = new StringBuilder();
            foreach (var x in z.Samples)
            {
                samples.AppendLine(string.Join(",", zone, F(x.Time - z.StartTime, 3), F(x.Brake, 3), F(x.SpeedMs * 3.6, 1), F(x.Decel, 2),
                    x.AbsActive ? 1 : 0, x.OverLimit ? 1 : 0, F(x.Closeness, 3), F(x.PredictedCloseness, 3), x.Signal,
                    F(x.HapticLevel, 0), x.BandStartKmh, F(x.LearnedLimit, 2), F(x.LearnedLimitBrake, 3),
                    Wheels(x.WheelSlip, 3), Wheels(x.WheelSpeed, 2)));
            }

            double absTime = 0;
            for (int i = 1; i < z.Samples.Count; i++)
                if (z.Samples[i].AbsActive) absTime += z.Samples[i].Time - z.Samples[i - 1].Time;
            string zoneLine = string.Join(",", zone, F(z.StartTime, 2), F(z.Duration, 2), F(z.StartSpeedMs * 3.6, 1),
                F(z.Samples[z.Samples.Count - 1].SpeedMs * 3.6, 1), F(z.MaxBrake, 3), F(z.Samples.Max(x => x.Decel), 2),
                F(absTime, 2), F(r.Score, 3), r.Learned ? 1 : 0, Csv(r.RejectReason), F(grip, 3), r.Presses) + Environment.NewLine;

            string dir = _dir;
            _write = _write.ContinueWith(_ =>
            {
                if (_failed) return;
                try
                {
                    Directory.CreateDirectory(dir);
                    Append(Path.Combine(dir, "samples.csv"), SampleHeader, samples.ToString());
                    Append(Path.Combine(dir, "zones.csv"), ZoneHeader, zoneLine);
                }
                catch (Exception ex)
                {
                    _failed = true; // one log line, not one per zone
                    SimHub.Logging.Current.Error("BrakeCue: zone recording stopped: " + ex.Message);
                }
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// Ends the session's recording. The task completes once its files are written, with the
        /// folder, or null when no zone was recorded.
        /// </summary>
        public Task<string> FinishSession()
        {
            string dir = _dir;
            int zones = _zone;
            _dir = null;
            return _write.ContinueWith(_ => zones > 0 && !_failed ? dir : null, TaskScheduler.Default);
        }

        /// <summary>
        /// Marks a zone the driver says felt wrong: the one in progress, or the last one when off the
        /// brake. Telemetry uses these to find the cases to fix first.
        /// </summary>
        public void Flag(bool inZone, double sessionTime)
        {
            string dir = _dir;
            if (dir == null) return;
            int zone = inZone ? _zone + 1 : _zone;
            if (zone == 0) return;
            string line = zone + "," + F(sessionTime, 2) + "," + (inZone ? 1 : 0) + Environment.NewLine;
            _write = _write.ContinueWith(_ =>
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    Append(Path.Combine(dir, "flags.csv"), "zone,t,in_zone", line);
                }
                catch (Exception ex)
                {
                    SimHub.Logging.Current.Error("BrakeCue: could not record flag: " + ex.Message);
                }
            }, TaskScheduler.Default);
        }

        /// <summary>Waits for pending writes, e.g. when SimHub closes.</summary>
        public void Flush()
        {
            try { _write.Wait(TimeSpan.FromSeconds(5)); }
            catch (AggregateException) { /* logged by the write */ }
        }

        private static void Append(string path, string header, string text)
        {
            if (!File.Exists(path)) text = header + Environment.NewLine + text;
            File.AppendAllText(path, text, Encoding.UTF8);
        }

        private static string F(double v, int decimals)
        {
            return v.ToString("F" + decimals, CultureInfo.InvariantCulture);
        }

        /// <summary>Four cells, empty when the sim has no per-wheel data.</summary>
        private static string Wheels(double[] v, int decimals)
        {
            if (v == null || v.Length != 4) return ",,,";
            return string.Join(",", v.Select(w => F(w, decimals)));
        }

        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
