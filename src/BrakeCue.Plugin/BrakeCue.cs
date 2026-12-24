using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;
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
        private readonly ISimTelemetry[] _sims = { new IRacingTelemetry(), new RaceRoomTelemetry(), new ForzaMotorsportTelemetry(), new AssettoCorsaEvoTelemetry() };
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
        private Telemetry _telemetry;
        private bool _gameWasRunning;
        private int _flags;
        private Dictionary<string, object> _sessionInfo;
        private DateTime _sessionStartUtc;
        private AbTest _ab;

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

        internal Telemetry Telemetry => _telemetry;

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
            _telemetry = new Telemetry(BrakeCueFolder());
            _telemetry.Start();
            _ab = new AbTest(Path.Combine(BrakeCueFolder(), "ABTest"));
            _engine.ZoneFinished += r =>
            {
                if (r.Learned) _dirty = true;
                if (Recording) _recorder.Add(r, _engine.Profile?.Grip ?? 1.0);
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
            this.AttachDelegate("ZonePresses", () => st.ZonePresses);
            this.AttachDelegate("ZoneRejectReason", () => st.LastZoneRejectReason);
            this.AttachDelegate("ZonesLearned", () => st.ZonesLearned);
            this.AttachDelegate("CueOnset", () => st.CueOnset);
            this.AttachDelegate("CuePeak", () => st.CuePeak);
            this.AttachDelegate("Grip", () => _engine.Profile?.Grip ?? 1.0);
            this.AttachDelegate("CarId", () => _carId);

            this.AttachDelegate("SetupOk", () => Health?.Ok ?? true);
            this.AttachDelegate("Muted", () => _muted);
            this.AttachDelegate("FlaggedZones", () => _flags);
            this.AttachDelegate("AbCueOn", () => _ab.CueOn);
            // Brake-point coach, for dashes: where to brake next, how the last stop compared, progress.
            this.AttachDelegate("CoachNextTargetM", () => _engine.Coach.NextTargetM);
            this.AttachDelegate("CoachLastDeltaM", () => _engine.Coach.LastDeltaM);
            this.AttachDelegate("CoachGainM", () => _engine.Coach.LastGainM);
            this.AttachDelegate("CoachCorners", () => _engine.Coach.Corners);

            // The one pair the SimHub effect reads; a running test overrides the engine.
            this.AttachDelegate("HapticLevel", () => TestActive ? _testPattern.Level : _muted || !_ab.CueOn ? 0 : st.HapticLevel);
            this.AttachDelegate("HapticFrequency", () => TestActive ? _testPattern.Frequency : st.HapticFrequency);

            this.AddAction("ResetCurrentCar", (pm, name) => ResetCar(_carId));
            this.AddAction("ToggleLearning", (pm, name) => Settings.LearningEnabled = !Settings.LearningEnabled);
            this.AddAction("ToggleAbTest", (pm, name) => Settings.AbTestEnabled = !Settings.AbTestEnabled);
            this.AddAction("ToggleBrakeCoach", (pm, name) => Settings.BrakeCoachEnabled = !Settings.BrakeCoachEnabled);
            this.AddAction("TestBrakeTap", (pm, name) => StartTest(CueSignal.BrakeHere));
            this.AddAction("TestApproach", (pm, name) => StartTest(CueSignal.Approach));
            this.AddAction("TestEaseOff", (pm, name) => StartTest(CueSignal.EaseOff));
            this.AddAction("TestThump", (pm, name) => StartTest(CueSignal.OverLimit));
            // Map to a button: "that felt wrong". Marks the zone for telemetry, no typing needed.
            this.AddAction("FlagZone", (pm, name) => FlagZone());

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

        /// <summary>Zones are recorded when the user wants the files, or for telemetry.</summary>
        private bool Recording => Settings.RecordZones || _telemetry.Enabled;

        private void FlagZone()
        {
            if (_sessionKey == null) return;
            bool inZone;
            // Just off the brake, the stop is still open for a second press and not yet recorded: a
            // flag pressed then is about that stop, not the one before it.
            lock (_engine.SyncRoot) inZone = _engine.ZoneOpen;
            _recorder.Flag(inZone, (DateTime.UtcNow - _sessionStartUtc).TotalSeconds);
            _flags++;
            SimHub.Logging.Current.Info("BrakeCue: zone flagged by the driver");
        }

        /// <summary>
        /// Plays one signal on the pedal, in or out of a game, through the same pattern code as on
        /// track. Approach sweeps from the first slow pulses into the steady buzz.
        /// </summary>
        internal void StartTest(CueSignal signal)
        {
            _testSignal = signal;
            _testStart = _clock.Elapsed;
            double seconds = signal == CueSignal.Approach ? 2.5 : signal == CueSignal.EaseOff ? 1.35
                : signal == CueSignal.BrakeHere ? Settings.CoachTapSec : 1.0;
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

            // The sim closed: send what was recorded and keep recording into a new folder should the
            // same session carry on.
            if (_gameWasRunning && !data.GameRunning && _sessionKey != null)
            {
                SubmitSession();
                _recorder.StartSession(_sessionKey);
            }
            _gameWasRunning = data.GameRunning;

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
                StartSession(car, session, sim, data.NewData);

            lock (_engine.SyncRoot)
            {
                _engine.Settings = Settings;
                _engine.Update(sample);
            }

            // A test switched on mid-session starts its own log; switched off, the cue is back at once.
            if (Settings.AbTestEnabled != _ab.Active)
            {
                if (Settings.AbTestEnabled) _ab.StartSession(sim.GameName, car, (string)_sessionInfo["track"]);
                else _ab.Stop();
            }
            if (!sim.TryReadLapClock(pluginManager, data.NewData, out int sessionNum, out double sessionTime, out int lap))
            {
                sessionNum = 0;
                sessionTime = -1;
                lap = data.NewData.CurrentLap;
            }
            _ab.Update(lap, sessionTime, sessionNum, Settings.AbBlockLaps);

            SaveIfDirty(force: false);
        }

        public void End(PluginManager pluginManager)
        {
            if (_sessionKey != null) SubmitSession().Wait(TimeSpan.FromSeconds(5));
            _telemetry.Dispose();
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
        private void StartSession(string car, string session, ISimTelemetry sim, StatusDataBase d)
        {
            FlushSave();
            if (_sessionKey != null) SubmitSession();
            CarProfile profile = string.IsNullOrEmpty(car) ? null : new CarProfile(car, Settings.SpeedBandWidthKmh);
            lock (_engine.SyncRoot) _engine.SetProfile(profile);
            _carId = car;
            _sessionKey = session;
            _recorder.StartSession(session);
            _dirty = false;
            _muted = false;
            _flags = 0;
            _sessionStartUtc = DateTime.UtcNow;
            // Only what identifies the car and track, never the sim's session or subsession ids.
            _sessionInfo = new Dictionary<string, object>
            {
                ["sim"] = sim.GameName,
                ["car"] = car,
                ["car_name"] = d.CarModel,
                ["track"] = d.TrackIdWithConfig ?? d.TrackId,
                ["session_type"] = d.SessionTypeName,
            };
            if (Settings.AbTestEnabled) _ab.StartSession(sim.GameName, car, (string)_sessionInfo["track"]);
            SimHub.Logging.Current.Info("BrakeCue: new session, learning from scratch: " + session);
            CarChanged?.Invoke();
        }

        /// <summary>Closes the session's recording and, with consent, queues it for upload.</summary>
        private Task SubmitSession()
        {
            var recording = _recorder.FinishSession();
            if (!_telemetry.Enabled) return recording;

            var meta = new Dictionary<string, object>(_sessionInfo ?? new Dictionary<string, object>())
            {
                ["started_utc"] = _sessionStartUtc.ToString("o"),
                ["ended_utc"] = DateTime.UtcNow.ToString("o"),
                ["brakecue"] = typeof(BrakeCue).Assembly.GetName().Version.ToString(3),
                ["simhub"] = Registry.GetValue(@"HKEY_CURRENT_USER\Software\SimHub", "LastInstalledVersion", null) as string,
                ["os"] = Environment.OSVersion.VersionString,
                ["decel_channel"] = DecelChannel,
                ["devices"] = Health?.DeviceTypes,
                ["setup_ok"] = Health?.Ok,
                ["settings_changed"] = ChangedSettings(),
                ["flags"] = _flags,
                ["muted"] = _muted,
                ["ab_test"] = Settings.AbTestEnabled,
                ["errors"] = _errors.TakeSession(),
            };
            lock (_engine.SyncRoot)
            {
                meta["zones_learned"] = _engine.State.ZonesLearned;
                meta["grip"] = _engine.Profile?.Grip;
            }
            return _telemetry.Submit(recording, meta, deleteRecording: !Settings.RecordZones);
        }

        /// <summary>Settings the user changed from the defaults, so feedback can be read against them.</summary>
        private Dictionary<string, object> ChangedSettings()
        {
            var defaults = new BrakeCueSettings();
            var result = new Dictionary<string, object>();
            foreach (var p in typeof(BrakeCueSettings).GetProperties().Where(x => x.CanRead && x.CanWrite))
            {
                object v = p.GetValue(Settings);
                if (!Equals(v, p.GetValue(defaults))) result[p.Name] = v;
            }
            return result;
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
