using System;
using System.Collections.Generic;

namespace BrakeCue.Core
{
    /// <summary>
    /// Training mode: a short tap on the pedal where to brake for the next corner. It is an adaptive
    /// staircase, as used to find perception thresholds: a step later after a stop that kept the
    /// corner's usual minimum speed, a step earlier after one that lost it. So it settles where
    /// braking later starts to cost speed, and one lucky lap cannot set the standard (a driver's
    /// own brake points scatter by -8..+16 m from lap to lap, Mugello BMW).
    /// Why the brake point: across three A/B sessions in three GT3 cars, braking later in the same
    /// corner went with a faster corner in every car (r = -0.35) and cost no minimum speed, while how
    /// hard the driver braked made no difference (ABS caps the decel). The one session in which the
    /// cue moved the brake point later was the one it made faster.
    /// Corners are learned per session from where braking starts (lap distance), like everything else.
    /// </summary>
    public sealed class BrakeCoach
    {
        /// <summary>Braking that starts within this distance (m) of a known corner belongs to it.</summary>
        private const double MatchM = 60;
        /// <summary>The tap only looks this far (m) ahead; further out it is not this corner's yet.</summary>
        private const double LookAheadM = 250;
        /// <summary>A brake point only counts against one approached at a similar speed (km/h).</summary>
        private const double EntryToleranceKmh = 6;
        /// <summary>Speed this far (km/h) back above the corner's minimum means the corner is done.</summary>
        private const double ExitRiseKmh = 3;
        private const double MaxPassSec = 8;
        /// <summary>Braking this much (m) before the target counts as not having tried it.</summary>
        private const double IgnoredTapM = 5;
        /// <summary>Clean passes a corner needs before it is coached.</summary>
        private const int MinPasses = 2;
        /// <summary>A stop that sheds less speed (km/h) is a dab in a kink, not a corner to coach.</summary>
        private const double MinDropKmh = 15;
        /// <summary>Recent passes the usual minimum and approach speeds are the median of.</summary>
        private const int MinSpeedWindow = 5;
        /// <summary>
        /// Two passes in a row braking this far (m) from the point, on the same side, move the point
        /// to where the driver braked. The first pass of a session is no anchor: in RaceRoom at
        /// Zandvoort a lap-1 pass at 175 km/h left Tarzan's point 47 m past where every later lap,
        /// at 251 km/h, braked (and every one of them was ruled out by its approach speed), and an
        /// out lap left it 30 m early, to be caught up 1.5 m a lap.
        /// </summary>
        private const double ReanchorM = 10;

        private sealed class Corner
        {
            public double FirstM;       // where braking started on the first pass, or the last re-anchor
            public double GoodM;        // the staircase's current brake point
            public readonly List<double> EntryKmh = new List<double>(); // recent approach speeds
            public readonly List<double> MinKmh = new List<double>();   // recent minimum speeds
            public double TargetM;
            public int Passes;
            public PassRecord Last;     // the pass before, while it can still re-anchor the point
        }

        private sealed class PassRecord
        {
            public double StartM, EntryKmh, MinKmh;
            public double OffsetM;      // where braking started against the point then in force (+ = later)
            public bool Held;
        }

        private sealed class Pass
        {
            public Corner Corner;
            public double StartM, StartTime, EntryKmh, MinKmh = double.MaxValue;
            public double TargetM = double.NaN; // the corner's point on this approach, once it is coached
            public double ReleasedTime, ReleasedKmh;
            public bool Released, Invalid;
            public bool? StartLapValid;
        }

        private readonly List<Corner> _corners = new List<Corner>();
        private Pass _pass;
        private Corner _tapped;     // corner already tapped on this approach
        private bool _waitForRelease; // telemetry was interrupted: no pass until the pedal comes off
        private double _tapUntil = double.NegativeInfinity;
        private double _trackLength;

        /// <summary>Corners learned this session.</summary>
        public int Corners => _corners.Count;

        /// <summary>The corners learned this session: where the coach asks to brake, and how often each was driven.</summary>
        public IEnumerable<KeyValuePair<double, int>> CornerList
        {
            get { foreach (var c in _corners) yield return new KeyValuePair<double, int>(c.GoodM, c.Passes); }
        }

        /// <summary>True while the tap plays.</summary>
        public bool Tapping { get; private set; }

        /// <summary>Lap distance (m) of the next coached brake point, NaN when none is near.</summary>
        public double NextTargetM { get; private set; } = double.NaN;

        /// <summary>Last pass: where braking started relative to the target (m, + = later). NaN if none.</summary>
        public double LastDeltaM { get; private set; } = double.NaN;

        /// <summary>How far the coached brake points have moved this session, averaged over corners (m, + = later).</summary>
        public double LastGainM { get; private set; } = double.NaN;

