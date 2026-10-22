using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using BrakeCue.Core;
using GameReaderCommon;
using SimHub.Plugins;

namespace BrakeCuePlugin
{
    /// <summary>
    /// SimHub entry point. The class is named <c>BrakeCue</c> because SimHub prefixes plugin
    /// properties with the plugin type name, giving <c>BrakeCue.Closeness</c> etc.
    /// </summary>
    [PluginDescription("Perception-tuned brake haptics: a cue for how close you are to the braking limit, learned per car and speed band.")]
    [PluginAuthor("BrakeCue")]
    [PluginName("BrakeCue")]
    public class BrakeCue : IPlugin, IDataPlugin, IWPFSettingsV2
    {
        private const string SettingsName = "GeneralSettings";
        private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(30);

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly ISimTelemetry[] _sims = { new IRacingTelemetry(), new RaceRoomTelemetry() };
        private ISimTelemetry _sim;
        private CueEngine _engine;
        private ProfileStore _store;
        private ZoneRecorder _recorder;
        private string _carId = "";
        private string _sessionKey;
        private bool _dirty;
        private bool _wasRunning;
        private TimeSpan _lastSave;
        private Task _pendingSave = Task.FromResult(0);
        private readonly HapticPattern _testPattern = new HapticPattern();
        private TimeSpan _testStart;
        private TimeSpan _testUntil;
        private CueSignal _testSignal;
        private readonly ErrorTracker _errors = new ErrorTracker();
        private volatile bool _muted;

        public BrakeCueSettings Settings { get; private set; }

        public PluginManager PluginManager { get; set; }

        public ImageSource PictureIcon => PluginIcon.Create();

        public string LeftMenuTitle => "BrakeCue";

        internal CueEngine Engine => _engine;
        internal ProfileStore Store => _store;
        internal string CurrentCarId => _carId;
        internal string DecelChannel => _sim?.DecelChannel ?? "none";
        internal string CurrentGame { get; private set; } = "";
        internal string DataFolder => BrakeCueFolder();
        internal string SetupExe => Path.Combine(BrakeCueFolder(), "BrakeCueSetup.exe");

        /// <summary>Null until the first check has finished.</summary>
        internal SetupHealth Health { get; private set; }

        /// <summary>True after a burst of errors: the cue is silent until the next session.</summary>
        internal bool Muted => _muted;

        /// <summary>Raised (on a worker thread) when a setup check finishes.</summary>
        internal event Action HealthChanged;

        /// <summary>Raised (on SimHub's data thread) when the active car changes.</summary>
        internal event Action CarChanged;

        public void Init(PluginManager pluginManager)
        {
            SimHub.Logging.Current.Info("BrakeCue: starting");
            Settings = this.ReadCommonSettings<BrakeCueSettings>(SettingsName, () => new BrakeCueSettings());
            Settings.Migrate();
            _store = new ProfileStore(Path.Combine(BrakeCueFolder(), "Cars"));
            _engine = new CueEngine(Settings);
            _recorder = new ZoneRecorder(Path.Combine(BrakeCueFolder(), "Recordings"));
            _engine.ZoneFinished += r =>
            {
                if (r.Learned) _dirty = true;
                if (Settings.RecordZones) _recorder.Add(r, _engine.Profile?.Grip ?? 1.0);
            };

            var st = _engine.State;
            this.AttachDelegate("Closeness", () => st.Closeness);
            this.AttachDelegate("PredictedCloseness", () => st.PredictedCloseness);
            this.AttachDelegate("CueIntensity", () => st.CueIntensity);
            this.AttachDelegate("Signal", () => st.Signal.ToString());
            this.AttachDelegate("OverLimit", () => st.OverLimit);
            this.AttachDelegate("InZone", () => st.InZone);
            this.AttachDelegate("Source", () => st.Source.ToString());
            this.AttachDelegate("Decel", () => st.Decel);
            this.AttachDelegate("DecelGain", () => st.DecelGain);
            this.AttachDelegate("PeakGain", () => st.PeakGain);
            this.AttachDelegate("SpeedBand", () => st.SpeedBand);
            this.AttachDelegate("LearnedLimit", () => st.LearnedLimit);
            this.AttachDelegate("LearnedLimitBrake", () => st.LearnedLimitBrake);
            this.AttachDelegate("LearnedWeight", () => st.LearnedWeight);
            this.AttachDelegate("BandSamples", () => st.BandSamples);
            this.AttachDelegate("TrailRatio", () => st.TrailRatio);
            this.AttachDelegate("ZoneScore", () => st.ZoneScore);
            this.AttachDelegate("ZoneRejectReason", () => st.LastZoneRejectReason);
            this.AttachDelegate("ZonesLearned", () => st.ZonesLearned);
            this.AttachDelegate("CueOnset", () => st.CueOnset);
            this.AttachDelegate("CuePeak", () => st.CuePeak);
            this.AttachDelegate("Grip", () => _engine.Profile?.Grip ?? 1.0);
            this.AttachDelegate("CarId", () => _carId);

            this.AttachDelegate("SetupOk", () => Health?.Ok ?? true);
            this.AttachDelegate("Muted", () => _muted);

            // The one pair the SimHub effect reads; a running test overrides the engine.
            this.AttachDelegate("HapticLevel", () => TestActive ? _testPattern.Level : _muted ? 0 : st.HapticLevel);
            this.AttachDelegate("HapticFrequency", () => TestActive ? _testPattern.Frequency : st.HapticFrequency);

            this.AddAction("ResetCurrentCar", (pm, name) => ResetCar(_carId));
            this.AddAction("ToggleLearning", (pm, name) => Settings.LearningEnabled = !Settings.LearningEnabled);
            this.AddAction("TestApproach", (pm, name) => StartTest(CueSignal.Approach));
            this.AddAction("TestEaseOff", (pm, name) => StartTest(CueSignal.EaseOff));
            this.AddAction("TestThump", (pm, name) => StartTest(CueSignal.OverLimit));

            CheckSetup();
        }

