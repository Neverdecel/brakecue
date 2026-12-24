using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// sure SimHub is closed.
    /// </summary>
    internal sealed class Installer
    {
        public const string SetupExeName = "BrakeCueSetup.exe";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BrakeCue";
        private const int BackupsKept = 5;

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
            var journal = LoadJournal();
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
                allOk &= EditDevice(d, doc =>
                {
                    var log = new List<string>();
                    foreach (var e in DeviceSetup.Apply(doc, d.InstanceId, d.Type, 100, keepOtherBrakeEffects: false, log: log)) journal.Merge(e);
                    log.ForEach(l => Log("  " + l));
                    var bad = DeviceSetup.Inspect(doc, d.Type).Where(p => !p.Ok).ToList();
                    if (bad.Count > 0) throw new InvalidOperationException("check after setup failed: " + bad[0].Describe());
                });
            }
            journal.Save(JournalPath);
            if (supported == 0) Log("No haptic pedals found. BrakeCue still runs; set up the effect by hand (see the guide).");
            return allOk;
        }

        public void Uninstall(bool removeLearnedData)
        {
            var journal = LoadJournal();
            bool restored = true;
            foreach (var d in DeviceInstance.List(SimHubDir).Where(x => x.Type != null && File.Exists(x.SettingsPath)))
            {
                restored &= EditDevice(d, doc =>
                {
                    var log = new List<string>();
                    DeviceSetup.Remove(doc, d.InstanceId, journal.Entries, d.Type, log);
                    log.ForEach(l => Log("  " + l));
                });
            }
            // The journal is the only record of what was taken off the brake: keep everything, so that
            // uninstalling again can still give it back.
            if (!restored) throw new InvalidOperationException("The pedal setup could not be restored, so BrakeCue was not removed. Try uninstalling again.");
            TryDelete(PluginPath);
            TryDelete(Path.Combine(SimHubDir, "BrakeCue.pdb"));
            TryDelete(JournalPath);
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
        }

        /// <summary>Backs the file up, edits it, checks it, writes it, reads it back. Restores the backup on any failure.</summary>
        private bool EditDevice(DeviceInstance d, Action<Newtonsoft.Json.Linq.JObject> edit)
        {
            Log(d.DeviceTypeName + ":");
            if (!File.Exists(d.SettingsPath))
            {
                Log("  no settings file yet; open the device once in SimHub, then run Repair.");
                return false;
            }
            string backup = d.SettingsPath + ".brakecue-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak";
            File.Copy(d.SettingsPath, backup, true);
            try
            {
                var doc = DeviceSetup.Load(d.SettingsPath);
                edit(doc);
                string text = DeviceSetup.Serialize(doc);
                Newtonsoft.Json.Linq.JObject.Parse(text); // never write what SimHub cannot read
                DeviceSetup.WriteAtomic(d.SettingsPath, text);
                DeviceSetup.Load(d.SettingsPath);
                Log("  saved (backup: " + Path.GetFileName(backup) + ")");
                PruneBackups(d.SettingsPath);
                return true;
            }
            catch (Exception ex)
            {
                File.Copy(backup, d.SettingsPath, true);
                Log("  NOT changed: " + ex.Message);
                return false;
            }
        }


        private void PruneBackups(string settingsPath)
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(settingsPath));
            foreach (var old in dir.GetFiles("settings.json.brakecue-*.bak").OrderByDescending(f => f.Name).Skip(BackupsKept))
                TryDelete(old.FullName);
        }

        private SetupJournal LoadJournal()
        {
            try { return SetupJournal.Load(JournalPath); }
            catch (Exception ex)
            {
                Log("Setup journal unreadable (" + ex.Message + "); uninstall cannot restore other effects.");
                return new SetupJournal();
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
