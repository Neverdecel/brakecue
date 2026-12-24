using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BrakeCue.Core;
using Microsoft.Win32;

namespace BrakeCue.Setup
{
    /// <summary>A device as the installer sees it.</summary>
    internal sealed class DeviceStatus
    {
        public DeviceInstance Device { get; set; }
        public List<ProfileHealth> Profiles { get; set; } = new List<ProfileHealth>();
        public string Error { get; set; }

        public bool Supported => Device.Type != null;
        public bool Ok => Supported && Error == null && Profiles.Count > 0 && Profiles.All(p => p.Ok);
    }

    /// <summary>
    /// Install, repair and uninstall. Every device file is backed up before it is touched, checked
    /// after the edit and after it is written back, and restored if either check fails. Callers make
    /// sure SimHub is closed. Nothing is changed on a brake before the journal that can undo it is on
    /// disk, and the journal is only deleted once everything in it was given back.
    /// </summary>
    internal sealed class Installer
    {
        public const string SetupExeName = "BrakeCueSetup.exe";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BrakeCue";
        private const int BackupsKept = 5;
        private const string BackupPattern = "settings.json.brakecue-*.bak";

        /// <summary>Our own installed copy, to be deleted when this process exits; null when there is nothing to delete.</summary>
        private static string _deleteOnExit;

        private readonly Action<string> _log;

        public Installer(string simHubDir, Action<string> log)
        {
            SimHubDir = simHubDir;
            _log = log;
        }

        public string SimHubDir { get; }
        public string DataDir => Path.Combine(SimHubDir, "PluginsData", "Common", "BrakeCue");

        /// <summary>What the user has to know or do because the other brake effects are not, or will not all be, given back; else null.</summary>
        public string Notice { get; private set; }

        /// <summary>For tests: runs after a device file was written and before it is read back.</summary>
        internal Action<string> Written { get; set; }

        /// <summary>There is a record of effects to give back, also when the plugin itself is already gone.</summary>
        public bool HasJournal => File.Exists(JournalPath);

        public string PluginPath => Path.Combine(SimHubDir, "BrakeCue.dll");
        private string JournalPath => Path.Combine(DataDir, "setup-journal.json");
        private string InstalledSetupPath => Path.Combine(DataDir, SetupExeName);

        public static string Version => typeof(Installer).Assembly.GetName().Version.ToString(3);

        public string InstalledPluginVersion()
        {
            if (!File.Exists(PluginPath)) return null;
            var v = FileVersionInfo.GetVersionInfo(PluginPath);
            return v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart;
        }

        public List<DeviceStatus> Scan()
        {
            var result = new List<DeviceStatus>();
            List<DeviceInstance> devices;
            try
            {
                devices = DeviceInstance.List(SimHubDir);
            }
            catch (Exception ex)
            {
                Log("Could not read SimHub's device list: " + ex.Message);
                return result;
            }
            foreach (var d in devices)
            {
                var s = new DeviceStatus { Device = d };
                if (d.Type != null)
                {
                    try { s.Profiles = DeviceSetup.Inspect(DeviceSetup.Load(d.SettingsPath), d.Type); }
                    catch (Exception ex) { s.Error = ex.Message; }
                }
                result.Add(s);
            }
            return result;
        }

        public void Install(bool configureDevices, bool? telemetryConsent)
        {
            Directory.CreateDirectory(DataDir);
            Notice = null;
            _deleteOnExit = null; // installing again after an uninstall in the same window
            CopyPlugin();
            CopySelf();
            if (telemetryConsent.HasValue)
            {
                var t = TelemetryConfig.Load(DataDir);
                t.Consent = telemetryConsent;
                t.Save(DataDir);
                Log("Telemetry: " + (telemetryConsent.Value ? "on, thank you" : "off"));
            }
            bool pedalsOk = !configureDevices || ConfigureDevices();
            Register();
            Log("BrakeCue " + Version + " installed."
                + (pedalsOk ? "" : " The pedals are NOT set up yet (see above); run Repair pedal setup once that is solved."));
        }

