using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrakeCue.Setup;
using Newtonsoft.Json.Linq;
using Xunit;

namespace BrakeCue.Core.Tests
{
    /// <summary>Set-up and uninstall on a fake SimHub folder: whatever goes wrong, the driver's own brake effects are not lost.</summary>
    public sealed class InstallerTests : IDisposable
    {
        private const string TypeName = "Simagic Haptic Pedals Reactor (P1000/P2000/P700/P500)";
        private readonly string _root = Path.Combine(Path.GetTempPath(), "brakecue-test-" + Guid.NewGuid().ToString("N"));
        private readonly List<string> _log = new List<string>();
        private readonly string _original = File.ReadAllText(Path.Combine("Fixtures", "simagic-settings.json"));

        public InstallerTests()
        {
            AddDevices("one");
        }

        public void Dispose()
        {
            Directory.Delete(_root, true);
        }

        private string DevicesDir => Path.Combine(_root, "PluginsData", "Common", "Devices");
        private string IndexPath => Path.Combine(DevicesDir, "index.json");
        private string JournalPath => Path.Combine(_root, "PluginsData", "Common", "BrakeCue", "setup-journal.json");
        private string PluginPath => Path.Combine(_root, "BrakeCue.dll");
        private string LogText => string.Join("\n", _log);

        private string SettingsPath(string id)
        {
            return Path.Combine(DevicesDir, id, "settings.json");
        }

        private string[] Backups(string id)
        {
            return Directory.GetFiles(Path.Combine(DevicesDir, id), "*.bak");
        }

        private void AddDevices(params string[] ids)
        {
            foreach (string id in ids)
            {
                Directory.CreateDirectory(Path.Combine(DevicesDir, id));
                File.WriteAllText(SettingsPath(id), _original);
            }
            WriteIndex(ids);
        }

        private void WriteIndex(params string[] ids)
        {
            File.WriteAllText(IndexPath, new JObject
            {
                ["Instances"] = new JArray(ids.Select(id => new JObject { ["InstanceId"] = id, ["DeviceTypeName"] = TypeName })),
            }.ToString());
        }

        private Installer Setup()
        {
            Thread.Sleep(2); // backups are named by the millisecond
            return new Installer(_root, _log.Add);
        }

        private void SetUpPedals()
        {
            File.WriteAllText(PluginPath, "plugin");
            Assert.True(Setup().ConfigureDevices(), LogText);
        }

        private void AssertOriginal(string id = "one")
        {
            Assert.True(JToken.DeepEquals(JObject.Parse(_original), JObject.Parse(File.ReadAllText(SettingsPath(id)))), LogText);
        }

        private void EditSettings(Action<JObject> edit)
        {
            var doc = DeviceSetup.Load(SettingsPath("one"));
            edit(doc);
            File.WriteAllText(SettingsPath("one"), DeviceSetup.Serialize(doc));
        }

        private static JArray Effects(JObject doc)
        {
            return (JArray)doc["Settings"]["Profiles"].Single(p => (string)p["Name"] == "Default profile")["EffectsContainers"];
        }

        [Fact]
        public void Uninstall_gives_everything_back_and_cleans_up()
        {
            SetUpPedals();
            Assert.False(JToken.DeepEquals(JObject.Parse(_original), DeviceSetup.Load(SettingsPath("one"))));

            var setup = Setup();
            setup.Uninstall(false);

            AssertOriginal();
            Assert.Null(setup.Notice);
            Assert.False(File.Exists(JournalPath));
            Assert.False(File.Exists(PluginPath));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"Entries\":[{\"Inst")]
        [InlineData("null")]
        [InlineData("{}")]
        [InlineData("{\"Entries\":null}")]
        [InlineData("{\"Entries\":[null]}")]
        public void An_unreadable_journal_stops_uninstall_and_repair_and_names_the_backup(string damaged)
        {
            SetUpPedals();
            string backup = Assert.Single(Backups("one"));
            string settings = File.ReadAllText(SettingsPath("one"));
            File.WriteAllText(JournalPath, damaged);

            var ex = Assert.ThrowsAny<InvalidOperationException>(() => Setup().Uninstall(false));
            Assert.Contains(backup, ex.Message);
            Assert.False(Setup().ConfigureDevices());

            Assert.Contains(backup, LogText);
            Assert.Equal(damaged, File.ReadAllText(JournalPath));
            Assert.Equal(settings, File.ReadAllText(SettingsPath("one")));
            Assert.True(File.Exists(PluginPath));

            // Doing what the message says gets out of it.
            File.Copy(backup, SettingsPath("one"), true);
            File.Move(JournalPath, JournalPath + ".bad");
            Setup().Uninstall(false);
            AssertOriginal();
            Assert.False(File.Exists(PluginPath));
        }

