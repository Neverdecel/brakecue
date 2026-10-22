using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace BrakeCue.Core
{
    /// <summary>
    /// The user's telemetry choice and the random install id that groups their uploads, in
    /// <c>PluginsData\Common\BrakeCue\telemetry.json</c>. The installer writes it when the user
    /// answers there; the plugin asks on its settings page if nobody has.
    /// </summary>
    public sealed class TelemetryConfig
    {
        public const string FileName = "telemetry.json";

        /// <summary>Null until the user has been asked.</summary>
        public bool? Consent { get; set; }

        /// <summary>Random, not derived from anything on the machine; a new one on every reset.</summary>
        public string InstallId { get; set; }

        public static TelemetryConfig Load(string dataDir)
        {
            string path = Path.Combine(dataDir, FileName);
            TelemetryConfig c = null;
            try
            {
                if (File.Exists(path)) c = JsonConvert.DeserializeObject<TelemetryConfig>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (JsonException)
            {
                // A damaged file means asking again, never uploading without an answer.
            }
            c = c ?? new TelemetryConfig();
            if (string.IsNullOrEmpty(c.InstallId)) c.InstallId = Guid.NewGuid().ToString("N");
            return c;
        }

        public void Save(string dataDir)
        {
            Directory.CreateDirectory(dataDir);
            DeviceSetup.WriteAtomic(Path.Combine(dataDir, FileName), JsonConvert.SerializeObject(this, Formatting.Indented));
        }
    }
}
