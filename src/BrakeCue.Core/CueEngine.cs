using System;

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

        private const double RateSmoothing = 0.3;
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
            State.Signal = PickSignal(x);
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

        /// <summary>Layer 3: decel gain, blended with the learned limit, plus the trail-braking layer.</summary>
        private double DecelGainLayer(TelemetrySample x, double speedMs, out bool overLimit)
        {
            State.Source = SignalSource.DecelGain;
            double decel = -x.LongAccel.Value;
            State.Decel = decel;

            bool lockup = _zone.UpdateDecel(x.Time, x.Brake, decel, x.AbsActive);
            overLimit = x.AbsActive || lockup;

            State.DecelGain = _zone.Gain;
            State.PeakGain = _zone.PeakGain;

            double closeness = _zone.GainCloseness;
            if (State.LearnedWeight > 0)
            {
                double learned = Clamp01(decel / State.LearnedLimit);
                closeness = (1 - State.LearnedWeight) * closeness + State.LearnedWeight * learned;
            }

            closeness = Math.Max(closeness, TrailLayer(x));
            return Clamp01(closeness);
        }

        /// <summary>
        /// Trail-braking layer: while holding or releasing, compare the pedal against the learned
        /// lockup brake for the current speed. As speed (and downforce) drops, the same pedal
        /// gets closer to locking, and this raises Closeness before it happens.
        /// </summary>
        private double TrailLayer(TelemetrySample x)
        {
            State.TrailRatio = 0;
            if (!_s.TrailLayerEnabled || _zone.BrakeRising || State.LearnedLimitBrake <= 0) return 0;
            State.TrailRatio = x.Brake / State.LearnedLimitBrake;
            return State.LearnedWeight * Clamp01(State.TrailRatio);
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
            overLimit = x.AbsActive || (!x.AbsAvailable && x.Brake > threshold + 0.05);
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
            return Clamp01(closeness + Math.Max(0, _closenessRate) * _s.CueLeadTimeSec);
        }

        /// <summary>
        /// One signal per phase of the stop, so they never compete. While applying: approach pulses,
        /// then a steady buzz at the limit. While releasing: silent unless the pedal is too much for
        /// the falling grip (ease off). Over the limit wins everywhere. Small hysteresis keeps a value
        /// hovering on a boundary from flicking between two patterns.
        /// </summary>
        private CueSignal PickSignal(TelemetrySample x)
        {
            if (_muted) return CueSignal.None;
            if (State.OverLimit) return CueSignal.OverLimit;

            bool releasing = x.Brake < Math.Max(_zone.MaxBrake, x.Brake) - ReleaseDrop;
            if (releasing)
            {
                if (!_s.TrailCueEnabled || State.LearnedLimitBrake <= 0) return CueSignal.None;
                double ratio = x.Brake / State.LearnedLimitBrake;
                double enter = State.Signal == CueSignal.EaseOff ? _s.TrailWarnRatio - 0.05 : _s.TrailWarnRatio;
                return ratio >= enter ? CueSignal.EaseOff : CueSignal.None;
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
