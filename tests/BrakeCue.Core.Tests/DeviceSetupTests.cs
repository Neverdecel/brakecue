using System;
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

        // The same file and the journal as the installer of an older development build left them.
        private const string OldSettings = "Fixtures/old-build-settings.json";
        private const string OldJournal = "Fixtures/old-build-journal.json";

        private static JObject Profile(JObject doc, string name)
        {
            return doc["Settings"]["Profiles"].OfType<JObject>().Single(p => (string)p["Name"] == name);
        }

        private static JArray Effects(JObject doc)
        {
            return (JArray)Profile(doc, "Default profile")["EffectsContainers"];
        }

        /// <summary>What a user makes by hand: only the rows and formulas they filled in are in the file.</summary>
        private static JObject HandMade()
        {
            return JObject.Parse(@"{""ContainerType"":""CustomEffectContainer"",""IsEnabled"":true,""Gain"":40.0,""Description"":""My brake cue"",
                ""FrontLeftFormula"":{""Expression"":""[BrakeCue.HapticLevel]""},""FrontRightFormula"":null,""ForceFrequencies"":true,
                ""FrontLeftFrequencyFormula"":{""Expression"":"" [BrakeCue.HapticFrequency] ""},""AlwaysExecute"":true,
                ""SettingsStore"":{""Settings"":[{""Channels"":{""All"":{""Channels"":{""0"":{""IsEnabled"":false},""1"":{""IsEnabled"":true},""2"":{""IsEnabled"":false}}}},""TypeName"":""DeviceChannelActivationSettings""}]},
                ""ContainerId"":""11111111-1111-1111-1111-111111111111"",""AggregationMode"":""Mono""}");
        }

        /// <summary>The fixture after the user followed the guide: other effects off the brake, one added.</summary>
        private static JObject SetUpByHand()
        {
            var doc = Fixture();
            foreach (var c in Effects(doc).OfType<JObject>())
                if (c["SettingsStore"]["Settings"][0]["Channels"]["All"] is JObject all) all["Channels"]["1"]["IsEnabled"] = false;
            Effects(doc).Add(HandMade());
            return doc;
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
            Assert.Contains("ABS Active Effect", p.Conflicts);
            Assert.Contains("Wheels Spin And Lock", p.Conflicts);
            Assert.False(p.Ok);
            Assert.Contains("there is no BrakeCue effect", p.Describe());
            Assert.Contains("ABS Active Effect", p.Describe());
        }

        [Fact]
        public void An_effect_added_by_hand_is_ready()
        {
            var p = Assert.Single(DeviceSetup.Inspect(SetUpByHand(), Simagic));

            Assert.Equal("ready", p.Describe());
            Assert.True(p.Ok);
        }

        /// <summary>The fixture after the user pasted the ready-made effect and took the others off the brake.</summary>
        private static JObject SetUpByPasting(HapticDeviceType device)
        {
            var doc = SetUpByHand();
            Effects(doc).Last.Remove();
            Effects(doc).Add(JObject.Parse(EffectTemplate.Create(device)));
            return doc;
        }

        [Fact]
        public void The_pasted_effect_is_ready()
        {
            var p = Assert.Single(DeviceSetup.Inspect(SetUpByPasting(Simagic), Simagic));

            Assert.Equal("ready", p.Describe());
        }

        [Fact]
        public void The_pasted_effect_plays_on_the_brake_only_in_every_spatial_mode()
        {
            var effect = JObject.Parse(EffectTemplate.Create(Simagic));

            var rows = ((JObject)effect["SettingsStore"]["Settings"][0]["Channels"]).Properties().ToList();
            Assert.Equal(9, rows.Count);
            foreach (var row in rows)
                Assert.Equal(new[] { false, true, false }, new[] { "0", "1", "2" }.Select(c => (bool)row.Value["Channels"][c]["IsEnabled"]));
        }

        [Fact]
        public void The_effect_for_other_hardware_has_both_formulas_and_leaves_the_outputs_to_the_user()
        {
            var effect = JObject.Parse(EffectTemplate.Create(null));

            Assert.True((bool)effect["ForceFrequencies"]);
            Assert.True((bool)effect["AlwaysExecute"]);
            foreach (string corner in new[] { "FrontLeft", "FrontRight", "RearLeft", "RearRight" })
            {
                Assert.Equal("[BrakeCue.HapticLevel]", (string)effect[corner + "Formula"]["Expression"]);
                Assert.Equal("[BrakeCue.HapticFrequency]", (string)effect[corner + "FrequencyFormula"]["Expression"]);
            }
            Assert.Null(effect["SettingsStore"]);
            Assert.Null(effect["ContainerId"]); // SimHub gives every paste its own
        }

        [Fact]
        public void Uninstalling_keeps_the_pasted_effect()
        {
            var doc = SetUpByPasting(Simagic);

            DeviceSetup.Undo(doc, Instance, new List<JournalEntry>(), Simagic, null);

            Assert.True(Assert.Single(DeviceSetup.Inspect(doc, Simagic)).HasEffect);
        }

        [Fact]
        public void The_effect_of_an_older_build_is_still_ready_after_an_update()
        {
            var p = Assert.Single(DeviceSetup.Inspect(DeviceSetup.Load(OldSettings), Simagic));

            Assert.True(p.Ok, p.Describe());
        }

        [Theory]
        [InlineData("IsEnabled", "false", "switched off")]
        [InlineData("ForceFrequencies", "false", "Force frequencies is off")]
        [InlineData("AlwaysExecute", "false", "Always execute is off")]
        [InlineData("FrontLeftFormula", "{'Expression':'[BrakeCue.Closeness]'}", "strength formula should be [BrakeCue.HapticLevel]")]
        [InlineData("FrontLeftFormula", "null", "strength formula should be [BrakeCue.HapticLevel]")]
        [InlineData("RearLeftFrequencyFormula", "{'Expression':'30'}", "frequency formula should be [BrakeCue.HapticFrequency]")]
        public void Says_what_to_change_in_an_altered_effect(string key, string json, string expected)
        {
            var doc = SetUpByHand();
            ((JObject)Effects(doc).Last)[key] = JToken.Parse(json);

            var p = Assert.Single(DeviceSetup.Inspect(doc, Simagic));
            Assert.False(p.Ok);
            Assert.Contains(expected, p.Describe());
        }

        [Fact]
        public void Detects_an_effect_that_is_not_on_the_brake()
        {
            var doc = SetUpByHand();
            Effects(doc).Last["SettingsStore"]["Settings"][0]["Channels"]["All"]["Channels"]["1"]["IsEnabled"] = false;

            Assert.Contains("not on the brake", Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Describe());
        }

        [Fact]
        public void Detects_two_effects()
        {
            var doc = SetUpByHand();
            Effects(doc).Add(HandMade());

            Assert.Contains("delete all but one", Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Describe());
        }

        [Fact]
        public void Detects_an_effect_the_user_put_back_on_the_brake()
        {
            var doc = SetUpByHand();
            var abs = Effects(doc).OfType<JObject>().Single(c => (string)c["ContainerType"] == "ABSActiveEffectContainer");
            abs["SettingsStore"]["Settings"][0]["Channels"]["All"]["Channels"]["1"]["IsEnabled"] = true;

            var p = Assert.Single(DeviceSetup.Inspect(doc, Simagic));
            Assert.Equal(new[] { "ABS Active Effect" }, p.Conflicts);
        }

        [Fact]
        public void Outside_mono_the_rows_other_than_All_decide()
        {
            var doc = SetUpByHand();
            var traction = (JObject)Effects(doc).Single(c => (string)c["ContainerType"] == "TractionLossContainer");
            traction["AggregationMode"] = "AnyOtherMode";
            Assert.Equal(new[] { "Traction Loss" }, Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Conflicts);

            var rows = traction["SettingsStore"]["Settings"][0]["Channels"];
            rows["All"]["Channels"]["1"]["IsEnabled"] = true;
            foreach (string row in new[] { "Front", "Rear" }) rows[row] = JObject.Parse("{'Channels':{'1':{'IsEnabled':false}}}");
            Assert.True(Assert.Single(DeviceSetup.Inspect(doc, Simagic)).Ok);
        }

        [Theory]
        [InlineData("iracing")]
        [InlineData("assettocorsaevo")]
        public void A_sim_with_its_own_profile_needs_the_effect_there_too(string game)
        {
            var doc = SetUpByHand();
            doc["Settings"]["LastGameProfiles"][game] = (string)Profile(doc, "American Truck Simulator")["ProfileId"];

            var health = DeviceSetup.Inspect(doc, Simagic);
            Assert.Equal(2, health.Count);
            Assert.False(health.Single(h => h.Name == "American Truck Simulator").HasEffect);
            Assert.True(health.Single(h => h.Name == "Default profile").Ok);
        }

        [Fact]
        public void Undo_restores_the_file_from_before_the_older_build()
        {
            using (var rig = new Rig(File.ReadAllText(OldSettings), File.ReadAllText(OldJournal)))
            {
                Assert.Equal(UndoResult.Done, rig.Undo());

                Assert.True(JToken.DeepEquals(Fixture(), DeviceSetup.Load(rig.Settings)));
                Assert.Equal(File.ReadAllText(OldSettings), File.ReadAllText(Assert.Single(rig.Backups)));
            }
        }

        [Fact]
        public void Undo_keeps_an_effect_made_by_hand()
        {
            var doc = DeviceSetup.Load(OldSettings);
            Effects(doc).Add(HandMade());
            using (var rig = new Rig(DeviceSetup.Serialize(doc), File.ReadAllText(OldJournal)))
            {
                Assert.Equal(UndoResult.Done, rig.Undo());

                var left = Assert.Single(Effects(DeviceSetup.Load(rig.Settings)).OfType<JObject>(), DeviceSetup.IsBrakeCueEffect);
                Assert.True(JToken.DeepEquals(HandMade(), left));
            }
        }

        [Theory]
        [InlineData(null, UndoResult.NothingToUndo)]
        [InlineData("{}", UndoResult.NothingToUndo)]
        [InlineData("{\"Entries\":null}", UndoResult.NothingToUndo)]
        [InlineData("{\"Entries\":[]}", UndoResult.NothingToUndo)]
        [InlineData("{\"Entries\":[{\"InstanceId\":\"another-device\"}]}", UndoResult.Done)]
        [InlineData("not json", UndoResult.Failed)]
        public void Without_journal_entries_for_the_device_nothing_is_written(string journal, UndoResult expected)
        {
            using (var rig = new Rig(File.ReadAllText(OldSettings), journal))
            {
                var before = File.GetLastWriteTimeUtc(rig.Settings);

                Assert.Equal(expected, rig.Undo());

                Assert.Equal(File.ReadAllText(OldSettings), File.ReadAllText(rig.Settings));
                Assert.Equal(before, File.GetLastWriteTimeUtc(rig.Settings));
                Assert.Single(Directory.GetFiles(Path.GetDirectoryName(rig.Settings)));
            }
        }

        [Fact]
        public void A_failed_undo_leaves_the_file_as_it_was()
        {
            using (var rig = new Rig("{ broken", File.ReadAllText(OldJournal)))
            {
                Assert.Equal(UndoResult.Failed, rig.Undo());
                Assert.Equal("{ broken", File.ReadAllText(rig.Settings));
            }
        }

        /// <summary>A SimHub folder with one Simagic device in a temporary folder.</summary>
        private sealed class Rig : IDisposable
        {
            private readonly string _dir = Path.Combine(Path.GetTempPath(), "brakecue-" + Guid.NewGuid().ToString("N"));

            public Rig(string settings, string journal)
            {
                string devices = Path.Combine(_dir, "PluginsData", "Common", "Devices");
                Settings = Path.Combine(devices, Instance, "settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(Settings));
                File.WriteAllText(Settings, settings);
                File.WriteAllText(Path.Combine(devices, "index.json"),
                    "{\"Instances\":[{\"InstanceId\":\"" + Instance + "\",\"DeviceTypeName\":\"Simagic Haptic Pedals Reactor (P1000/P2000/P700/P500)\"}]}");
                if (journal != null) File.WriteAllText(Journal, journal);
            }

            public string Settings { get; }
            private string Journal => Path.Combine(_dir, "setup-journal.json");
            public string[] Backups => Directory.GetFiles(Path.GetDirectoryName(Settings), "*.bak");

            public UndoResult Undo()
            {
                return OldSetupUndo.Run(_dir, Journal, _ => { });
            }

            public void Dispose()
            {
                Directory.Delete(_dir, true);
            }
        }
    }
}
