using System;

using System.Globalization;
using System.IO;

namespace BrakeCuePlugin
{
    /// <summary>
    /// A/B test: the cue is switched on and off in blocks of laps, and every switch is logged so the
    /// sim's own telemetry (RaceRoom .r3t, iRacing .ibt) can be split by condition afterwards. The
    /// engine keeps running and learning while the cue is off, so the "on" laps never start cold.
    /// Blocks come in pairs, one on and one off, the order alternating (ABBA ...), so the driver
    /// getting faster through a session, fuel burn and tyre wear fall evenly on both conditions.
    /// The switch happens at the start/finish line, so every lap is entirely one condition.
    /// </summary>
    internal sealed class AbTest
    {
        private const string Header = "utc,sim,car,track,session_num,session_time,lap,cue";

        private readonly string _root;
        private readonly Random _rng = new Random();
        private bool? _firstPairStartsOn;
        private string _file;
        private string _prefix;
        private int _lap = int.MinValue;
        private bool _failed;

        public AbTest(string root)
        {
            _root = root;
        }

        /// <summary>True unless a test is running and this lap is an "off" lap.</summary>
        public bool CueOn { get; private set; } = true;

        public bool Active => _file != null;

        public void StartSession(string sim, string car, string track)
        {
            Stop();
            string name = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + " " + car + " " + track + ".csv";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            _file = Path.Combine(_root, name);
            _prefix = string.Join(",", Csv(sim), Csv(car), Csv(track));
            _failed = false;
        }

        /// <summary>Back to normal: the cue is on and nothing is logged.</summary>
        public void Stop()
        {
            _file = null;
            _lap = int.MinValue;
            _firstPairStartsOn = null;
            CueOn = true;
        }

        /// <summary>
        /// Call every tick while driving; acts only when the lap counter changes. Lap, session time
        /// and session number are the sim's own where it has them (see
        /// <see cref="ISimTelemetry.TryReadLapClock"/>): they are what its telemetry file is split on.
        /// </summary>
        public void Update(int lap, double sessionTime, int sessionNum, int blockLaps)
        {
            if (_file == null) return;
            if (lap == _lap) return;
            _lap = lap;

            // Only the first pair is drawn; after that the order alternates (on-off, off-on, ...), so
            // neither condition is systematically later in the stint, with less fuel and more practice.
            int block = Math.Max(lap, 0) / Math.Max(blockLaps, 1);
            if (_firstPairStartsOn == null) _firstPairStartsOn = _rng.Next(2) == 0;
            bool startsOn = (block / 2 % 2 == 0) == _firstPairStartsOn.Value;
            CueOn = (block % 2 == 0) == startsOn;

            Write(string.Join(",", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), _prefix, sessionNum,
                sessionTime.ToString("0.000", CultureInfo.InvariantCulture), lap, CueOn ? "on" : "off"));
        }

        private void Write(string line)
        {
            if (_failed) return;
            try
            {
                Directory.CreateDirectory(_root);
                bool fresh = !File.Exists(_file);
                File.AppendAllText(_file, (fresh ? Header + Environment.NewLine : "") + line + Environment.NewLine);
            }
            catch (Exception ex)
            {
                // A missing log makes the laps unusable for the test, but must never stop the cue.
                _failed = true;
                SimHub.Logging.Current.Warn("BrakeCue: A/B log could not be written: " + ex.Message);
            }
        }

        private static string Csv(string s)
        {
            s = s ?? "";
            return s.IndexOfAny(new[] { ',', '"', '\n' }) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
