using System;
using System.Collections.Generic;

namespace BrakeCue.Core
{
    /// <summary>
    /// The sim-independent core: feed it one <see cref="TelemetrySample"/> per tick and read
    /// <see cref="State"/>. Owns braking-zone detection, picks the signal layer, blends the
    /// gain-based and learned-limit Closeness, applies the trail-braking layer, and hands
    /// finished zones to the learner.
    /// </summary>
    /// <remarks>
    /// Not thread-safe by itself; the plugin serialises access with <see cref="SyncRoot"/>.
    /// </remarks>
    public sealed class CueEngine
    {
        private BrakeCueSettings _s;
        private BrakingZone _zone;
        private double _lastTime = double.NaN;
        private double _overLimitUntil = double.NegativeInfinity;
        private bool _muted;
        private readonly HapticPattern _pattern = new HapticPattern();
        private double _lastCloseness = double.NaN;
        private double _lastPredictTime;
        private double _closenessRate;
        private double _signalSince;

        private const double RateSmoothing = 0.3;
        private const double MaxLead = 0.15;
        private const double TrailTrendSec = 0.15;
        private const double AbsWindowSec = 0.15;
        private readonly List<KeyValuePair<double, bool>> _abs = new List<KeyValuePair<double, bool>>();
        private const double RatioFallTolerance = 0.02;
        private readonly List<KeyValuePair<double, double>> _trail = new List<KeyValuePair<double, double>>();
        private const double ReleaseDrop = 0.05; // pedal this far below the zone's peak = releasing

        public CueEngine(BrakeCueSettings settings)
        {
            _s = settings ?? new BrakeCueSettings();
        }

        public object SyncRoot { get; } = new object();

        public CueState State { get; } = new CueState();

        public CarProfile Profile { get; private set; }

        /// <summary>Raised after a zone has been scored (and learned from, if accepted).</summary>
        public event Action<ZoneResult> ZoneFinished;

        public BrakeCueSettings Settings
        {
            get { return _s; }
            set { _s = value ?? new BrakeCueSettings(); }
        }

        /// <summary>Switches to another car's profile; any zone in progress is dropped.</summary>
        public void SetProfile(CarProfile profile)
        {
            Profile = profile;
            _zone = null;
            ResetOutputs();
            State.ZonesLearned = profile?.ZonesLearned ?? 0;
        }

        /// <summary>Call when telemetry stops (game paused / exited) so no zone spans the gap.</summary>
        public void Interrupt()
        {
            if (_zone != null) _zone.Reject("telemetry interrupted");
            EndZone();
            _lastTime = double.NaN;
        }

        public void Update(TelemetrySample x)
        {
            double gap = double.IsNaN(_lastTime) ? 0 : x.Time - _lastTime;
            _lastTime = x.Time;
            if (gap < 0 || gap > _s.MaxSampleGapSec)
            {
                if (_zone != null) _zone.Reject("telemetry gap");
                EndZone();
            }

            UpdateZoneLifecycle(x);

            if (_zone == null)
            {
                ResetOutputs();
                return;
            }

            if (x.InPitLane) _zone.Reject("pit lane");
            if (x.YellowFlag) _zone.Reject("yellow flag");
            if (x.OffTrack) _zone.Reject("off track");
            if (x.IsReplay) _zone.Reject("replay");
            if (x.YawRate.HasValue && Math.Abs(x.YawRate.Value) > _s.MaxYawRate) _zone.Reject("spin");

            double speedMs = Math.Max(0, x.SpeedMs);
            int band = Profile != null ? Profile.BandStartFor(speedMs) : BandStart(speedMs);
            BandStats stats = Profile?.FindBand(band);

            State.InZone = true;
            State.SpeedBand = band;
            State.BandSamples = stats?.Samples ?? 0;
            State.LearnedLimit = LimitModel.LimitDecel(Profile, speedMs, _s);
            State.LearnedLimitBrake = LimitModel.LimitBrake(Profile, speedMs, _s);
            State.LearnedWeight = State.LearnedLimit > 0 ? LimitModel.Weight(Profile, speedMs, _s) : 0;
            State.CueOnset = _s.CueOnset;
            State.CuePeak = Math.Max(State.CueOnset + 0.01, _s.CuePeak);

            bool overLimit;
            double closeness;
            if (x.LongAccel.HasValue)
                closeness = DecelGainLayer(x, speedMs, out overLimit);
            else
                closeness = AbsThresholdLayer(x, out overLimit);

            // Safety: no cue at a crawl or in the pit lane. Below the cue speed a "lockup" is just the
            // car coming to rest, so it must not reach the learner as over-limit either.
            bool slow = speedMs < _s.MinCueSpeedMs;
            _muted = slow || x.InPitLane;
            if (overLimit && !slow) _overLimitUntil = x.Time + _s.OverLimitHoldSec;
            State.OverLimit = !slow && (overLimit || x.Time < _overLimitUntil);
            if (State.OverLimit) closeness = 1;

            State.Closeness = closeness;
            State.PredictedCloseness = Predict(x.Time, closeness);
            State.CueIntensity = State.OverLimit ? 0 : Shape(State.PredictedCloseness, State.CueOnset, State.CuePeak);
            State.Signal = HoldSignal(PickSignal(x), x.Time);
            _pattern.Render(State.Signal, State.CueIntensity, x.Time, _s);
            State.HapticLevel = _pattern.Level;
            State.HapticFrequency = _pattern.Frequency;

            _zone.Record(new ZoneSample
            {
                Time = x.Time,
                Brake = x.Brake,
                SpeedMs = speedMs,
                Decel = State.Decel,
                Closeness = closeness,
                OverLimit = State.OverLimit,
                BandStartKmh = band,
                AbsActive = x.AbsActive,
                PredictedCloseness = State.PredictedCloseness,
                Signal = State.Signal,
                HapticLevel = State.HapticLevel,
                LearnedLimit = State.LearnedLimit,
                LearnedLimitBrake = State.LearnedLimitBrake,
            });
        }