        /// <summary>Sets up every supported device again. Returns false if one could not be set up.</summary>
        public bool ConfigureDevices()
        {
            Notice = null;
            SetupJournal journal;
            try
            {
                journal = LoadJournal();
            }
            catch (InvalidOperationException ex)
            {
                AddNotice(ex.Message);
                return false;
            }
            bool allOk = true;
            int supported = 0;
            foreach (var d in DeviceInstance.List(SimHubDir))
            {
                if (d.Type == null)
                {
                    Log("Skipped " + d.DeviceTypeName + ": not a device BrakeCue sets up (see the manual setup guide).");
                    continue;
                }
                supported++;
                bool hadJournal = HasJournal;
                string unrecorded = null;
                var updated = journal.Clone();
                bool ok = EditDevice(d, doc =>
                {
                    updated.Complete[d.InstanceId] = journal.IsComplete(d.InstanceId, doc);
                    if (!updated.Complete[d.InstanceId])
                        unrecorded = "BrakeCue was already on " + d.DeviceTypeName + ", without a full record of the effects it took off the brake. Uninstalling cannot give those back." + BackupHint(d);
                    var log = new List<string>();
                    foreach (var e in DeviceSetup.Apply(doc, d.InstanceId, d.Type, 100, keepOtherBrakeEffects: false, log: log)) updated.Merge(e);
                    log.ForEach(l => Log("  " + l));
                    var bad = DeviceSetup.Inspect(doc, d.Type).Where(p => !p.Ok).ToList();
                    if (bad.Count > 0) throw new InvalidOperationException("check after setup failed: " + bad[0].Describe());
                    updated.Save(JournalPath); // before the device file: a crash in between must not lose the record
                }, () =>
                {
                    if (hadJournal) journal.Save(JournalPath);
                    else File.Delete(JournalPath);
                });
                if (ok && unrecorded != null) AddNotice(unrecorded);
                allOk &= ok;
                journal = SetupJournal.Load(JournalPath); // what is on disk counts, also after a failure
            }
            if (supported == 0) Log("No haptic pedals found. BrakeCue still runs; set up the effect by hand (see the guide).");
            return allOk;
        }

        public void Uninstall(bool removeLearnedData)
        {
            Notice = null;
            bool hadJournal = HasJournal;
            var journal = LoadJournal(); // throws before anything is changed
            var hints = new List<string>();
            var failed = new List<string>();
            var devices = DeviceInstance.List(SimHubDir).Where(x => x.Type != null && File.Exists(x.SettingsPath)).ToList();
            foreach (var d in devices)
            {
                string unrecorded = null;
                var given = new List<JournalEntry>();
                bool ok = EditDevice(d, doc =>
                {
                    if (!journal.IsComplete(d.InstanceId, doc))
                        unrecorded = "There is no full record of the effects BrakeCue took off the brake of " + d.DeviceTypeName + ". Check your brake effects in SimHub." + BackupHint(d);
                    var log = new List<string>();
                    given = DeviceSetup.Remove(doc, d.InstanceId, journal.Entries, d.Type, log);
                    log.ForEach(l => Log("  " + l));
                });
                if (!ok)
                {
                    failed.Add(d.DeviceTypeName + ": " + d.SettingsPath + "." + BackupHint(d));
                    continue;
                }
                if (unrecorded != null) hints.Add(unrecorded);
                // Done with this one: another try, for another device, must not undo what the driver changes from here on.
                journal.Entries.RemoveAll(given.Contains);
                journal.Complete.Remove(d.InstanceId);
                if (hadJournal) journal.Save(JournalPath);
            }
            // The journal is the only record of what was taken off the brake: keep everything, so that
            // uninstalling again can still give it back.
            if (failed.Count > 0)
            {
                hints.ForEach(AddNotice);
                throw new InvalidOperationException("The pedal setup could not be restored, so BrakeCue was not removed. "
                    + "Start SimHub once with the pedals connected, exit it, and try uninstalling again. If that does not help:"
                    + Environment.NewLine + string.Join(Environment.NewLine, failed));
            }
            TryDelete(PluginPath);
            TryDelete(Path.Combine(SimHubDir, "BrakeCue.pdb"));
            if (journal.Entries.Count == 0)
            {
                TryDelete(JournalPath);
                if (devices.Count == 0 && AnyBackups())
                    hints.Add("SimHub's list has no pedals now, so nothing was changed on them. BrakeCue was set up on pedals before. If they come back in SimHub, check their brake effects. " + BackupsAreIn);
            }
            else
            {
                // Pedals, a profile or an effect SimHub no longer has: deleted, or only missing for now.
                hints.Add(journal.Entries.Count + " effect(s) could not be given back, because SimHub no longer has them or their pedals: "
                    + string.Join(", ", journal.Entries.Select(j => j.ContainerType)) + ". If you deleted them yourself, there is nothing to do. "
                    + "Otherwise start SimHub with the pedals connected, check that they are back under Devices, start the BrakeCue setup you downloaded and click Uninstall again. "
                    + "The record is kept in " + JournalPath + ". " + BackupsAreIn);
            }
            if (removeLearnedData)
            {
                foreach (string dir in new[] { "Cars", "Recordings", "Outbox" })
                    try { if (Directory.Exists(Path.Combine(DataDir, dir))) Directory.Delete(Path.Combine(DataDir, dir), true); }
                    catch (Exception ex) { Log("Could not remove " + dir + ": " + ex.Message); }
                TryDelete(Path.Combine(DataDir, TelemetryConfig.FileName));
            }
            Unregister();
            _deleteOnExit = InstalledSetupPath;
            Log("BrakeCue removed.");
            hints.ForEach(AddNotice);
        }