        public void Reset()
        {
            _corners.Clear();
            _pass = null;
            _waitForRelease = false;
            _tapped = null;
            _tapUntil = double.NegativeInfinity;
            Tapping = false;
            NextTargetM = LastDeltaM = LastGainM = double.NaN;
        }

        /// <summary>
        /// Telemetry stopped (game paused, a gap): a pass in progress cannot be judged. Kept open, it
        /// ran into the time limit on resume and counted the speed it had when the game paused as
        /// the corner's minimum.
        /// </summary>
        public void Interrupt()
        {
            _pass = null;
            _waitForRelease = true; // a stop that goes on after the pause starts mid-corner: not a pass
            _tapUntil = double.NegativeInfinity;
            Tapping = false;
        }

        public void Update(TelemetrySample x, BrakeCueSettings s)
        {
            Tapping = false;
            if (!x.LapDistM.HasValue || x.IsReplay)
            {
                _pass = null;
                return;
            }
            if (x.TrackLengthM.HasValue && x.TrackLengthM.Value > 100) _trackLength = x.TrackLengthM.Value;
            double dist = x.LapDistM.Value;
            double kmh = x.SpeedMs * 3.6;
            bool braking = x.Brake > s.ZoneStartBrake;

            if (_pass != null) TrackPass(x, s, dist, kmh, braking);
            if (_waitForRelease && !braking) _waitForRelease = false;
            if (_pass == null && braking && !_waitForRelease && x.SpeedMs > s.ZoneMinSpeedMs && !x.InPitLane)
                StartPass(x, dist, kmh);

            NextTargetM = double.NaN;
            if (_pass != null || x.InPitLane) return;

            // Approaching: tap where the foot should hit, one reaction time ahead of the target.
            Corner next = null;
            double ahead = double.MaxValue;
            foreach (var c in _corners)
            {
                if (c.Passes < MinPasses) continue;
                double d = Forward(dist, c.TargetM);
                if (d < LookAheadM && d < ahead) { ahead = d; next = c; }
            }
            if (next == null) { _tapped = null; return; }
            NextTargetM = next.TargetM;
            if (_tapped != next && ahead <= x.SpeedMs * s.CueLeadTimeSec)
            {
                _tapped = next;
                _tapUntil = x.Time + s.CoachTapSec;
            }
            Tapping = s.BrakeCoachEnabled && x.Time < _tapUntil;
        }

        private void StartPass(TelemetrySample x, double dist, double kmh)
        {
            Corner corner = null;
            double best = MatchM;
            foreach (var c in _corners)
            {
                double d = Math.Abs(Signed(dist, c.GoodM));
                if (d < best) { best = d; corner = c; }
            }
            _pass = new Pass
            {
                Corner = corner,
                StartM = dist,
                StartTime = x.Time,
                EntryKmh = kmh,
                // A coached corner has its point whether or not the tap has played yet: braking before
                // the tap is braking before the point, no evidence either way. Without it such a pass
                // counted as a later point that held, and the point walked away from the driver.
                TargetM = corner != null && corner.Passes >= MinPasses ? corner.TargetM : double.NaN,
                StartLapValid = x.LapValid,
            };
            if (corner != null) _tapped = corner; // braking already: no tap until the next approach
        }

        private void TrackPass(TelemetrySample x, BrakeCueSettings s, double dist, double kmh, bool braking)
        {
            var p = _pass;
            if (x.OffTrack || x.InPitLane || x.YellowFlag || (x.YawRate.HasValue && Math.Abs(x.YawRate.Value) > s.MaxYawRate))
                p.Invalid = true;
            // Invalidated during the pass (track limits): a cut corner keeps its speed.
            if (p.StartLapValid == true && x.LapValid == false) p.Invalid = true;
            if (kmh < p.MinKmh) p.MinKmh = kmh;
            if (x.Brake < s.ZoneEndBrake && !p.Released)
            {
                p.Released = true;
                p.ReleasedTime = x.Time;
                p.ReleasedKmh = kmh;
            }
            // Pressing again straight after coming off, no faster than then, is the same stop (as the
            // engine sees it, ZoneRejoinSec): a dab to finish slowing down is not a corner to coach.
            if (p.Released && braking && x.Time - p.ReleasedTime <= s.ZoneRejoinSec && kmh <= p.ReleasedKmh + 2)
                p.Released = false;

            bool exited = p.Released && kmh > p.MinKmh + ExitRiseKmh;
            bool nextCorner = p.Released && braking; // a chicane: the second part is its own corner
            if (exited || nextCorner || x.Time - p.StartTime > MaxPassSec || x.InPitLane)
            {
                Finish(p, s);
                _pass = null;
            }
        }

