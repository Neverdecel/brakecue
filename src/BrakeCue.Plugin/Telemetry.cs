using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BrakeCue.Core;
using Newtonsoft.Json;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Opt-in session telemetry. At the end of a session its recording (the same zones.csv,
    /// samples.csv and flags.csv the recorder writes) and a description of the session are packed into
    /// one gzipped JSON file in <c>Outbox</c>, and a background loop uploads the outbox oldest first,
    /// keeping files until the server has them. Nothing is packed or sent without consent. See
    /// TELEMETRY.md for exactly what is sent.
    /// </summary>
    internal sealed class Telemetry : IDisposable
    {
        /// <summary>The ingest Worker (telemetry/ in this repository).</summary>
        public const string DefaultEndpoint = "https://brakecue-telemetry.neverdecel.workers.dev";

        public const int SchemaVersion = 1;

        private const long OutboxMaxBytes = 50L * 1024 * 1024;
        private static readonly TimeSpan IdleDelay = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

        private readonly string _dataDir;
        private readonly string _outbox;
        private readonly string _endpoint;
        private readonly HttpClient _http;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly SemaphoreSlim _wake = new SemaphoreSlim(0);
        private readonly object _lock = new object();
        private Task _loop = Task.FromResult(0);
        private TelemetryConfig _config;

        public Telemetry(string dataDir)
        {
            _dataDir = dataDir;
            _outbox = Path.Combine(dataDir, "Outbox");
            // For testing against a local or staging Worker.
            _endpoint = (Environment.GetEnvironmentVariable("BRAKECUE_TELEMETRY_URL") ?? DefaultEndpoint).TrimEnd('/');
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _config = TelemetryConfig.Load(dataDir);
        }

        /// <summary>Null until the user has been asked.</summary>
        public bool? Consent
        {
            get { lock (_lock) return _config.Consent; }
        }

        public bool Enabled => Consent == true;

        public string InstallId
        {
            get { lock (_lock) return _config.InstallId; }
        }

        /// <summary>Uploads sent this run, for the settings page.</summary>
        public int Sent { get; private set; }

        public string LastError { get; private set; } = "";

        public int Pending => Directory.Exists(_outbox) ? Directory.GetFiles(_outbox, "*.json.gz").Length : 0;

        public void Start()
        {
            _loop = Task.Run(Loop);
        }

        public void SetConsent(bool consent)
        {
            lock (_lock)
            {
                _config.Consent = consent;
                _config.Save(_dataDir);
            }
            if (!consent) ClearOutbox();
            else _wake.Release();
        }

        /// <summary>
        /// Packs a finished session for upload. Runs off SimHub's threads. With
        /// <paramref name="deleteRecording"/> the local recording goes once it is packed (recording
        /// was only on for telemetry).
        /// </summary>
        public Task Submit(Task<string> recording, Dictionary<string, object> meta, bool deleteRecording)
        {
            if (!Enabled) return recording;
            return recording.ContinueWith(t =>
            {
                string dir = t.Result;
                if (dir == null || !Enabled) return;
                try
                {
                    var files = new Dictionary<string, string>();
                    foreach (string name in new[] { "zones.csv", "samples.csv", "flags.csv" })
                    {
                        string path = Path.Combine(dir, name);
                        if (File.Exists(path)) files[name] = File.ReadAllText(path, Encoding.UTF8);
                    }
                    if (!files.ContainsKey("zones.csv")) return;

                    var bundle = new Dictionary<string, object>
                    {
                        ["schema"] = SchemaVersion,
                        ["install"] = InstallId,
                        ["meta"] = meta,
                        ["files"] = files,
                    };
                    Directory.CreateDirectory(_outbox);
                    string fileName = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json.gz";
                    string tmp = Path.Combine(_outbox, fileName + ".tmp");
                    using (var f = File.Create(tmp))
                    using (var gz = new GZipStream(f, CompressionLevel.Optimal))
                    using (var w = new StreamWriter(gz, new UTF8Encoding(false)))
                        new JsonSerializer().Serialize(w, bundle);
                    File.Move(tmp, Path.Combine(_outbox, fileName));
                    TrimOutbox();
                    if (deleteRecording) Directory.Delete(dir, true);
                    _wake.Release();
                }
                catch (Exception ex)
                {
                    SimHub.Logging.Current.Warn("BrakeCue: could not pack telemetry: " + ex.Message);
                }
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// Asks the server to delete everything sent from this install, clears the outbox and switches
        /// telemetry off. A new install id is used if the user opts in again.
        /// </summary>
        public async Task<bool> DeleteMyDataAsync()
        {
            string id = InstallId;
            ClearOutbox();
            try
            {
                var response = await _http.DeleteAsync(_endpoint + "/v1/installs/" + id).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) { LastError = "delete: HTTP " + (int)response.StatusCode; return false; }
            }
            catch (Exception ex)
            {
                LastError = "delete: " + ex.Message;
                return false;
            }
            lock (_lock)
            {
                _config = new TelemetryConfig { Consent = false, InstallId = Guid.NewGuid().ToString("N") };
                _config.Save(_dataDir);
            }
            return true;
        }

        private async Task Loop()
        {
            var delay = IdleDelay;
            while (!_stop.IsCancellationRequested)
            {
                bool ok = true;
                if (Enabled)
                {
                    foreach (string file in OutboxFiles())
                    {
                        if (_stop.IsCancellationRequested || !Enabled) break;
                        ok = await Upload(file).ConfigureAwait(false);
                        if (!ok) break;
                    }
                }
                // Back off while the server or network is down: 1, 2, 4 … 60 minutes, reset once an upload works.
                delay = ok ? IdleDelay : TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, delay == IdleDelay ? TimeSpan.FromMinutes(1).Ticks : delay.Ticks * 2));
                try { await _wake.WaitAsync(delay, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>True when the file is done with (sent, or rejected for good); false to retry later.</summary>
        private async Task<bool> Upload(string file)
        {
            try
            {
                var content = new ByteArrayContent(File.ReadAllBytes(file));
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/gzip");
                var request = new HttpRequestMessage(HttpMethod.Post, _endpoint + "/v1/sessions") { Content = content };
                request.Headers.Add("X-BrakeCue-Install", InstallId);
                request.Headers.Add("X-BrakeCue-Version", typeof(Telemetry).Assembly.GetName().Version.ToString(3));
                var response = await _http.SendAsync(request, _stop.Token).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    File.Delete(file);
                    Sent++;
                    LastError = "";
                    return true;
                }
                LastError = "HTTP " + status;
                if (status >= 400 && status < 500 && status != 408 && status != 429)
                {
                    // The server will never take this file; keeping it would block the queue.
                    SimHub.Logging.Current.Warn("BrakeCue: telemetry upload rejected (" + status + "), dropped " + Path.GetFileName(file));
                    File.Delete(file);
                    return true;
                }
                return false;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        private IEnumerable<string> OutboxFiles()
        {
            if (!Directory.Exists(_outbox)) return Enumerable.Empty<string>();
            return Directory.GetFiles(_outbox, "*.json.gz").OrderBy(f => f, StringComparer.Ordinal).ToList();
        }

        /// <summary>Keeps the outbox bounded while offline: the oldest sessions go first.</summary>
        private void TrimOutbox()
        {
            var files = OutboxFiles().Select(f => new FileInfo(f)).ToList();
            long total = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                if (total <= OutboxMaxBytes) break;
                total -= f.Length;
                try { f.Delete(); } catch (IOException) { }
            }
        }

        private void ClearOutbox()
        {
            foreach (string f in OutboxFiles())
                try { File.Delete(f); } catch (IOException) { }
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            _http.Dispose();
        }
    }
}
