using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BrakeCue.Core
{
    /// <summary>A haptic device type whose BrakeCue effect the setup check can read.</summary>
    public sealed class HapticDeviceType
    {
        public string Name { get; set; }

        /// <summary>Prefix of SimHub's DeviceTypeName.</summary>
        public string TypeNamePrefix { get; set; }

        /// <summary>Pedal channel of the brake.</summary>
        public int BrakeChannel { get; set; }

        /// <summary>Channels: 0 = clutch, 1 = brake, 2 = throttle.</summary>
        public static readonly HapticDeviceType Simagic =
            new HapticDeviceType { Name = "Simagic haptic pedals", TypeNamePrefix = "Simagic Haptic", BrakeChannel = 1 };

        public static readonly HapticDeviceType[] Known = { Simagic };

        public static HapticDeviceType Match(string deviceTypeName)
        {
            if (string.IsNullOrEmpty(deviceTypeName)) return null;
            return Known.FirstOrDefault(t => deviceTypeName.StartsWith(t.TypeNamePrefix, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>One device in SimHub's <c>PluginsData\Common\Devices\index.json</c>.</summary>
    public sealed class DeviceInstance
    {
        public string InstanceId { get; set; }
        public string DeviceTypeName { get; set; }
        public string SettingsPath { get; set; }

        /// <summary>Null when BrakeCue cannot check this device.</summary>
        public HapticDeviceType Type { get; set; }

        public static List<DeviceInstance> List(string simHubDir)
        {
            var result = new List<DeviceInstance>();
            string devicesDir = Path.Combine(simHubDir, "PluginsData", "Common", "Devices");
            string indexPath = Path.Combine(devicesDir, "index.json");
            if (!File.Exists(indexPath)) return result;
            var index = JObject.Parse(File.ReadAllText(indexPath, Encoding.UTF8));
            foreach (var i in index["Instances"] as JArray ?? new JArray())
            {
                string id = (string)i["InstanceId"];
                if (string.IsNullOrEmpty(id)) continue;
                string typeName = (string)i["DeviceTypeName"] ?? "";
                result.Add(new DeviceInstance
                {
                    InstanceId = id,
                    DeviceTypeName = typeName,
                    SettingsPath = Path.Combine(devicesDir, id, "settings.json"),
                    Type = HapticDeviceType.Match(typeName),
                });
            }
            return result;
        }
    }

    /// <summary>What the setup check found in one profile.</summary>
    public sealed class ProfileHealth
    {
        public string ProfileId { get; set; }
        public string Name { get; set; }
        public bool HasEffect { get; set; }

        /// <summary>What to change by hand so the BrakeCue effect plays the cue as intended; empty when it does.</summary>
        public List<string> EffectProblems { get; } = new List<string>();

        /// <summary>Other enabled effects on the brake channel; SimHub averages their frequencies with the cue's.</summary>
        public List<string> Conflicts { get; } = new List<string>();

        public bool Ok => HasEffect && EffectProblems.Count == 0 && Conflicts.Count == 0;

        public string Describe()
        {
            if (Ok) return "ready";
            var parts = new List<string>(EffectProblems);
            if (!HasEffect) parts.Add("there is no BrakeCue effect");
            if (Conflicts.Count > 0) parts.Add("other effects on the brake blur the cue, so take them off the brake: " + string.Join(", ", Conflicts));
            return string.Join("; ", parts);
        }
    }

    /// <summary>One effect an older BrakeCue build changed, so uninstalling can put it back.</summary>
    public sealed class JournalEntry
    {
        public string InstanceId { get; set; }
        public string ProfileId { get; set; }
        public string ContainerId { get; set; }
        public string ContainerType { get; set; }

        /// <summary>The effect only drove the brake and was switched off.</summary>
        public bool Disabled { get; set; }

        /// <summary>Placements whose brake channel was switched off.</summary>
        public List<string> BrakeOff { get; set; } = new List<string>();

        /// <summary>Placements that did not exist and were added with the brake off.</summary>
        public List<string> Added { get; set; } = new List<string>();
    }

    /// <summary>What an older BrakeCue build changed in device settings. Only read: BrakeCue no longer changes them.</summary>
    public sealed class SetupJournal
    {
        public List<JournalEntry> Entries { get; set; } = new List<JournalEntry>();

        public static SetupJournal Load(string path)
        {
            if (!File.Exists(path)) return new SetupJournal();
            return JsonConvert.DeserializeObject<SetupJournal>(File.ReadAllText(path, Encoding.UTF8)) ?? new SetupJournal();
        }
    }

    /// <summary>
    /// Reads a SimHub haptic device's <c>settings.json</c> and says whether the effect the user added
    /// plays the cue cleanly: one BrakeCue Custom effect on the brake channel of every profile a
    /// supported sim uses, and nothing else on that channel (SimHub plays a gain-weighted average of all
    /// active effects' frequencies, which blurs buzz and thump). The only edit is <see cref="Undo"/>.
    /// </summary>
    public static class DeviceSetup
    {
        public const string LevelFormula = "[BrakeCue.HapticLevel]";
        public const string FrequencyFormula = "[BrakeCue.HapticFrequency]";

        /// <summary>The description older builds gave the effect they added; tells it from one made by hand.</summary>
        public const string OldEffectDescription = "BrakeCue: buzz near the limit, thump past it";

        /// <summary>SimHub's game codes of the sims BrakeCue supports.</summary>
        public static readonly string[] GameCodes = { "iracing", "rrre", "fm8", "assettocorsaevo" };

        private static readonly string[] Corners = { "FrontLeft", "FrontRight", "RearLeft", "RearRight" };

        public static JObject Load(string path)
        {
            return JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
        }

        /// <summary>Compact UTF-8 without BOM, as SimHub writes it.</summary>
        public static string Serialize(JObject doc)
        {
            return doc.ToString(Formatting.None);
        }

        /// <summary>Writes through a temp file so a crash never leaves half a file.</summary>
        public static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".brakecue-tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        /// <summary>
        /// The profiles the supported sims play through: each sim's last profile, falling back to the
        /// active one and then the first (SimHub's fallback for a sim without a profile of its own).
        /// </summary>
        public static List<JObject> TargetProfiles(JObject doc)
        {
            var s = doc["Settings"] as JObject;
            var profiles = (s?["Profiles"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            var result = new List<JObject>();
            if (profiles.Count == 0) return result;

            JObject ById(string id)
            {
                if (string.IsNullOrEmpty(id) || id == Guid.Empty.ToString()) return null;
                return profiles.FirstOrDefault(p => (string)p["ProfileId"] == id);
            }

            JObject fallback = ById((string)s["activeProfileId"]) ?? profiles[0];
            foreach (string game in GameCodes)
            {
                var p = ById((string)s["LastGameProfiles"]?[game]) ?? fallback;
                if (!result.Contains(p)) result.Add(p);
            }
            return result;
        }

        public static List<ProfileHealth> Inspect(JObject doc, HapticDeviceType type)
        {
            var result = new List<ProfileHealth>();
            foreach (var profile in TargetProfiles(doc))
            {
                var h = new ProfileHealth { ProfileId = (string)profile["ProfileId"], Name = (string)profile["Name"] ?? "" };
                var effects = Containers(profile).Where(IsBrakeCueEffect).ToList();
                h.HasEffect = effects.Count > 0;
                if (effects.Count > 1) h.EffectProblems.Add("there are " + effects.Count + " BrakeCue effects, so delete all but one");
                foreach (var e in effects.Take(1))
                {
                    if ((bool?)e["IsEnabled"] == false) h.EffectProblems.Add("the BrakeCue effect is switched off, so switch it on");
                    if (!((bool?)e["ForceFrequencies"] ?? false)) h.EffectProblems.Add("Force frequencies is off, so switch it on");
                    if (!Plays(e, "Formula", LevelFormula)) h.EffectProblems.Add("the strength formula should be " + LevelFormula);
                    if (!Plays(e, "FrequencyFormula", FrequencyFormula)) h.EffectProblems.Add("the frequency formula should be " + FrequencyFormula);
                    if ((bool?)e["AlwaysExecute"] == false) h.EffectProblems.Add("Always execute is off, so switch it on or the test buttons only work in a game");
                    if (!OnChannel(e, type.BrakeChannel)) h.EffectProblems.Add("the BrakeCue effect is not on the brake, so switch its brake channel on");
                }
                foreach (var c in Containers(profile))
                {
                    if (IsBrakeCueEffect(c) || !((bool?)c["IsEnabled"] ?? false)) continue;
                    if (OnChannel(c, type.BrakeChannel)) h.Conflicts.Add(EffectName(c));
                }
                result.Add(h);
            }
            return result;
        }

        /// <summary>
        /// Removes the effect an older build added and gives back what it took from other effects.
        /// Effects the user made by hand stay.
        /// </summary>
        public static void Undo(JObject doc, string instanceId, IEnumerable<JournalEntry> journal, HapticDeviceType type, List<string> log)
        {
            var profiles = (doc["Settings"]?["Profiles"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            foreach (var profile in profiles)
            {
                foreach (var e in Containers(profile).Where(c => IsBrakeCueEffect(c) && (string)c["Description"] == OldEffectDescription))
                {
                    e.Remove();
                    log?.Add((string)profile["Name"] + ": BrakeCue effect removed");
                }
            }
            foreach (var j in journal.Where(x => x.InstanceId == instanceId))
            {
                var profile = profiles.FirstOrDefault(p => (string)p["ProfileId"] == j.ProfileId);
                var c = profile == null ? null : Containers(profile).FirstOrDefault(x => (string)x["ContainerId"] == j.ContainerId);
                if (c == null) continue; // deleted by the user since
                var act = Activation(c);
                if (act != null)
                {
                    foreach (string pl in j.Added) act.Remove(pl);
                    foreach (string pl in j.BrakeOff)
                        if (act[pl]?["Channels"]?[type.BrakeChannel.ToString()] is JObject ch) ch["IsEnabled"] = true;
                }
                if (j.Disabled) c["IsEnabled"] = true;
                log?.Add((string)profile["Name"] + ": " + EffectName(c) + " restored");
            }
        }

        public static bool IsBrakeCueEffect(JObject c)
        {
            if ((string)c["ContainerType"] != "CustomEffectContainer") return false;
            if (((string)c["Description"] ?? "").StartsWith("BrakeCue", StringComparison.Ordinal)) return true;
            return c.Properties().Any(p => p.Name.EndsWith("Formula", StringComparison.Ordinal)
                && ((string)(p.Value as JObject)?["Expression"] ?? "").Contains("BrakeCue."));
        }

        /// <summary>
        /// True when the effect plays this formula. A formula left empty is fine as long as another
        /// corner has it: every corner goes to the same pedal and the strongest one plays.
        /// </summary>
        private static bool Plays(JObject effect, string slot, string formula)
        {
            var used = Corners.Select(c => (string)(effect[c + slot] as JObject)?["Expression"])
                .Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            return used.Count > 0 && used.All(x => x.Trim() == formula);
        }

        private static IEnumerable<JObject> Containers(JObject profile)
        {
            return (profile["EffectsContainers"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
        }

        private static string EffectName(JObject c)
        {
            string type = (string)c["ContainerType"] ?? "effect";
            if (type.EndsWith("Container", StringComparison.Ordinal)) type = type.Substring(0, type.Length - "Container".Length);
            string description = (string)c["Description"];
            return type == "CustomEffect" && !string.IsNullOrEmpty(description) ? "Custom effect \"" + description + "\""
                : Regex.Replace(type, "(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        }

        /// <summary>The channel map of an effect: placement → { Channels: { "0": { IsEnabled } ... } }.</summary>
        private static JObject Activation(JObject c)
        {
            var settings = (c["SettingsStore"] as JObject)?["Settings"] as JArray;
            return settings?.OfType<JObject>().FirstOrDefault(x => (string)x["TypeName"] == "DeviceChannelActivationSettings")?["Channels"] as JObject;
        }

        /// <summary>
        /// True when the effect plays on the channel. SimHub stores a row per placement ("All", "Front",
        /// "FrontLeft"...). A real device file has only the rows that were used, and can keep those of an
        /// earlier aggregation mode. So "All" decides for a mono effect and the other rows for the rest. Without a row or a
        /// channel entry, the channel is on.
        /// </summary>
        private static bool OnChannel(JObject c, int channel)
        {
            var act = Activation(c);
            if (act == null) return true;
            bool On(JToken row) => (bool?)((row as JObject)?["Channels"] as JObject)?[channel.ToString()]?["IsEnabled"] ?? true;

            string mode = (string)c["AggregationMode"];
            bool mono = string.IsNullOrEmpty(mode) || mode == "Mono";
            if (mono && act["All"] != null) return On(act["All"]);
            var rows = act.Properties().Where(p => p.Name != "All").ToList();
            return rows.Count == 0 || rows.Any(p => On(p.Value));
        }
    }

    public enum UndoResult { NothingToUndo, Done, Failed }

    /// <summary>
    /// Puts back what an older build's installer changed, from its journal. This is the only code that
    /// writes a SimHub device file, and it touches only devices with journal entries. Each file is
    /// backed up first, checked after the edit and after it is written, and restored if a check fails.
    /// The caller makes sure SimHub is closed: it rewrites these files on exit.
    /// </summary>
    public static class OldSetupUndo
    {
        private const int BackupsKept = 5;

        public static UndoResult Run(string simHubDir, string journalPath, Action<string> log)
        {
            List<JournalEntry> entries;
            try { entries = SetupJournal.Load(journalPath).Entries ?? new List<JournalEntry>(); }
            catch (Exception ex)
            {
                log("The setup journal of an older BrakeCue is unreadable (" + ex.Message + "), so no pedal setting was changed.");
                return UndoResult.Failed;
            }
            if (entries.Count == 0) return UndoResult.NothingToUndo;

            List<DeviceInstance> devices;
            try { devices = DeviceInstance.List(simHubDir); }
            catch (Exception ex)
            {
                log("Could not read SimHub's device list: " + ex.Message);
                return UndoResult.Failed;
            }
            var changed = devices.Where(x => x.Type != null && entries.Any(e => e.InstanceId == x.InstanceId)).ToList();
            if (changed.Count == 0) log("The pedals an older BrakeCue set up are no longer in SimHub, so there is nothing to put back.");
            bool ok = true;
            foreach (var d in changed) ok &= UndoDevice(d, entries, log);
            return ok ? UndoResult.Done : UndoResult.Failed;
        }

        private static bool UndoDevice(DeviceInstance d, List<JournalEntry> entries, Action<string> log)
        {
            log(d.DeviceTypeName + ":");
            if (!File.Exists(d.SettingsPath))
            {
                log("  no settings file, so nothing to put back.");
                return true;
            }
            string backup = d.SettingsPath + ".brakecue-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak";
            File.Copy(d.SettingsPath, backup, true);
            try
            {
                var doc = DeviceSetup.Load(d.SettingsPath);
                var changes = new List<string>();
                DeviceSetup.Undo(doc, d.InstanceId, entries, d.Type, changes);
                changes.ForEach(l => log("  " + l));
                string text = DeviceSetup.Serialize(doc);
                JObject.Parse(text); // never write what SimHub cannot read
                DeviceSetup.WriteAtomic(d.SettingsPath, text);
                DeviceSetup.Load(d.SettingsPath);
            }
            catch (Exception ex)
            {
                File.Copy(backup, d.SettingsPath, true);
                log("  NOT changed: " + ex.Message);
                return false;
            }
            log("  saved (backup: " + Path.GetFileName(backup) + ")");
            PruneBackups(d.SettingsPath, log);
            return true;
        }

        private static void PruneBackups(string settingsPath, Action<string> log)
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(settingsPath));
            foreach (var old in dir.GetFiles("settings.json.brakecue-*.bak").OrderByDescending(f => f.Name).Skip(BackupsKept))
            {
                try { old.Delete(); }
                catch (Exception ex) { log("Could not delete " + old.FullName + ": " + ex.Message); }
            }
        }
    }
}
