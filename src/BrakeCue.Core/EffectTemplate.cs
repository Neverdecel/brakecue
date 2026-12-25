using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BrakeCue.Core
{
    /// <summary>
    /// The ready-made brake effect. The settings page puts it on the clipboard the way SimHub's own "Copy
    /// effect" does, and the user adds it with SimHub's "Paste effect". Pasting adds one effect to the
    /// open profile and leaves the others alone; importing a profile would switch to a new one instead.
    /// Checked with SimHub 9.13.2. The format is not documented: if it ever changes, only the paste
    /// stops working, and the formulas can still be typed by hand.
    /// </summary>
    public static class EffectTemplate
    {
        /// <summary>SimHub's clipboard format for one effect; the data is a JSON string.</summary>
        public const string ClipboardFormat = "SHEffect";

        /// <summary>Title in SimHub's list. Must differ from <see cref="DeviceSetup.OldEffectDescription"/>, which uninstalling removes.</summary>
        public const string Description = "BrakeCue";

        private const int PedalCount = 3;
        private static readonly string[] Corners = { "FrontLeft", "FrontRight", "RearLeft", "RearRight" };
        private static readonly string[] Placements = { "All", "Front", "Rear", "Left", "Right", "FrontLeft", "FrontRight", "RearLeft", "RearRight" };

        /// <summary>
        /// The effect for a known device plays on its brake channel only. Without a device it plays on
        /// every output, because only the user knows which one is on the brake pedal. SimHub fills in what
        /// is left out: a new id, and the output settings that fit the hardware.
        /// </summary>
        public static string Create(HapticDeviceType device)
        {
            var effect = new JObject
            {
                ["ContainerType"] = "CustomEffectContainer",
                ["IsEnabled"] = true,
                ["Gain"] = 100.0,
                ["Description"] = Description,
                ["ForceFrequencies"] = true,
                ["AlwaysExecute"] = true,
                ["AggregationMode"] = "Mono",
            };
            foreach (string corner in Corners)
            {
                effect[corner + "Formula"] = new JObject { ["Expression"] = DeviceSetup.LevelFormula };
                effect[corner + "FrequencyFormula"] = new JObject { ["Expression"] = DeviceSetup.FrequencyFormula };
            }
            if (device != null)
            {
                // Every placement, so the effect stays on the brake if the user changes its spatial mode.
                effect["SettingsStore"] = new JObject
                {
                    ["Settings"] = new JArray(new JObject
                    {
                        ["Channels"] = new JObject(Placements.Select(p => new JProperty(p, BrakeOnly(device.BrakeChannel)))),
                        ["TypeName"] = "DeviceChannelActivationSettings",
                    }),
                };
            }
            return effect.ToString(Formatting.None);
        }

        private static JObject BrakeOnly(int brakeChannel)
        {
            return new JObject
            {
                ["Channels"] = new JObject(Enumerable.Range(0, PedalCount)
                    .Select(i => new JProperty(i.ToString(), new JObject { ["IsEnabled"] = i == brakeChannel }))),
            };
        }
    }
}