        private void Finish(Pass p, BrakeCueSettings s)
        {
            var c = p.Corner;
            if (p.Invalid || p.EntryKmh - p.MinKmh < MinDropKmh) return;
            if (c == null)
            {
                c = new Corner { FirstM = p.StartM, GoodM = p.StartM, TargetM = p.StartM };
                _corners.Add(c);
            }
            LastDeltaM = double.IsNaN(p.TargetM) ? double.NaN : Signed(p.TargetM, p.StartM);

            // Held: kept the corner's usual minimum speed, not its best, which only ever ratchets up.
            bool held = c.MinKmh.Count == 0 || p.MinKmh >= Median(c.MinKmh) - s.CoachMinSpeedToleranceKmh;
            // Comparable: approached at the speed of the corner's recent passes. Against the first
            // pass's speed, a race start or an out lap ruled out every pass after it.
            bool comparable = c.EntryKmh.Count == 0 || Math.Abs(p.EntryKmh - Median(c.EntryKmh)) <= EntryToleranceKmh;
            bool tried = double.IsNaN(p.TargetM) || Signed(p.TargetM, p.StartM) > -IgnoredTapM;
            var pass = new PassRecord
            {
                StartM = p.StartM, EntryKmh = p.EntryKmh, MinKmh = p.MinKmh,
                OffsetM = Signed(c.GoodM, p.StartM), Held = held,
            };
            Push(c.MinKmh, p.MinKmh);
            Push(c.EntryKmh, p.EntryKmh);
            c.Passes++;

            if (Reanchor(c, c.Last, pass))
            {
                c.Last = null;
            }
            else
            {
                if (c.Passes > 1 && comparable)
                {
                    if (!held) c.GoodM = Wrap(c.GoodM - s.CoachStepM);     // cost speed: a step earlier
                    else if (tried) c.GoodM = Wrap(c.GoodM + s.CoachStepM); // kept it: a step later
                    // braked well before the point: no evidence either way, ask for the same point again
                }
                c.Last = pass;
            }
            c.TargetM = c.GoodM;

            double sum = 0;
            foreach (var k in _corners) sum += Signed(k.FirstM, k.GoodM);
            LastGainM = sum / _corners.Count;
        }

        /// <summary>
        /// Two passes in a row braked well away from the point, on the same side, approached at
        /// speeds alike: the point is not where this driver brakes (it came from a race start or an
        /// out lap, or it was never tried). It moves to the earlier of the two, the cautious one,
        /// and the staircase goes on from there. Braking later only counts if both kept the corner's
        /// minimum speed; one lucky lap still cannot set the point.
        /// </summary>
        private bool Reanchor(Corner c, PassRecord a, PassRecord b)
        {
            if (a == null) return false;
            bool early = a.OffsetM < -ReanchorM && b.OffsetM < -ReanchorM;
            bool late = a.OffsetM > ReanchorM && b.OffsetM > ReanchorM && a.Held && b.Held;
            if (!(early || late) || Math.Abs(a.EntryKmh - b.EntryKmh) > EntryToleranceKmh) return false;

            c.GoodM = c.FirstM = Signed(a.StartM, b.StartM) < 0 ? b.StartM : a.StartM;
            c.MinKmh.Clear();
            c.MinKmh.Add(a.MinKmh);
            c.MinKmh.Add(b.MinKmh);
            c.EntryKmh.Clear();
            c.EntryKmh.Add(a.EntryKmh);
            c.EntryKmh.Add(b.EntryKmh);
            return true;
        }

        private static void Push(List<double> window, double v)
        {
            window.Add(v);
            if (window.Count > MinSpeedWindow) window.RemoveAt(0);
        }

        private static double Median(List<double> xs)
        {
            var sorted = new List<double>(xs);
            sorted.Sort();
            int n = sorted.Count;
            return n % 2 == 1 ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
        }

        /// <summary>Distance driving forward from a to b, across the start/finish line.</summary>
        private double Forward(double a, double b)
        {
            double d = b - a;
            if (_trackLength > 0) d = ((d % _trackLength) + _trackLength) % _trackLength;
            return d < 0 ? double.MaxValue : d;
        }

        /// <summary>b relative to a (m, + = further along the lap), the short way round.</summary>
        private double Signed(double a, double b)
        {
            double d = b - a;
            if (_trackLength > 0)
            {
                d = ((d % _trackLength) + _trackLength) % _trackLength;
                if (d > _trackLength / 2) d -= _trackLength;
            }
            return d;
        }

        private double Wrap(double m)
        {
            return _trackLength > 0 ? ((m % _trackLength) + _trackLength) % _trackLength : m;
        }
    }
}
