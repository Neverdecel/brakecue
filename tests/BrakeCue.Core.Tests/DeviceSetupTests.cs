using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrakeCue.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace BrakeCue.Core.Tests
{
    public class DeviceSetupTests
    {
        private const string Instance = "0730d762-69b7-40cb-b518-95fe6e460c6a";
        private static readonly HapticDeviceType Simagic = HapticDeviceType.Match("Simagic Haptic Pedals Reactor (P1000/P2000/P700/P500)");

        // A real Simagic P1000 device file from before BrakeCue: stock ABS, wheel lock and traction
        // loss effects on the brake, a second profile for American Truck Simulator.
        private static JObject Fixture()
        {
            return JObject.Parse(File.ReadAllText(Path.Combine("Fixtures", "simagic-settings.json")));
        }

        private static JObject Profile(JObject doc, string name)
        {
            return doc["Settings"]["Profiles"].OfType<JObject>().Single(p => (string)p["Name"] == name);
        }

        [Fact]
        public void Matches_simagic_by_type_name()
        {
            Assert.NotNull(Simagic);
            Assert.Equal(1, Simagic.BrakeChannel);
            Assert.Null(HapticDeviceType.Match("Some Other Device"));
        }

        [Fact]
        public void Fresh_device_reports_missing_effect_and_conflicts()
        {
            var health = DeviceSetup.Inspect(Fixture(), Simagic);

            var p = Assert.Single(health); // all supported sims fall back to the default profile
            Assert.Equal("Default profile", p.Name);
            Assert.False(p.HasEffect);
            Assert.Contains("ABSActiveEffect", p.Conflicts);
            Assert.Contains("WheelsSpinAndLock", p.Conflicts);
            Assert.False(p.Ok);
        }

        [Fact]
        public void Apply_makes_the_target_profile_healthy_and_leaves_other_profiles_alone()
        {
            var doc = Fixture();
            string atsBefore = Profile(doc, "American Truck Simulator").ToString();

            var log = new List<string>();
            var journal = DeviceSetup.Apply(doc, Instance, Simagic, 100, keepOtherBrakeEffects: false, log: log);

            var p = Assert.Single(DeviceSetup.Inspect(doc, Simagic));
            Assert.True(p.Ok, string.Join("; ", p.EffectProblems.Concat(p.Conflicts)));
            Assert.Equal(atsBefore, Profile(doc, "American Truck Simulator").ToString());
            Assert.NotEmpty(journal);
            Assert.NotEmpty(log);
        }

        [Fact]
        public void Apply_twice_keeps_one_effect_and_the_users_gain()
        {
            var doc = Fixture();
            DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null);
            var effect = Profile(doc, "Default profile")["EffectsContainers"].OfType<JObject>().Single(DeviceSetup.IsBrakeCueEffect);
            effect["Gain"] = 65.0; // tuned by the user in SimHub

            DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null);

            var effects = Profile(doc, "Default profile")["EffectsContainers"].OfType<JObject>().Where(DeviceSetup.IsBrakeCueEffect).ToList();
            Assert.Single(effects);
            Assert.Equal(65.0, (double)effects[0]["Gain"]);
        }

        [Fact]
        public void Remove_restores_the_original_profile()
        {
            var doc = Fixture();
            var original = Profile(Fixture(), "Default profile");

            var journal = new SetupJournal();
            foreach (var e in DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null)) journal.Merge(e);
            // A repair after the user re-enabled nothing: the second apply finds nothing more to take off.
            foreach (var e in DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null)) journal.Merge(e);
            DeviceSetup.Remove(doc, Instance, journal.Entries, Simagic, null);

            Assert.True(JToken.DeepEquals(original, Profile(doc, "Default profile")));
        }

        [Fact]
        public void Detects_an_edited_effect()
        {
            var doc = Fixture();
            DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null);
            var effect = Profile(doc, "Default profile")["EffectsContainers"].OfType<JObject>().Single(DeviceSetup.IsBrakeCueEffect);
            effect["ForceFrequencies"] = false;

            var p = Assert.Single(DeviceSetup.Inspect(doc, Simagic));
            Assert.Contains("Force frequencies is off", p.EffectProblems);
        }

        [Fact]
        public void An_effect_made_by_hand_counts_and_gives_way_to_the_setup()
        {
            // The manual setup from the README: any description, no channel settings.
            var doc = Fixture();
            var effects = (JArray)Profile(doc, "Default profile")["EffectsContainers"];
            var own = new JObject { ["ContainerType"] = "CustomEffectContainer", ["IsEnabled"] = true, ["Gain"] = 40.0, ["Description"] = "cue", ["ContainerId"] = "own", ["ForceFrequencies"] = true };
            foreach (string c in new[] { "FrontLeft", "FrontRight", "RearLeft", "RearRight" })
            {
                own[c + "Formula"] = new JObject { ["Expression"] = DeviceSetup.LevelFormula };
                own[c + "FrequencyFormula"] = new JObject { ["Expression"] = DeviceSetup.FrequencyFormula };
            }
            effects.ReplaceAll(own);
            Assert.True(Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Ok);

            var journal = DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null);

            Assert.True(Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Ok);
            Assert.Equal(40.0, (double)effects.OfType<JObject>().Single(DeviceSetup.IsBrakeCueEffect)["Gain"]);
            Assert.Equal("own", Assert.Single(journal).ContainerId);
            DeviceSetup.Remove(doc, Instance, journal, Simagic, null);
            Assert.True(Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Ok);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("same")]
        public void Effects_without_an_id_of_their_own_are_all_given_back(string id)
        {
            var doc = Fixture();
            var effects = (JArray)Profile(doc, "Default profile")["EffectsContainers"];
            effects.ReplaceAll(Enumerable.Range(0, 2).Select(i => new JObject { ["ContainerType"] = "GearEffectContainer", ["IsEnabled"] = true, ["ContainerId"] = id }));

            var journal = new SetupJournal();
            foreach (var e in DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null)) journal.Merge(e);
            Assert.Equal(2, DeviceSetup.Remove(doc, Instance, journal.Entries, Simagic, null).Count);

            Assert.Equal(new[] { "GearEffect", "GearEffect" }, Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Conflicts);
        }

        [Fact]
        public void Remove_keeps_a_channel_choice_made_since()
        {
            var doc = Fixture();
            var effects = (JArray)Profile(doc, "Default profile")["EffectsContainers"];
            effects.ReplaceAll(new JObject { ["ContainerType"] = "GearEffectContainer", ["IsEnabled"] = true, ["ContainerId"] = "gear" });
            var journal = DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null);
            var placements = effects[0]["SettingsStore"]["Settings"][0]["Channels"];
            placements["All"]["Channels"]["0"]["IsEnabled"] = false; // the driver takes the clutch out

            DeviceSetup.Remove(doc, Instance, journal, Simagic, null);

            Assert.False((bool)placements["All"]["Channels"]["0"]["IsEnabled"]);
            Assert.True((bool)placements["All"]["Channels"]["1"]["IsEnabled"]);
            Assert.Null(placements["Front"]);
        }

        [Fact]
        public void Detects_an_effect_the_user_put_back_on_the_brake()
        {
            var doc = Fixture();
            DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null);
            var abs = Profile(doc, "Default profile")["EffectsContainers"].OfType<JObject>().Single(c => (string)c["ContainerType"] == "ABSActiveEffectContainer");
            abs["IsEnabled"] = true;
            abs["SettingsStore"]["Settings"][0]["Channels"]["All"]["Channels"]["1"]["IsEnabled"] = true;

            var p = Assert.Single(DeviceSetup.Inspect(doc, Simagic));
            Assert.Contains("ABSActiveEffect", p.Conflicts);
        }

        [Theory]
        [InlineData("iracing")]
        [InlineData("assettocorsaevo")]
        public void A_sim_with_its_own_profile_gets_the_effect_there(string game)
        {
            var doc = Fixture();
            string ats = (string)Profile(doc, "American Truck Simulator")["ProfileId"];
            doc["Settings"]["LastGameProfiles"][game] = ats;

            DeviceSetup.Apply(doc, Instance, Simagic, 100, false, null);

            var health = DeviceSetup.Inspect(doc, Simagic);
            Assert.Equal(2, health.Count);
            Assert.All(health, h => Assert.True(h.Ok));
        }
    }
}
