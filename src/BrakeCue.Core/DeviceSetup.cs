using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BrakeCue.Core
{
    /// <summary>A haptic device type BrakeCue knows how to set up.</summary>
    public sealed class HapticDeviceType
    {
        public string Name { get; set; }

        /// <summary>Prefix of SimHub's DeviceTypeName.</summary>
        public string TypeNamePrefix { get; set; }

        /// <summary>Pedal channel of the brake.</summary>
        public int BrakeChannel { get; set; }

        public double MinHz { get; set; }
        public double MaxHz { get; set; }

        public static readonly HapticDeviceType[] Known =
        {
            // Channels: 0 = clutch, 1 = brake, 2 = throttle. The pedals play 10..50 Hz.
            new HapticDeviceType { Name = "Simagic haptic pedals", TypeNamePrefix = "Simagic Haptic", BrakeChannel = 1, MinHz = 10, MaxHz = 50 },
        };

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

        /// <summary>Null when BrakeCue cannot set this device up.</summary>
        public HapticDeviceType Type { get; set; }

        public static List<DeviceInstance> List(string simHubDir)
        {
            var result = new List<DeviceInstance>();
            string devicesDir = Path.Combine(simHubDir, "PluginsData", "Common", "Devices");
            string indexPath = Path.Combine(devicesDir, "index.json");
            if (!File.Exists(indexPath)) return result;
            JObject index;
            try { index = JObject.Parse(File.ReadAllText(indexPath, Encoding.UTF8)); }
            catch (JsonException ex) { throw new InvalidDataException("SimHub's device list is damaged: " + indexPath + ". Start SimHub once, exit it and try again. (" + ex.Message + ")", ex); }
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

        /// <summary>Why the BrakeCue effect will not play the cue as intended; empty when it will.</summary>
        public List<string> EffectProblems { get; } = new List<string>();

        /// <summary>Other enabled effects on the brake channel; SimHub averages their frequencies with the cue's.</summary>
        public List<string> Conflicts { get; } = new List<string>();

        public bool Ok => HasEffect && EffectProblems.Count == 0 && Conflicts.Count == 0;

        public string Describe()
        {
            if (!HasEffect) return "no BrakeCue effect";
            if (EffectProblems.Count > 0) return string.Join(", ", EffectProblems);
            if (Conflicts.Count > 0) return "also on the brake: " + string.Join(", ", Conflicts) + " (blurs the cue)";
            return "ready";
        }
    }

    /// <summary>One effect BrakeCue changed, so uninstalling can put it back.</summary>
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

    /// <summary>Every change BrakeCue made to device settings, kept next to the plugin's data.</summary>
    public sealed class SetupJournal
    {
        public List<JournalEntry> Entries { get; set; } = new List<JournalEntry>();

        /// <summary>
        /// Per device (InstanceId): whether <see cref="Entries"/> has all that was taken off its brake.
        /// False when BrakeCue was already on it without a record. Journals of before 0.2.0 lack this.
        /// </summary>
        public Dictionary<string, bool> Complete { get; set; } = new Dictionary<string, bool>();

        /// <summary>Whether everything taken off the device's brake is known, given what its file looks like now.</summary>
        public bool IsComplete(string instanceId, JObject doc)
        {
            if (Complete.TryGetValue(instanceId, out bool complete)) return complete;
            return Entries.Any(e => e.InstanceId == instanceId) || !DeviceSetup.HasBrakeCueEffect(doc);
        }

        /// <summary>
        /// An empty journal when there is no file. Throws when there is one that does not hold a complete
        /// journal, an empty file included: taking that for "nothing to restore" would lose the record.
        /// </summary>
        public static SetupJournal Load(string path)
        {
            if (!File.Exists(path)) return new SetupJournal();
            var doc = JsonConvert.DeserializeObject<JToken>(File.ReadAllText(path, Encoding.UTF8)) as JObject;
            if (!(doc?["Entries"] is JArray entries) || entries.Any(e => !(e is JObject))) throw new InvalidDataException("it is empty or incomplete");
            return doc.ToObject<SetupJournal>();
        }

        public SetupJournal Clone()
        {
            return JsonConvert.DeserializeObject<SetupJournal>(JsonConvert.SerializeObject(this));
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            DeviceSetup.WriteAtomic(path, JsonConvert.SerializeObject(this, Formatting.Indented));
        }

        /// <summary>Records a change, merging with what an earlier install already recorded for the same effect.</summary>
        public void Merge(JournalEntry e)
        {
            var old = Entries.FirstOrDefault(x => x.InstanceId == e.InstanceId && x.ProfileId == e.ProfileId && x.ContainerId == e.ContainerId);
            if (old == null) { Entries.Add(e); return; }
            old.Disabled |= e.Disabled;
            old.BrakeOff = old.BrakeOff.Union(e.BrakeOff).ToList();
            old.Added = old.Added.Union(e.Added).ToList();
        }
    }

    /// <summary>
    /// Reads and edits a SimHub haptic device's <c>settings.json</c>: one BrakeCue Custom effect on the
    /// brake channel of every profile a supported sim uses, and nothing else on that channel (SimHub
    /// plays a gain-weighted average of all active effects' frequencies, which blurs buzz and thump).
    /// SimHub rewrites this file when it exits, so edits are only made while SimHub is closed.
    /// The document is edited as JSON so every setting BrakeCue does not know about is kept.
    /// </summary>
    public static class DeviceSetup
    {
        public const string LevelFormula = "[BrakeCue.HapticLevel]";
        public const string FrequencyFormula = "[BrakeCue.HapticFrequency]";
        public const string EffectDescription = "BrakeCue: buzz near the limit, thump past it";

        /// <summary>SimHub's game codes of the sims BrakeCue supports.</summary>
        public static readonly string[] GameCodes = { "iracing", "rrre", "fm8", "assettocorsaevo" };

        private static readonly string[] Corners = { "FrontLeft", "FrontRight", "RearLeft", "RearRight" };

        /// <summary>Every placement an aggregation mode can use. A missing entry means "enabled" in SimHub.</summary>
        private static readonly string[] Placements = { "All", "Front", "Rear", "Left", "Right", "FrontLeft", "FrontRight", "RearLeft", "RearRight" };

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
                var effects = Containers(profile).Where(c => IsBrakeCueEffect(c) || IsManualCue(c, type.BrakeChannel)).ToList();
                h.HasEffect = effects.Count > 0;
                if (effects.Count > 1) h.EffectProblems.Add(effects.Count + " BrakeCue effects; there should be one");
                foreach (var e in effects.Take(1))
                {
                    if ((bool?)e["IsEnabled"] == false) h.EffectProblems.Add("the BrakeCue effect is switched off");
                    if (!((bool?)e["ForceFrequencies"] ?? false)) h.EffectProblems.Add("Force frequencies is off");
                    if (Corners.Any(c => (string)e[c + "Formula"]?["Expression"] != LevelFormula)) h.EffectProblems.Add("the strength formula was changed");
                    if (Corners.Any(c => (string)e[c + "FrequencyFormula"]?["Expression"] != FrequencyFormula)) h.EffectProblems.Add("the frequency formula was changed");
                    if (!OnChannel(e, type.BrakeChannel)) h.EffectProblems.Add("the BrakeCue effect is not on the brake channel");
                }
                foreach (var c in Containers(profile))
                {
                    if (effects.Contains(c) || !((bool?)c["IsEnabled"] ?? false)) continue;
                    if (OnChannel(c, type.BrakeChannel)) h.Conflicts.Add(EffectName(c));
                }
                result.Add(h);
            }
            return result;
        }

        /// <summary>
        /// Puts one BrakeCue effect on the brake channel of every target profile and takes every
        /// other enabled effect off that channel (unless <paramref name="keepOtherBrakeEffects"/>).
        /// Returns what was changed on other effects, for the uninstall journal.
        /// </summary>
        public static List<JournalEntry> Apply(JObject doc, string instanceId, HapticDeviceType type, double gain, bool keepOtherBrakeEffects, List<string> log)
        {
            var journal = new List<JournalEntry>();
            foreach (var profile in TargetProfiles(doc))
            {
                string profileName = (string)profile["Name"] ?? "";
                var containers = profile["EffectsContainers"] as JArray;
                if (containers == null) profile["EffectsContainers"] = containers = new JArray();

                // Keep an existing effect's gain: the user may have tuned it in SimHub.
                var old = containers.OfType<JObject>().Where(IsBrakeCueEffect).ToList();
                double effectGain = old.Concat(containers.OfType<JObject>().Where(c => IsManualCue(c, type.BrakeChannel))).Select(o => (double?)o["Gain"]).FirstOrDefault(g => g.HasValue) ?? gain;
                foreach (var o in old) o.Remove();

                if (!keepOtherBrakeEffects)
                {
                    var ids = new HashSet<string>();
                    foreach (var c in containers.OfType<JObject>())
                    {
                        bool ownId = !string.IsNullOrEmpty((string)c["ContainerId"]) && ids.Add((string)c["ContainerId"]);
                        if (!((bool?)c["IsEnabled"] ?? false) || !OnChannel(c, type.BrakeChannel)) continue;
                        if (!ownId) c["ContainerId"] = Guid.NewGuid().ToString(); // the journal has to find exactly this one again
                        var entry = TakeOffChannel(c, type.BrakeChannel);
                        entry.InstanceId = instanceId;
                        entry.ProfileId = (string)profile["ProfileId"];
                        journal.Add(entry);
                        log?.Add(profileName + ": " + EffectName(c) + (entry.Disabled ? " switched off (it only drove the brake)" : " taken off the brake"));
                    }
                }

                containers.Add(NewEffect(type, effectGain));
                log?.Add(profileName + ": BrakeCue effect on the brake (gain " + effectGain + ")");
            }
            return journal;
        }

        /// <summary>
        /// Removes the BrakeCue effects and gives back what <see cref="Apply"/> took from other effects.
        /// Returns the journal entries it restored; the effects of the others are not in this file.
        /// </summary>
        public static List<JournalEntry> Remove(JObject doc, string instanceId, IEnumerable<JournalEntry> journal, HapticDeviceType type, List<string> log)
        {
            var profiles = (doc["Settings"]?["Profiles"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            foreach (var profile in profiles)
            {
                foreach (var e in Containers(profile).Where(IsBrakeCueEffect).ToList())
                {
                    e.Remove();
                    log?.Add((string)profile["Name"] + ": BrakeCue effect removed");
                }
            }
            var restored = new List<JournalEntry>();
            foreach (var j in journal.Where(x => x.InstanceId == instanceId))
            {
                var profile = profiles.FirstOrDefault(p => (string)p["ProfileId"] == j.ProfileId);
                var c = profile == null ? null : Containers(profile).FirstOrDefault(x => (string)x["ContainerId"] == j.ContainerId);
                if (c == null) continue; // most likely deleted by the user since, but the caller decides
                var act = Activation(c, create: false);
                if (act != null)
                {
                    // An added placement goes, unless the driver changed its other pedals since: then only the brake comes back.
                    var all = j.Added.Contains("All") ? null : act["All"];
                    var others = Enumerable.Range(0, 3).Where(i => i != type.BrakeChannel).ToList();
                    var changed = j.Added.Where(pl => act[pl] is JObject p && others.Any(i => IsOn(p, i) != IsOn(all, i))).ToList();
                    foreach (string pl in j.Added.Except(changed)) act.Remove(pl);
                    foreach (string pl in changed)
                        if (act[pl]["Channels"]?[type.BrakeChannel.ToString()] is JObject ch) ch["IsEnabled"] = true;
                    foreach (string pl in j.BrakeOff)
                        if (act[pl]?["Channels"]?[type.BrakeChannel.ToString()] is JObject ch) ch["IsEnabled"] = true;
                }
                if (j.Disabled) c["IsEnabled"] = true;
                log?.Add((string)profile["Name"] + ": " + EffectName(c) + " restored");
                restored.Add(j);
            }
            return restored;
        }

        /// <summary>
        /// An effect the setup made, known by its description. Only these are ever deleted. A driver's own
        /// effect that reads BrakeCue properties is treated like any other: off the brake, and given back.
        /// </summary>
        public static bool IsBrakeCueEffect(JObject c)
        {
            return (string)c["ContainerType"] == "CustomEffectContainer" && (string)c["Description"] == EffectDescription;
        }

        /// <summary>True when any profile has an effect the setup made, so the file is not the driver's original.</summary>
        public static bool HasBrakeCueEffect(JObject doc)
        {
            return (doc["Settings"]?["Profiles"] as JArray)?.OfType<JObject>().Any(p => Containers(p).Any(IsBrakeCueEffect)) ?? false;
        }

        /// <summary>True when any effect reads BrakeCue, whoever made it.</summary>
        public static bool UsesBrakeCue(JObject doc)
        {
            return HasBrakeCueEffect(doc) || ((doc["Settings"]?["Profiles"] as JArray)?.OfType<JObject>().SelectMany(Containers)
                .Any(c => c.Properties().Any(p => p.Name.EndsWith("Formula", StringComparison.Ordinal) && ((string)(p.Value as JObject)?["Expression"] ?? "").Contains("BrakeCue."))) ?? false);
        }

        /// <summary>An effect the driver made by hand, as the manual setup guide says, that plays the cue on the brake.</summary>
        private static bool IsManualCue(JObject c, int brakeChannel)
        {
            return (string)c["ContainerType"] == "CustomEffectContainer" && !IsBrakeCueEffect(c) && ((bool?)c["IsEnabled"] ?? false)
                && Corners.All(x => (string)c[x + "Formula"]?["Expression"] == LevelFormula) && OnChannel(c, brakeChannel);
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
            return type == "CustomEffect" && !string.IsNullOrEmpty(description) ? "Custom effect \"" + description + "\"" : type;
        }

        /// <summary>The channel map of an effect: placement → { Channels: { "0": { IsEnabled } ... } }.</summary>
        private static JObject Activation(JObject c, bool create)
        {
            var settings = c["SettingsStore"]?["Settings"] as JArray;
            var act = settings?.OfType<JObject>().FirstOrDefault(x => (string)x["TypeName"] == "DeviceChannelActivationSettings");
            if (act == null)
            {
                if (!create) return null;
                if (!(c["SettingsStore"] is JObject store)) c["SettingsStore"] = store = new JObject();
                if (settings == null) store["Settings"] = settings = new JArray();
                act = new JObject { ["Channels"] = new JObject(), ["TypeName"] = "DeviceChannelActivationSettings" };
                settings.Add(act);
            }
            if (!(act["Channels"] is JObject channels)) act["Channels"] = channels = new JObject();
            return channels;
        }

        /// <summary>True when any placement plays on the channel; a missing placement or channel entry means on.</summary>
        private static bool OnChannel(JObject c, int channel)
        {
            var act = Activation(c, create: false);
            if (act == null) return true;
            foreach (string pl in Placements)
            {
                if (!(act[pl] is JObject entry)) return true;
                if ((bool?)entry["Channels"]?[channel.ToString()]?["IsEnabled"] ?? true) return true;
            }
            return false;
        }

        private static bool IsOn(JToken placement, int channel)
        {
            return (bool?)placement?["Channels"]?[channel.ToString()]?["IsEnabled"] ?? true;
        }

        private static JournalEntry TakeOffChannel(JObject c, int channel)
        {
            if (!OnChannel(c, channel)) return null;
            var act = Activation(c, create: true);
            var entry = new JournalEntry { ContainerId = (string)c["ContainerId"], ContainerType = (string)c["ContainerType"] };
            string key = channel.ToString();

            // New placements copy the clutch / throttle choice of 'All', so nothing gains a channel.
            var template = act["All"]?["Channels"] as JObject;
            foreach (string pl in Placements)
            {
                if (!(act[pl] is JObject placement))
                {
                    var channels = new JObject();
                    for (int i = 0; i < 3; i++)
                    {
                        bool on = i != channel && ((bool?)template?[i.ToString()]?["IsEnabled"] ?? true);
                        channels[i.ToString()] = new JObject { ["IsEnabled"] = on };
                    }
                    act[pl] = new JObject { ["Channels"] = channels };
                    entry.Added.Add(pl);
                    continue;
                }
                if (!(placement["Channels"] is JObject chs)) placement["Channels"] = chs = new JObject();
                if (!(chs[key] is JObject ch)) { chs[key] = new JObject { ["IsEnabled"] = false }; entry.BrakeOff.Add(pl); }
                else if ((bool?)ch["IsEnabled"] ?? true) { ch["IsEnabled"] = false; entry.BrakeOff.Add(pl); }
            }

            // Nothing left to drive: switch it off so SimHub doesn't list it as active.
            bool anyOn = Placements.Any(pl => (act[pl]?["Channels"] as JObject)?.Properties().Any(p => (bool?)p.Value["IsEnabled"] ?? false) ?? false);
            if (!anyOn)
            {
                c["IsEnabled"] = false;
                entry.Disabled = true;
            }
            return entry;
        }

        private static JObject NewEffect(HapticDeviceType type, double gain)
        {
            var e = new JObject
            {
                ["ContainerType"] = "CustomEffectContainer",
                ["IsEnabled"] = true,
                ["Gain"] = gain,
                ["Description"] = EffectDescription,
            };
            foreach (string c in Corners) e[c + "Formula"] = new JObject { ["Expression"] = LevelFormula };
            e["ForceFrequencies"] = true;
            foreach (string c in Corners) e[c + "FrequencyFormula"] = new JObject { ["Expression"] = FrequencyFormula };
            e["AlwaysExecute"] = true;

            var channels = new JObject();
            for (int i = 0; i < 3; i++) channels[i.ToString()] = new JObject { ["IsEnabled"] = i == type.BrakeChannel };
            var all = new JObject();
            foreach (string pl in Placements) all[pl] = new JObject { ["Channels"] = channels.DeepClone() };
            e["SettingsStore"] = new JObject
            {
                ["Settings"] = new JArray(new JObject { ["Channels"] = all, ["TypeName"] = "DeviceChannelActivationSettings" }),
            };

            e["ContainerId"] = Guid.NewGuid().ToString();
            e["AggregationMode"] = "Mono";
            e["Filter"] = new JObject { ["GammaValue"] = 1.0, ["InputGain"] = 100.0, ["MinimumForce"] = 0, ["Threshold"] = 0, ["FilterType"] = "GammaFilter" };
            e["Output"] = new JObject
            {
                ["UseHighFrequency"] = false, ["HighFrequency"] = type.MaxHz, ["WhiteNoise"] = 10, ["UseWhiteNoise"] = false,
                ["FrequencyBasedOnPreFilter"] = false, ["UsePrehemptiveMode"] = false, ["Frequency"] = type.MaxHz, ["OutputType"] = "ToneOutput",
            };
            return e;
        }
    }
}