        private void AddNotice(string text)
        {
            Notice = Notice == null ? text : Notice + Environment.NewLine + Environment.NewLine + text;
            Log(text);
        }

        private string DevicesDir => Path.Combine(SimHubDir, "PluginsData", "Common", "Devices");
        private string BackupsAreIn => "The backups are the files " + BackupPattern + " in the folders under " + DevicesDir + ".";

        private bool AnyBackups()
        {
            return Directory.Exists(DevicesDir) && Directory.GetFiles(DevicesDir, BackupPattern, SearchOption.AllDirectories).Length > 0;
        }

        /// <summary>
        /// Backs the file up, edits it, checks it, writes it, reads it back. Restores the backup on any
        /// failure, and then calls <paramref name="undo"/>, but only if the file is sure to be as it was.
        /// </summary>
        private bool EditDevice(DeviceInstance d, Action<Newtonsoft.Json.Linq.JObject> edit, Action undo = null)
        {
            Log(d.DeviceTypeName + ":");
            if (!File.Exists(d.SettingsPath))
            {
                Log("  no settings file yet; open the device once in SimHub, then run Repair.");
                return false;
            }
            string backup = d.SettingsPath + ".brakecue-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".bak";
            bool touched = false;
            try
            {
                File.Copy(d.SettingsPath, backup, false);
                var doc = DeviceSetup.Load(d.SettingsPath);
                edit(doc);
                string text = DeviceSetup.Serialize(doc);
                Newtonsoft.Json.Linq.JObject.Parse(text); // never write what SimHub cannot read
                touched = true;
                DeviceSetup.WriteAtomic(d.SettingsPath, text);
                Written?.Invoke(d.SettingsPath);
                DeviceSetup.Load(d.SettingsPath);
            }
            catch (Exception ex)
            {
                try
                {
                    if (touched) File.Copy(backup, d.SettingsPath, true);
                    undo?.Invoke();
                    Log("  NOT changed: " + ex.Message);
                }
                catch (Exception ex2)
                {
                    Log("  FAILED: " + ex.Message + " Putting things back failed too: " + ex2.Message
                        + (touched ? " Close SimHub and copy " + backup + " over " + d.SettingsPath + "." : ""));
                }
                return false;
            }
            Log("  saved (backup: " + Path.GetFileName(backup) + ")");
            PruneBackups(d.SettingsPath);
            return true;
        }

        /// <summary>A device's backups, oldest first (the name is the time).</summary>
        private static List<string> Backups(string settingsPath)
        {
            return Directory.GetFiles(Path.GetDirectoryName(settingsPath), BackupPattern).OrderBy(f => f, StringComparer.Ordinal).ToList();
        }

        /// <summary>True only for a file that can be read and has the effect the setup made: such a backup may go.</summary>
        private static bool HasSetupEffect(string path)
        {
            try { return DeviceSetup.HasBrakeCueEffect(DeviceSetup.Load(path)); }
            catch (Exception) { return false; }
        }

        /// <summary>Deletes old backups, but never the oldest one or one of the settings without BrakeCue: those are the driver's own.</summary>
        private void PruneBackups(string settingsPath)
        {
            try
            {
                var all = Backups(settingsPath);
                foreach (string old in all.Take(all.Count - BackupsKept).Skip(1).Where(HasSetupEffect))
                    TryDelete(old);
            }
            catch (Exception ex) { Log("  Could not clean up old backups: " + ex.Message); }
        }