        /// <summary>Layer 3: decel gain, blended with the learned limit.</summary>
        private double DecelGainLayer(TelemetrySample x, double speedMs, out bool overLimit)
        {
            State.Source = SignalSource.DecelGain;
            double decel = -x.LongAccel.Value;
            State.Decel = decel;

            bool lockup = _zone.UpdateDecel(x.Time, x.Brake, decel, x.AbsActive, x.AbsAvailable);
            overLimit = AbsWorking(x) || lockup;

            State.DecelGain = _zone.Gain;
            State.PeakGain = _zone.PeakGain;

            double closeness = _zone.GainCloseness;
            if (State.LearnedWeight > 0)
            {
                double learned = Clamp01(decel / State.LearnedLimit);
                closeness = (1 - State.LearnedWeight) * closeness + State.LearnedWeight * learned;
            }

            // Pedal against the learned ABS pedal at this speed. It only drives "ease off" while
            // releasing; mixing it into Closeness made Closeness jump with every pedal wobble.
            State.TrailRatio = State.LearnedLimitBrake > 0 ? x.Brake / State.LearnedLimitBrake : 0;
            return Clamp01(closeness);
        }

        /// <summary>Layer 4: no decel channel, so the pedal against a threshold, and the ABS flag.</summary>
        private double AbsThresholdLayer(TelemetrySample x, out bool overLimit)
        {
            State.Source = SignalSource.AbsThreshold;
            State.Decel = 0;
            State.DecelGain = 0;
            State.PeakGain = 0;
            State.TrailRatio = 0;
            _zone.UpdateBrakeOnly(x.Brake);

            double threshold = State.LearnedLimitBrake > 0 ? State.LearnedLimitBrake : _s.FallbackBrakeThreshold;
            threshold = Math.Max(0.05, threshold);
            double closeness = Clamp01(x.Brake / threshold);
            overLimit = AbsWorking(x) || (!x.AbsAvailable && x.Brake > threshold + 0.05);
            return closeness;
        }

        private void UpdateZoneLifecycle(TelemetrySample x)
        {
            if (_zone == null)
            {
                if (x.Brake > _s.ZoneStartBrake && x.SpeedMs > _s.ZoneMinSpeedMs)
                    _zone = new BrakingZone(_s, x.Time, x.SpeedMs);
            }
            else if (x.Brake < _s.ZoneEndBrake)
            {
                EndZone();
            }
        }

        private void EndZone()
        {
            if (_zone == null) return;
            var zone = _zone;
            _zone = null;
            if (zone.Samples.Count == 0) return;

            var result = ZoneLearner.Finish(zone, Profile, _s);
            State.ZoneScore = result.Score;
            State.LastZoneRejectReason = result.RejectReason;
            State.ZonesLearned = Profile?.ZonesLearned ?? 0;
            ZoneFinished?.Invoke(result);
        }

        private void ResetOutputs()
        {
            State.InZone = false;
            State.Closeness = 0;
            State.CueIntensity = 0;
            State.OverLimit = false;
            State.DecelGain = 0;
            State.PeakGain = 0;
            State.TrailRatio = 0;
            State.Decel = 0;
            State.Source = SignalSource.None;
            _overLimitUntil = double.NegativeInfinity;
            _muted = false;
            _lastCloseness = double.NaN;
            _closenessRate = 0;
            _trail.Clear();
            _abs.Clear();
            State.PredictedCloseness = 0;
            State.Signal = CueSignal.None;
            _pattern.Reset(_s);
            State.HapticLevel = _pattern.Level;
            State.HapticFrequency = _pattern.Frequency;
        }

        /// <summary>
        /// Where Closeness will be <see cref="BrakeCueSettings.CueLeadTimeSec"/> from now at the current
        /// rate of approach. Feeling a vibration and reacting to it takes ~150–250 ms, plus SimHub and
        /// pedal latency, so a cue on the present always lands late on the initial hit.
        /// Only approaching counts: backing off never brings the cue forward.
        /// </summary>
        private double Predict(double time, double closeness)
        {
            if (!double.IsNaN(_lastCloseness) && time > _lastPredictTime)
            {
                double rate = (closeness - _lastCloseness) / (time - _lastPredictTime);
                _closenessRate += RateSmoothing * (rate - _closenessRate);
            }
            _lastCloseness = closeness;
            _lastPredictTime = time;
            // Capped: on the initial hit Closeness rises several units a second, and an uncapped
            // look-ahead called "at the limit" while the car was at half of it.
            return Clamp01(closeness + Math.Min(MaxLead, Math.Max(0, _closenessRate) * _s.CueLeadTimeSec));
        }

