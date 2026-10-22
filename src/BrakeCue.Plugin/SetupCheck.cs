using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using BrakeCue.Core;

namespace BrakeCuePlugin
{
    /// <summary>The result of reading the haptic device setup.</summary>
    internal sealed class SetupHealth
    {
        public bool Ok { get; set; }

        /// <summary>One line for the status card.</summary>
        public string Summary { get; set; } = "";

        public List<string> Details { get; } = new List<string>();

        /// <summary>A supported device is present, so the installer can fix it.</summary>
        public bool CanRepair { get; set; }

        public string DeviceTypes { get; set; } = "";
    }

    /// <summary>
    /// Reads SimHub's device files (never writes them: SimHub owns them while it runs) and says whether
    /// the cue will reach the brake pedal cleanly. SimHub saves device changes on exit, so a change made
    /// in its UI since the last start shows up after a restart.
    /// </summary>
    internal static class SetupCheck
    {
        public static SetupHealth Run(string simHubDir, string setupExe)
        {
            var h = new SetupHealth();
            List<DeviceInstance> devices;
            try
            {
                devices = DeviceInstance.List(simHubDir);
            }
            catch (Exception ex)
            {
                h.Summary = "Could not read SimHub's devices: " + ex.Message;
                return h;
            }
            h.DeviceTypes = string.Join("; ", devices.Select(d => d.DeviceTypeName));

            var supported = devices.Where(d => d.Type != null).ToList();
            if (supported.Count == 0)
            {
                // A bass shaker or another pedal: set up by hand, nothing to check here.
                h.Ok = true;
                h.Summary = "No Simagic haptic pedals found. Drive your own effect with [BrakeCue.HapticLevel] and [BrakeCue.HapticFrequency].";
                return h;
            }

            h.CanRepair = File.Exists(setupExe);
            bool allOk = true;
            foreach (var d in supported)
            {
                try
                {
                    foreach (var p in DeviceSetup.Inspect(DeviceSetup.Load(d.SettingsPath), d.Type))
                    {
                        allOk &= p.Ok;
                        h.Details.Add((p.Ok ? "✓ " : "! ") + d.Type.Name + ", profile \"" + p.Name + "\": " + p.Describe());
                    }
                }
                catch (Exception ex)
                {
                    allOk = false;
                    h.Details.Add("! " + d.Type.Name + ": " + ex.Message);
                }
            }
            h.Ok = allOk;
            h.Summary = allOk ? "Ready: the cue is set up on your brake pedal." : "The pedal setup needs a repair: the cue may be missing or blurred.";
            return h;
        }

        /// <summary>
        /// Starts the installer in repair mode and closes SimHub, which has to be closed for its device
        /// files to be edited. The installer waits for the exit and starts SimHub again.
        /// </summary>
        public static void RepairAndRestart(string setupExe)
        {
            Process.Start(new ProcessStartInfo(setupExe, "/repair /waitexit /restart") { UseShellExecute = true });
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown()));
        }
    }
}