        /// <summary>
        /// Which backup may be the driver's own settings, and how to go back to them. It only promises what
        /// the files show: effects may be off in a backup without BrakeCue, if its effect was deleted by hand.
        /// </summary>
        private static string BackupHint(DeviceInstance d)
        {
            var all = Backups(d.SettingsPath);
            if (!UsesBrakeCue(d.SettingsPath, ifUnreadable: true))
                return " There is no BrakeCue effect on these pedals now. Check the brake effects in SimHub: some can still be off." + (all.Count == 0 ? "" : " The oldest backup is " + all[0] + ".");
            if (all.Count == 0) return " There is no backup of these pedals.";
            string best = all.LastOrDefault(f => !UsesBrakeCue(f, ifUnreadable: true));
            if (best == null) return " There is no backup from before BrakeCue. The oldest one is " + all[0] + ".";
            return " The newest backup without BrakeCue is " + best + (best == all[0] ? "." : ", and the oldest backup is " + all[0] + ".")
                + " To go back to a backup: close SimHub, save a copy of " + d.SettingsPath + ", and copy the backup over it."
                + " That also undoes later changes to these pedals. Then check the brake effects in SimHub.";
        }

        private static bool UsesBrakeCue(string path, bool ifUnreadable)
        {
            try { return DeviceSetup.UsesBrakeCue(DeviceSetup.Load(path)); }
            catch (Exception) { return ifUnreadable; }
        }

        /// <summary>Throws, with what to do about it, when the journal is there but cannot be read.</summary>
        private SetupJournal LoadJournal()
        {
            try { return SetupJournal.Load(JournalPath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new InvalidOperationException("The record of your other brake effects cannot be opened, so nothing was changed. Close other programs and try again. ("
                    + ex.Message + ")", ex);
            }
            catch (Exception ex)
            {
                string hints = "";
                try
                {
                    foreach (var d in DeviceInstance.List(SimHubDir).Where(x => x.Type != null && File.Exists(x.SettingsPath)))
                        hints += Environment.NewLine + d.DeviceTypeName + ":" + BackupHint(d);
                }
                catch (Exception) { /* the message is still useful without them */ }
                throw new InvalidOperationException("The record of your other brake effects is damaged (" + ex.Message + "), so nothing was changed. File: " + JournalPath
                    + hints + Environment.NewLine + "After that, rename the damaged file and try again.", ex);
            }
        }

        private void CopyPlugin()
        {
            using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("BrakeCue.dll"))
            {
                string tmp = PluginPath + ".new";
                using (var dst = File.Create(tmp)) src.CopyTo(dst);
                if (File.Exists(PluginPath)) File.Replace(tmp, PluginPath, null);
                else File.Move(tmp, PluginPath);
            }
            TryDelete(Path.Combine(SimHubDir, "BrakeCue.pdb")); // from a developer build; would not match
            Log("Plugin copied to " + SimHubDir);
        }

        /// <summary>Keeps a copy next to the plugin's data, for Repair from the settings page and for uninstall.</summary>
        private void CopySelf()
        {
            string self = Assembly.GetExecutingAssembly().Location;
            if (string.Equals(Path.GetFullPath(self), Path.GetFullPath(InstalledSetupPath), StringComparison.OrdinalIgnoreCase)) return;
            File.Copy(self, InstalledSetupPath, true);
        }

        private void Register()
        {
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "BrakeCue for SimHub");
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "BrakeCue");
                k.SetValue("InstallLocation", SimHubDir);
                k.SetValue("DisplayIcon", InstalledSetupPath);
                k.SetValue("UninstallString", "\"" + InstalledSetupPath + "\" /uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 0, RegistryValueKind.DWord);
            }
        }

        private static void Unregister()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch (Exception) { }
        }

        /// <summary>
        /// Call as the process exits. A running exe cannot delete itself, and an uninstall started from
        /// Windows' Apps list runs from the installed copy, so a short-lived cmd deletes it afterwards.
        /// </summary>
        public static void DeleteSelfOnExit()
        {
            if (_deleteOnExit == null || !File.Exists(_deleteOnExit)) return;
            Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout /t 3 /nobreak >nul & del /f /q \"" + _deleteOnExit + "\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
        }

        private void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { Log("Could not delete " + path + ": " + ex.Message); }
        }

        private void Log(string line)
        {
            _log?.Invoke(line);
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(Path.Combine(DataDir, "setup.log"), DateTime.Now.ToString("s") + " " + line + Environment.NewLine);
            }
            catch (Exception) { /* the on-screen log still has it */ }
        }
    }
}