        /// <summary>
        /// One signal per phase of the stop, so they never compete. While applying: approach pulses,
        /// then a steady buzz at the limit. While releasing: silent unless the pedal is too much for
        /// the falling grip (ease off). Over the limit wins everywhere. Small hysteresis keeps a value
        /// hovering on a boundary from flicking between two patterns.
        /// </summary>
        /// <summary>
        /// A rhythm needs time to be recognised: at 2-8 pulses a second, a pattern that lasts 100 ms
        /// says nothing and just reads as noise. So a signal plays for at least
        /// <see cref="BrakeCueSettings.MinSignalSec"/> before it gives way, except to the thump (past
        /// the limit is always urgent) and to silence when the cue is muted.
        /// </summary>
        private CueSignal HoldSignal(CueSignal next, double time)
        {
            CueSignal current = State.Signal;
            if (next != current)
            {
                bool held = current != CueSignal.None && time - _signalSince < _s.MinSignalSec;
                if (held && next != CueSignal.OverLimit && !_muted) return current;
                _signalSince = time;
            }
            return next;
        }

        private CueSignal PickSignal(TelemetrySample x)
        {
            if (_muted) return CueSignal.None;
            if (State.OverLimit) return CueSignal.OverLimit;

            bool releasing = x.Brake < Math.Max(_zone.MaxBrake, x.Brake) - ReleaseDrop;
            if (!releasing) _trail.Clear();
            if (releasing)
            {
                if (!_s.TrailCueEnabled || State.LearnedLimitBrake <= 0) return CueSignal.None;
                double ratio = x.Brake / State.LearnedLimitBrake;
                double enter = State.Signal == CueSignal.EaseOff ? _s.TrailWarnRatio - 0.05 : _s.TrailWarnRatio;
                return ratio >= enter && !RatioFalling(x.Time, ratio) ? CueSignal.EaseOff : CueSignal.None;
            }

            double atLimit = State.Signal == CueSignal.AtLimit ? 0.9 : 1.0;
            if (State.CueIntensity >= atLimit) return CueSignal.AtLimit;
            return State.CueIntensity > 0 ? CueSignal.Approach : CueSignal.None;
        }

        /// <summary>
        /// Maps Closeness onto cue progress: 0 below onset, smooth rise to 1 at peak. It sets the
        /// approach pulse rate; smoothstep keeps the start gentle, so the first pulses ease in.
        /// </summary>
        public static double Shape(double closeness, double onset, double peak)
        {
            if (closeness <= onset) return 0;
            if (closeness >= peak) return 1;
            double t = (closeness - onset) / (peak - onset);
            return t * t * (3 - 2 * t);
        }

        /// <summary>
        /// ABS that is actually working, not a blip: active for <see cref="BrakeCueSettings.AbsConfirmSec"/>
        /// of the last <see cref="AbsWindowSec"/>. Most ABS events on a bumpy track last one tick
        /// (16 ms) as a wheel unloads; held for the thump's minimum time, each one became a quarter
        /// second of "past the limit" while the driver was not braking past it.
        /// </summary>
        private bool AbsWorking(TelemetrySample x)
        {
            if (_s.AbsConfirmSec <= 0) return x.AbsActive;
            _abs.Add(new KeyValuePair<double, bool>(x.Time, x.AbsActive));
            while (_abs.Count > 0 && x.Time - _abs[0].Key > AbsWindowSec) _abs.RemoveAt(0);
            double active = 0;
            for (int i = 1; i < _abs.Count; i++)
                if (_abs[i].Value) active += _abs[i].Key - _abs[i - 1].Key;
            return x.AbsActive && active >= _s.AbsConfirmSec - 1e-9;
        }

        /// <summary>
        /// Whether pedal / limit pedal has been falling over the last <see cref="TrailTrendSec"/>. The
        /// danger while releasing is holding pedal as speed and grip fall away (the ratio climbs or
        /// stays); a driver already releasing faster than the grip drops needs no warning.
        /// Until there is enough history it counts as falling, so the cue never fires on a guess.
        /// </summary>
        private bool RatioFalling(double time, double ratio)
        {
            _trail.Add(new KeyValuePair<double, double>(time, ratio));
            // Keep exactly one sample at least the trend window old at the front.
            while (_trail.Count >= 2 && time - _trail[1].Key >= TrailTrendSec) _trail.RemoveAt(0);
            var then = _trail[0];
            if (time - then.Key < TrailTrendSec) return true;
            return ratio < then.Value - RatioFallTolerance;
        }

        private int BandStart(double speedMs)
        {
            int w = Math.Max(1, _s.SpeedBandWidthKmh);
            return (int)Math.Floor(speedMs * 3.6 / w) * w;
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }
    }
}
