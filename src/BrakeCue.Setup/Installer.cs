using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BrakeCue.Core;
using Microsoft.Win32;

namespace BrakeCue.Setup
{
    /// <summary>
    /// Installs, updates and uninstalls the plugin. Installing never touches SimHub's device files: the
    /// user adds the brake effect in SimHub. Uninstalling only undoes what an older build's installer
    /// changed there (<see cref="OldSetupUndo"/>). Callers make sure SimHub is closed.
    /// </summary>
    internal sealed class Installer
    {
        public const string SetupExeName = "BrakeCueSetup.exe";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BrakeCue";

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

        /// <summary>An older build changed other effects, so uninstalling has something to put back.</summary>
        public bool HasOldSetup
        {
            get
            {
                try { return SetupJournal.Load(JournalPath).Entries?.Count > 0; }
                catch (Exception) { return false; } // Uninstall says so and leaves the pedal settings alone.
            }
        }

        public static string Version => typeof(Installer).Assembly.GetName().Version.ToString(3);

        public string InstalledPluginVersion()
        {
            if (!File.Exists(PluginPath)) return null;
            var v = FileVersionInfo.GetVersionInfo(PluginPath);
            return v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart;
        }

        public void Install(bool? telemetryConsent)
        {
            Directory.CreateDirectory(DataDir);
            CopyPlugin();
            CopySelf();
            if (telemetryConsent.HasValue)
            {
                var t = TelemetryConfig.Load(DataDir);
                t.Consent = telemetryConsent;
                t.Save(DataDir);
                Log("Telemetry: " + (telemetryConsent.Value ? "on, thank you" : "off"));
            }
            Register();
            Log("BrakeCue " + Version + " installed.");
        }

        public void Uninstall(bool removeLearnedData)
        {
            var undo = OldSetupUndo.Run(SimHubDir, JournalPath, Log);
            TryDelete(PluginPath);
            TryDelete(Path.Combine(SimHubDir, "BrakeCue.pdb"));
            if (undo == UndoResult.Failed)
                Log("The brake effects an older BrakeCue switched off could not all be put back. Switch them on by hand in SimHub, or install and uninstall BrakeCue to try again.");
            else TryDelete(JournalPath);
            if (removeLearnedData)
            {
                foreach (string dir in new[] { "Cars", "Recordings", "Outbox" })
                    try { if (Directory.Exists(Path.Combine(DataDir, dir))) Directory.Delete(Path.Combine(DataDir, dir), true); }
                    catch (Exception ex) { Log("Could not remove " + dir + ": " + ex.Message); }
                TryDelete(Path.Combine(DataDir, TelemetryConfig.FileName));
            }
            Unregister();
            ScheduleSelfDelete();
            Log("BrakeCue removed.");
            Log("If SimHub still has a BrakeCue effect, it does nothing now. You can delete it, and switch back on what you took off the brake.");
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

        /// <summary>Keeps a copy next to the plugin's data, for uninstalling from Windows.</summary>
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
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        private static void Unregister()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch (Exception) { }
        }

        /// <summary>A running exe cannot delete itself; a short-lived cmd does it once we have exited.</summary>
        private void ScheduleSelfDelete()
        {
            if (!File.Exists(InstalledSetupPath)) return;
            Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout /t 3 /nobreak >nul & del /f /q \"" + InstalledSetupPath + "\"")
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
