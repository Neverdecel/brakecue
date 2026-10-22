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
            State.CueOnset = EffectiveOnset(stats);
            State.CuePeak = Math.Max(State.CueOnset + 0.01, EffectivePeak(stats));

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
            State.CueIntensity = State.OverLimit ? 0 : Shape(closeness, State.CueOnset, State.CuePeak);
            UpdateHaptic();

            _zone.Record(new ZoneSample
            {
                Time = x.Time,
                Brake = x.Brake,
                SpeedMs = speedMs,
                Decel = State.Decel,
                Closeness = closeness,
                OverLimit = State.OverLimit,
                BandStartKmh = band,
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
            UpdateHaptic();
        }

        /// <summary>
        /// Folds buzz and thump into the one strength + frequency pair a single SimHub effect plays,
        /// so the device never averages two frequencies together.
        /// </summary>
        private void UpdateHaptic()
        {
            if (_muted)
            {
                State.HapticLevel = 0;
                State.HapticFrequency = _s.BuzzFrequencyHz;
            }
            else if (State.OverLimit)
            {
                State.HapticLevel = Clamp100(_s.ThumpStrength);
                State.HapticFrequency = _s.ThumpFrequencyHz;
            }
            else
            {
                State.HapticLevel = State.CueIntensity * Clamp100(_s.BuzzStrength);
                State.HapticFrequency = _s.BuzzFrequencyHz;
            }
        }

        private static double Clamp100(double v)
        {
            return v < 0 ? 0 : v > 100 ? 100 : v;
        }

        public double EffectiveOnset(BandStats band)
        {
            if (_s.OverrideCueOnset) return _s.ManualCueOnset;
            if (band != null && band.Samples >= _s.MinSamplesPerBand && band.CueOnset.HasValue) return band.CueOnset.Value;
            return _s.DefaultCueOnset;
        }

        public double EffectivePeak(BandStats band)
        {
            if (_s.OverrideCuePeak) return _s.ManualCuePeak;
            if (band != null && band.Samples >= _s.MinSamplesPerBand && band.CuePeak.HasValue) return band.CuePeak.Value;
            return _s.DefaultCuePeak;
        }

        /// <summary>
        /// Maps Closeness onto cue strength: silent below onset, smooth rise to full at peak.
        /// Smoothstep keeps the start gentle, since a sudden step reads as an event, not a level.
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