        [Fact]
        public void A_locked_journal_only_asks_to_try_again()
        {
            SetUpPedals();
            using (File.Open(JournalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = Assert.Throws<InvalidOperationException>(() => Setup().Uninstall(false));
                Assert.Contains("try again", ex.Message);
                Assert.DoesNotContain("rename", ex.Message);
                Assert.DoesNotContain(".bak", ex.Message);
            }
            Setup().Uninstall(false);
            AssertOriginal();
        }

        [Fact]
        public void The_backup_hint_never_calls_a_backup_with_BrakeCue_the_old_settings()
        {
            SetUpPedals();
            File.Delete(Assert.Single(Backups("one"))); // as the installer before this one did after five more
            SetUpPedals();
            string backup = Assert.Single(Backups("one"));
            File.Delete(JournalPath);

            var setup = Setup();
            setup.Uninstall(false);

            Assert.Contains("no backup from before BrakeCue. The oldest one is " + backup, setup.Notice);
            Assert.DoesNotContain("copy the backup over", setup.Notice);
        }

        [Fact]
        public void The_backup_hint_leaves_restored_pedals_alone_and_sees_a_renamed_effect()
        {
            SetUpPedals();
            string first = Assert.Single(Backups("one"));
            EditSettings(doc => Effects(doc).OfType<JObject>().Single(DeviceSetup.IsBrakeCueEffect)["Description"] = "renamed");
            SetUpPedals();
            File.WriteAllText(JournalPath, "");
            var ex = Assert.Throws<InvalidOperationException>(() => Setup().Uninstall(false));
            Assert.Contains("without BrakeCue is " + first, ex.Message);

            File.WriteAllText(SettingsPath("one"), _original);
            ex = Assert.Throws<InvalidOperationException>(() => Setup().Uninstall(false));
            Assert.Contains("some can still be off. The oldest backup is " + first, ex.Message);
            Assert.DoesNotContain("copy the backup over", ex.Message);
        }

        [Fact]
        public void A_damaged_device_list_is_named_and_nothing_is_removed()
        {
            SetUpPedals();
            File.WriteAllText(IndexPath, "{broken");
            Assert.Contains(IndexPath, Assert.Throws<InvalidDataException>(() => Setup().Uninstall(false)).Message);
            Assert.True(File.Exists(JournalPath));
            Assert.True(File.Exists(PluginPath));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Set_up_over_a_lost_record_is_told_then_and_at_uninstall(bool emptyJournalOfAnOlderVersion)
        {
            AddDevices("one", "two");
            SetUpPedals();
            if (emptyJournalOfAnOlderVersion) File.WriteAllText(JournalPath, "{\"Entries\":[]}");
            else File.Delete(JournalPath);

            var setup = Setup();
            Assert.True(setup.ConfigureDevices());
            Assert.Equal(3, setup.Notice.Split(new[] { "without a full record" }, StringSplitOptions.None).Length); // both devices

            // Also after an effect was put back on the brake, which does get recorded.
            EditSettings(doc => Effects(doc).OfType<JObject>().First(c => (string)c["ContainerType"] == "ABSActiveEffectContainer")
                ["SettingsStore"]["Settings"][0]["Channels"]["RearRight"]["Channels"]["1"]["IsEnabled"] = true);
            Assert.True(setup.ConfigureDevices());
            setup = Setup();
            setup.Uninstall(false);
            Assert.Equal(3, setup.Notice.Split(new[] { "no full record" }, StringSplitOptions.None).Length);

            setup.ConfigureDevices();
            Assert.Null(setup.Notice); // a clean start again, and nothing left from the last run
        }

        [Fact]
        public void A_failed_first_setup_leaves_no_journal()
        {
            Directory.CreateDirectory(SettingsPath("one") + ".brakecue-tmp");
            Assert.False(Setup().ConfigureDevices());
            Assert.False(File.Exists(JournalPath));
        }

        [Fact]
        public void Pedals_without_other_brake_effects_need_no_notice()
        {
            EditSettings(doc => Effects(doc).Clear());
            SetUpPedals();
            SetUpPedals();
            var setup = Setup();
            setup.Uninstall(false);
            Assert.Null(setup.Notice);
        }

        [Fact]
        public void Uninstall_without_journal_or_pedals_mentions_the_backups()
        {
            SetUpPedals();
            File.Delete(JournalPath);
            File.Delete(IndexPath);
            var setup = Setup();
            setup.Uninstall(false);
            Assert.Contains(DevicesDir, setup.Notice);
        }

        [Fact]
        public void The_journal_keeps_a_device_whose_file_could_not_be_put_back()
        {
            AddDevices("one", "two");
            FileStream hold = null;
            var setup = Setup();
            setup.Written = path => { if (path == SettingsPath("one")) hold = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); };
            Assert.False(setup.ConfigureDevices());
            hold.Dispose();

            Setup().Uninstall(false);
            AssertOriginal("one");
            AssertOriginal("two");
        }

        [Fact]
        public void A_second_uninstall_does_not_touch_pedals_that_were_already_restored()
        {
            AddDevices("one", "two");
            SetUpPedals();
            string two = File.ReadAllText(SettingsPath("two"));
            File.WriteAllText(SettingsPath("two"), "{broken");
            var ex = Assert.Throws<InvalidOperationException>(() => Setup().Uninstall(false));
            Assert.Contains(SettingsPath("two"), ex.Message);
            Assert.Contains(Assert.Single(Backups("two"), b => File.ReadAllText(b) == _original), ex.Message);

            EditSettings(doc => Effects(doc)[0]["IsEnabled"] = false);
            string one = File.ReadAllText(SettingsPath("one"));
            File.WriteAllText(SettingsPath("two"), two);
            Setup().Uninstall(false);

            Assert.Equal(one, File.ReadAllText(SettingsPath("one")));
            AssertOriginal("two");
        }

        [Fact]
        public void Uninstall_without_a_journal_says_so_and_names_the_backup()
        {
            SetUpPedals();
            string backup = Assert.Single(Backups("one"));
            File.Delete(JournalPath);

            var setup = Setup();
            setup.Uninstall(false);

            Assert.Contains(backup, setup.Notice);
            Assert.True(File.Exists(backup));
        }

        [Fact]
        public void The_original_backups_survive_any_number_of_repairs()
        {
            SetUpPedals();
            string first = Assert.Single(Backups("one"));
            for (int i = 0; i < 10; i++) SetUpPedals();
            Assert.Contains(first, Backups("one"));
            Assert.Equal(6, Backups("one").Length); // the first and the five newest

            // The settings from before a second install are the driver's own too.
            Setup().Uninstall(false);
            EditSettings(doc => doc["Settings"]["GlobalGain"] = 42.0);
            SetUpPedals();
            for (int i = 0; i < 10; i++) SetUpPedals();

            Assert.Contains(first, Backups("one"));
            string second = Assert.Single(Backups("one"), b => (double)DeviceSetup.Load(b)["Settings"]["GlobalGain"] == 42.0
                && !DeviceSetup.HasBrakeCueEffect(DeviceSetup.Load(b)));
            File.Delete(JournalPath);
            var setup = Setup();
            setup.Uninstall(false);
            Assert.Contains(second, setup.Notice);
        }

        [Fact]
        public void A_device_that_cannot_be_set_up_does_not_cost_the_others_their_journal()
        {
            AddDevices("one", "two");
            File.WriteAllText(SettingsPath("two"), "{broken");
            using (File.Open(SettingsPath("two"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.False(Setup().ConfigureDevices());

            File.WriteAllText(SettingsPath("two"), _original);
            Setup().Uninstall(false);
            AssertOriginal("one");
            AssertOriginal("two");
        }

        [Fact]
        public void Nothing_is_changed_when_the_journal_cannot_be_written()
        {
            Directory.CreateDirectory(JournalPath + ".brakecue-tmp"); // in the way of the write
            Assert.False(Setup().ConfigureDevices());
            Assert.Equal(_original, File.ReadAllText(SettingsPath("one")));
        }

        [Fact]
        public void A_device_file_that_cannot_be_written_leaves_the_journal_as_it_was()
        {
            SetUpPedals();
            string journal = File.ReadAllText(JournalPath);
            EditSettings(doc => Effects(doc).OfType<JObject>().First(c => (string)c["ContainerType"] == "ABSActiveEffectContainer")
                ["SettingsStore"]["Settings"][0]["Channels"]["RearRight"]["Channels"]["1"]["IsEnabled"] = true);
            Directory.CreateDirectory(SettingsPath("one") + ".brakecue-tmp");
            string settings = File.ReadAllText(SettingsPath("one"));

            Assert.False(Setup().ConfigureDevices());

            Assert.Equal(settings, File.ReadAllText(SettingsPath("one")));
            Assert.Equal(journal, File.ReadAllText(JournalPath));
        }

        [Fact]
        public void An_effect_of_the_drivers_own_is_kept_and_given_back()
        {
            EditSettings(doc =>
            {
                foreach (JObject p in doc["Settings"]["Profiles"])
                    ((JArray)p["EffectsContainers"]).Add(new JObject
                    {
                        ["ContainerType"] = "CustomEffectContainer",
                        ["IsEnabled"] = true,
                        ["Description"] = "BrakeCue on the throttle, my own",
                        ["ContainerId"] = Guid.NewGuid().ToString(),
                        ["FrontLeftFormula"] = new JObject { ["Expression"] = "[BrakeCue.Closeness] * 50" },
                    });
            });
            var before = DeviceSetup.Load(SettingsPath("one"));

            SetUpPedals();
            Assert.Equal(2, DeviceSetup.Load(SettingsPath("one"))["Settings"]["Profiles"].SelectMany(p => p["EffectsContainers"]).Count(c => ((string)c["Description"] ?? "").EndsWith("my own")));
            Setup().Uninstall(false);

            // An effect without channel settings gets an empty set, which SimHub reads the same way: all on.
            var after = DeviceSetup.Load(SettingsPath("one"));
            var own = (JObject)Effects(after).Last;
            Assert.Equal("{\"Settings\":[{\"Channels\":{},\"TypeName\":\"DeviceChannelActivationSettings\"}]}", own["SettingsStore"].ToString(Newtonsoft.Json.Formatting.None));
            own.Remove("SettingsStore");
            Assert.True(JToken.DeepEquals(before, after));
        }

        [Theory]
        [InlineData("no settings file")]
        [InlineData("no index")]
        [InlineData("not in the index")]
        [InlineData("effect gone")]
        public void What_cannot_be_given_back_stays_in_the_journal(string missing)
        {
            SetUpPedals();
            string settings = File.ReadAllText(SettingsPath("one")), index = File.ReadAllText(IndexPath);
            int entries = SetupJournal.Load(JournalPath).Entries.Count;
            switch (missing)
            {
                case "no settings file": File.Delete(SettingsPath("one")); break;
                case "no index": File.Delete(IndexPath); break;
                case "not in the index": WriteIndex("other"); break;
                case "effect gone":
                    EditSettings(doc => Effects(doc).OfType<JObject>().First(c => (string)c["ContainerType"] == "ABSActiveEffectContainer").Remove());
                    break;
            }

            var setup = Setup();
            setup.Uninstall(false);

            Assert.Contains("could not be given back", setup.Notice);
            Assert.Contains(JournalPath, setup.Notice);
            Assert.Equal(missing == "effect gone" ? 1 : entries, SetupJournal.Load(JournalPath).Entries.Count);
            Assert.NotEmpty(Backups("one"));

            // Once they are back, uninstalling again finishes the job, without the plugin being there.
            File.WriteAllText(SettingsPath("one"), settings);
            File.WriteAllText(IndexPath, index);
            if (missing == "effect gone") return; // the others were already given back, and only in the file replaced here
            Assert.True(Setup().HasJournal);
            setup = Setup();
            setup.Uninstall(false);
            Assert.Null(setup.Notice);
            Assert.False(File.Exists(JournalPath));
            AssertOriginal();
        }

        [Fact]
        public void A_failed_uninstall_keeps_everything_for_the_next_try()
        {
            SetUpPedals();
            string settings = File.ReadAllText(SettingsPath("one")), journal = File.ReadAllText(JournalPath);
            File.WriteAllText(SettingsPath("one"), "{broken");

            Assert.Throws<InvalidOperationException>(() => Setup().Uninstall(false));
            Assert.Equal(journal, File.ReadAllText(JournalPath));
            Assert.True(File.Exists(PluginPath));

            File.WriteAllText(SettingsPath("one"), settings);
            Setup().Uninstall(false);
            AssertOriginal();
        }
    }
}
