using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace BrakeCue.Setup
{
    /// <summary>Finds SimHub and starts or stops it. Must not touch Newtonsoft.Json: it runs before that is loaded.</summary>
    internal static class SimHub
    {
        public const string ProcessName = "SimHubWPF";

        /// <summary>The SimHub BrakeCue is built and tested against; older ones get a warning.</summary>
        public static readonly Version TestedVersion = new Version(9, 13, 2);

        public static string FindInstallDir()
        {
            foreach (string candidate in Candidates())
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                string dir = candidate.Trim().Trim('"');
                if (File.Exists(Path.Combine(dir, ProcessName + ".exe"))) return Path.GetFullPath(dir);
            }
            return null;
        }

        private static string[] Candidates()
        {
            return new[]
            {
                // Written by SimHub itself on every start.
                Registry.GetValue(@"HKEY_CURRENT_USER\Software\SimHub", "InstallDirectory", null) as string,
                RunningDir(),
                // SimHub's Inno Setup uninstall entry.
                Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{019253FE-5A17-42BE-A6B8-D71A729FA5DE}_is1", "InstallLocation", null) as string,
                Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{019253FE-5A17-42BE-A6B8-D71A729FA5DE}_is1", "InstallLocation", null) as string,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "SimHub"),
            };
        }

        private static string RunningDir()
        {
            try
            {
                var p = Process.GetProcessesByName(ProcessName).FirstOrDefault();
                return p == null ? null : Path.GetDirectoryName(p.MainModule.FileName);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static Version InstalledVersion()
        {
            string v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\SimHub", "LastInstalledVersion", null) as string;
            return Version.TryParse(v, out var version) ? version : null;
        }

        public static bool IsRunning => Process.GetProcessesByName(ProcessName).Length > 0;

        /// <summary>
        /// Asks SimHub to close as if its window was closed, and waits. SimHub writes its device
        /// settings on exit, so it must be gone before they are edited. Returns false when it is still
        /// running (e.g. set to minimise to the tray), in which case the user has to exit it.
        /// </summary>
        public static bool Close(TimeSpan timeout)
        {
            foreach (var p in Process.GetProcessesByName(ProcessName))
            {
                try { p.CloseMainWindow(); } catch (InvalidOperationException) { }
            }
            return WaitForExit(timeout);
        }

        public static bool WaitForExit(TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                var running = Process.GetProcessesByName(ProcessName);
                if (running.Length == 0) return true;
                try { running[0].WaitForExit(500); } catch (Exception) { System.Threading.Thread.Sleep(500); }
            }
            return !IsRunning;
        }

        public static void Start(string installDir)
        {
            Process.Start(new ProcessStartInfo(Path.Combine(installDir, ProcessName + ".exe")) { WorkingDirectory = installDir, UseShellExecute = true });
        }
    }
}
