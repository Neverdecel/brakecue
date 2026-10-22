using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace BrakeCue.Core
{
    /// <summary>Loads and saves one JSON file per car in a folder.</summary>
    public sealed class ProfileStore
    {
        private static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Include,
        };

        public ProfileStore(string folder)
        {
            Folder = folder;
        }

        public string Folder { get; }

        /// <summary>
        /// Loads the car's profile, or a fresh one if none exists, it is unreadable, or it was
        /// learned with a different speed band width (bands would not line up). With
        /// <paramref name="backupReplaced"/>, a file that will be replaced is moved to .bak; read-only
        /// callers (e.g. the settings page) pass false so viewing never changes anything on disk.
        /// </summary>
        public CarProfile Load(string carId, int bandWidthKmh, bool backupReplaced = true)
        {
            string path = PathFor(carId);
            if (File.Exists(path))
            {
                try
                {
                    var p = JsonConvert.DeserializeObject<CarProfile>(File.ReadAllText(path, Encoding.UTF8), Json);
                    if (p != null && p.SpeedBandWidthKmh == bandWidthKmh && p.Version == CarProfile.CurrentVersion)
                    {
                        p.CarId = carId;
                        if (p.Bands == null) p.Bands = new List<BandStats>();
                        if (p.GripEvidence == null) p.GripEvidence = new List<double>();
                        foreach (var b in p.Bands)
                        {
                            if (b.RecentPeaks == null) b.RecentPeaks = new List<double>();
                            if (b.RecentLimitDecels == null) b.RecentLimitDecels = new List<double>();
                            if (b.RecentLimitBrakes == null) b.RecentLimitBrakes = new List<double>();
                        }
                        return p;
                    }
                }
                catch (Exception)
                {
                    // Corrupt file: fall through, keep it as .bak and start over.
                }
                if (backupReplaced) Backup(path);
            }
            return new CarProfile(carId, bandWidthKmh);
        }

        public void Save(CarProfile profile)
        {
            Directory.CreateDirectory(Folder);
            string path = PathFor(profile.CarId);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(profile, Json), Encoding.UTF8);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public void Delete(string carId)
        {
            string path = PathFor(carId);
            if (File.Exists(path)) File.Delete(path);
        }

        /// <summary>Car ids with a saved profile.</summary>
        public IList<string> ListCars()
        {
            if (!Directory.Exists(Folder)) return new List<string>();
            var ids = new List<string>();
            foreach (var file in Directory.GetFiles(Folder, "*.json"))
            {
                try
                {
                    var p = JsonConvert.DeserializeObject<CarProfile>(File.ReadAllText(file, Encoding.UTF8), Json);
                    if (p != null && !string.IsNullOrEmpty(p.CarId)) ids.Add(p.CarId);
                }
                catch (Exception)
                {
                    // Skip unreadable files.
                }
            }
            return ids.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public string PathFor(string carId)
        {
            return Path.Combine(Folder, FileNameFor(carId) + ".json");
        }

        /// <summary>File-system-safe name for a car id (iRacing car paths can contain spaces and slashes).</summary>
        public static string FileNameFor(string carId)
        {
            if (string.IsNullOrWhiteSpace(carId)) return "_unknown";
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
            var sb = new StringBuilder(carId.Length);
            foreach (char c in carId.Trim())
                sb.Append(invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c);
            return sb.ToString();
        }

        private static void Backup(string path)
        {
            try
            {
                string bak = path + ".bak";
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(path, bak);
            }
            catch (Exception)
            {
                // Best effort; a failed backup must not stop the plugin.
            }
        }
    }
}
