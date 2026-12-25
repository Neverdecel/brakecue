using System;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>What to do in SimHub; empty when there is nothing to do.</summary>
        public string Steps { get; set; } = "";

        /// <summary>The user probably still has to add the effect, so the page opens the part that offers it.</summary>
        public bool NeedsEffect { get; set; }

        public string DeviceTypes { get; set; } = "";
    }

    /// <summary>
    /// Reads SimHub's device files (never writes them: SimHub owns them while it runs) and says whether
    /// the cue will reach the brake pedal cleanly. SimHub saves device changes on exit, so a change made
    /// in its UI since the last start shows up after a restart. Fixing anything is up to the user.
    /// </summary>
    internal static class SetupCheck
    {
        private const string Restart = " Then restart SimHub: it saves device changes when it closes, and BrakeCue can only see them after that.";

        public static SetupHealth Run(string simHubDir)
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
                // A bass shaker or another pedal: nothing to check here.
                h.Ok = true;
                h.NeedsEffect = true;
                h.Summary = "No device found that BrakeCue can check.";
                h.Steps = "This is normal with a bass shaker or other pedals. Add the effect below to the output of your brake pedal, and keep other effects off that output. Then use the test buttons. With a bass shaker, do that while a game is running.";
                return h;
            }

            bool allOk = true, missing = false, altered = false, blurred = false;
            foreach (var d in supported)
            {
                try
                {
                    foreach (var p in DeviceSetup.Inspect(DeviceSetup.Load(d.SettingsPath), d.Type))
                    {
                        allOk &= p.Ok;
                        missing |= !p.HasEffect;
                        altered |= p.EffectProblems.Count > 0;
                        blurred |= p.Conflicts.Count > 0;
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
            if (allOk) h.Summary = "Ready: the cue is set up on your brake pedal.";
            else if (missing)
            {
                h.NeedsEffect = true;
                h.Summary = "The brake effect is missing. Copy it here and paste it in SimHub.";
                h.Steps = "Press Copy effect for Simagic pedals below. Under Devices, open your Simagic haptic pedals, pick the profile named above and choose Paste effect."
                    + (blurred ? " Take the other effects named above off the brake, and note which, so you can put them back later." : "") + Restart;
            }
            else if (altered || blurred)
            {
                h.Summary = altered ? "The brake effect needs a change by hand in SimHub." : "Other effects on the brake pedal blur the cue.";
                h.Steps = "Under Devices, open your Simagic haptic pedals and change what is named above in that profile."
                    + (blurred ? " Note which effects you take off the brake, so you can put them back later." : "") + Restart;
            }
            else
            {
                h.NeedsEffect = true;
                h.Summary = "The pedal settings could not be read.";
                h.Steps = "Open the pedals under Devices once, restart SimHub and check again. If you have not added the brake effect yet, you can do that below.";
            }
            return h;
        }
    }
}