        /// <summary>Reads the device setup off SimHub's threads; the result lands in <see cref="Health"/>.</summary>
        internal void CheckSetup()
        {
            Task.Run(() =>
            {
                var h = SetupCheck.Run(AppDomain.CurrentDomain.BaseDirectory, SetupExe);
                if (!h.Ok) SimHub.Logging.Current.Warn("BrakeCue: " + h.Summary + " " + string.Join(" | ", h.Details));
                Health = h;
                HealthChanged?.Invoke();
            });
        }

        private bool TestActive => _clock.Elapsed < _testUntil;

        /// <summary>
        /// Plays one signal on the pedal, in or out of a game, through the same pattern code as on
        /// track. Approach sweeps from the first slow pulses into the steady buzz.
        /// </summary>
        internal void StartTest(CueSignal signal)
        {
            _testSignal = signal;
            _testStart = _clock.Elapsed;
            double seconds = signal == CueSignal.Approach ? 2.5 : signal == CueSignal.EaseOff ? 1.35 : 1.0;
            _testUntil = _testStart + TimeSpan.FromSeconds(seconds);
        }

        private void RenderTest()
        {
            double t = (_clock.Elapsed - _testStart).TotalSeconds;
            CueSignal signal = _testSignal;
            if (signal == CueSignal.Approach && t >= 2.0) signal = CueSignal.AtLimit;
            _testPattern.Render(signal, t / 2.0, _clock.Elapsed.TotalSeconds, Settings);
        }

        public void DataUpdate(PluginManager pluginManager, ref GameData data)
        {
            try
            {
                Update(pluginManager, ref data);
            }
            catch (Exception ex)
            {
                if (_errors.Add("DataUpdate", ex, _clock.Elapsed) && !_muted)
                {
                    _muted = true;
                    SimHub.Logging.Current.Error("BrakeCue: repeated errors, the cue is muted until the next session");
                }
            }
        }

        private void Update(PluginManager pluginManager, ref GameData data)
        {
            if (TestActive) RenderTest();

            CurrentGame = data.GameName ?? "";
            var sim = FindSim(CurrentGame);
            if (sim != null) _sim = sim; // keep the last one for the settings page between sessions
            TelemetrySample sample = null;
            if (sim != null && data.GameRunning && !data.GamePaused && data.NewData != null)
                sample = sim.Read(pluginManager, data.NewData, _clock.Elapsed.TotalSeconds);
            bool running = sample != null;

            if (!running)
            {
                if (_wasRunning)
                {
                    lock (_engine.SyncRoot) _engine.Interrupt();
                    SaveIfDirty(force: true);
                }
                _wasRunning = false;
                return;
            }
            _wasRunning = true;

            string car = sim.CarKey(data.NewData);
            string session = sim.SessionKey(pluginManager, data.NewData, car);
            if (!string.Equals(session, _sessionKey, StringComparison.Ordinal))
                StartSession(car, session);

            lock (_engine.SyncRoot)
            {
                _engine.Settings = Settings;
                _engine.Update(sample);
            }

            SaveIfDirty(force: false);
        }

        public void End(PluginManager pluginManager)
        {
            this.SaveCommonSettings(SettingsName, Settings);
            FlushSave();
            _recorder.Flush();
        }

        public Control GetWPFSettingsControl(PluginManager pluginManager)
        {
            return new SettingsControl(this);
        }

        internal void SaveSettings()
        {
            this.SaveCommonSettings(SettingsName, Settings);
        }

        /// <summary>Deletes everything learned for a car; if it is the active car, it starts fresh.</summary>
        internal void ResetCar(string carId)
        {
            if (string.IsNullOrEmpty(carId)) return;
            WaitForSave();
            lock (_engine.SyncRoot)
            {
                _store.Delete(carId);
                if (carId == _carId)
                {
                    _engine.SetProfile(new CarProfile(carId, Settings.SpeedBandWidthKmh));
                    _dirty = false;
                }
            }
            SimHub.Logging.Current.Info("BrakeCue: reset learned data for " + carId);
        }

        /// <summary>Deletes one speed band of a car.</summary>
        internal void ResetBand(string carId, int bandStartKmh)
        {
            if (string.IsNullOrEmpty(carId)) return;
            lock (_engine.SyncRoot)
            {
                CarProfile p = carId == _carId ? _engine.Profile : _store.Load(carId, Settings.SpeedBandWidthKmh, backupReplaced: false);
                if (p == null || !p.ResetBand(bandStartKmh)) return;
                _store.Save(p.Clone());
            }
        }

        /// <summary>A consistent copy of a car's learned data for display.</summary>
        internal CarProfile SnapshotProfile(string carId)
        {
            lock (_engine.SyncRoot)
            {
                if (carId == _carId && _engine.Profile != null) return _engine.Profile.Clone();
            }
            return _store.Load(carId, Settings.SpeedBandWidthKmh, backupReplaced: false);
        }

        internal CueState SnapshotState()
        {
            lock (_engine.SyncRoot) return _engine.State.Clone();
        }

        private ISimTelemetry FindSim(string gameName)
        {
            foreach (var s in _sims)
                if (string.Equals(s.GameName, gameName, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        /// <summary>
        /// Every session (car, track, session or sim change) starts from the baseline: nothing
        /// learned. Grip changes with sim, car, track and conditions, so earlier sessions are not a
        /// reliable guide; the engine relearns within a few corners. The previous session's data
        /// stays on disk as a record, but is never loaded back.
        /// </summary>
        private void StartSession(string car, string session)
        {
            FlushSave();
            CarProfile profile = string.IsNullOrEmpty(car) ? null : new CarProfile(car, Settings.SpeedBandWidthKmh);
            lock (_engine.SyncRoot) _engine.SetProfile(profile);
            _carId = car;
            _sessionKey = session;
            _recorder.StartSession(session);
            _dirty = false;
            _muted = false;
            SimHub.Logging.Current.Info("BrakeCue: new session, learning from scratch: " + session);
            CarChanged?.Invoke();
        }

        private void FlushSave()
        {
            WaitForSave();
            SaveIfDirty(force: true);
            WaitForSave();
        }

        private void WaitForSave()
        {
            try { _pendingSave.Wait(TimeSpan.FromSeconds(5)); }
            catch (AggregateException) { /* logged by the save task */ }
        }

        /// <summary>Writes the active profile at most every <see cref="SaveInterval"/>, off the data thread.</summary>
        private void SaveIfDirty(bool force)
        {
            if (!_dirty || _engine.Profile == null) return;
            var now = _clock.Elapsed;
            if (!force && now - _lastSave < SaveInterval) return;
            if (!_pendingSave.IsCompleted) return;

            CarProfile copy;
            lock (_engine.SyncRoot) copy = _engine.Profile.Clone();
            _dirty = false;
            _lastSave = now;
            _pendingSave = Task.Run(() =>
            {
                try
                {
                    _store.Save(copy);
                }
                catch (Exception ex)
                {
                    _dirty = true;
                    SimHub.Logging.Current.Error("BrakeCue: could not save " + copy.CarId + ": " + ex.Message);
                }
            });
        }

        private static string BrakeCueFolder()
        {
            // SimHub runs from its install folder; plugin data lives in PluginsData\Common next to the
            // settings SimHub stores for us via SaveCommonSettings.
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginsData", "Common", "BrakeCue");
        }
    }
}
