using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace NoCap.Updates
{
    internal enum UpdateKind { Idle, Checking, UpToDate, Available, Downloading, Verifying, Ready, Installing, Error }

    internal enum UpdatePhase { Check, Download, Install }

    /// <summary>An immutable snapshot of what the updater knows. The notice, settings card and install dialog all draw from it.</summary>
    internal sealed class UpdateState
    {
        public UpdateKind Kind { get; set; }
        public string Installed { get; set; } = AppPaths.CurrentVersionText;
        public string Latest { get; set; }
        public string Notes { get; set; }
        public long SizeBytes { get; set; }
        public long DownloadedBytes { get; set; }
        public string Message { get; set; }
        public UpdatePhase FailedPhase { get; set; }
        public bool Offline { get; set; }
        public string ReleaseUrl { get; set; }
        public string ReadyFile { get; set; }
        public DateTime? LastCheckUtc { get; set; }
        public DateTime? NextCheckUtc { get; set; }

        public UpdateState Copy() => (UpdateState)MemberwiseClone();
        public bool HasNewer => Latest != null && UpdateService.Compare(Latest, Installed) > 0;
    }

    [DataContract]
    internal sealed class GitHubRelease
    {
        [DataMember(Name = "tag_name")] public string TagName { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "body")] public string Body { get; set; }
        [DataMember(Name = "html_url")] public string HtmlUrl { get; set; }
        [DataMember(Name = "draft")] public bool Draft { get; set; }
        [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
        [DataMember(Name = "assets")] public List<GitHubAsset> Assets { get; set; }
    }

    [DataContract]
    internal sealed class GitHubAsset
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "size")] public long Size { get; set; }
        [DataMember(Name = "browser_download_url")] public string Url { get; set; }
        [DataMember(Name = "digest")] public string Digest { get; set; }
    }

    [DataContract]
    internal sealed class UpdateCache
    {
        [DataMember] public string ETag { get; set; }
        [DataMember] public string ReleaseJson { get; set; }
        [DataMember] public DateTime LastCheckUtc { get; set; }
    }

    /// <summary>
    /// Checks GitHub Releases for a newer NoCap. Checks at startup, every five minutes while running and online,
    /// and when NoCap regains focus after two minutes. One request at a time, ETag-cached, honours Retry-After.
    /// It never downloads or restarts by itself: Download and Install only run when the user presses them.
    /// </summary>
    internal sealed class UpdateService : IDisposable
    {
        public const string Owner = "TechSavage1989";
        public const string Repo = "NoCap";
        public const string ApiUrl = "https://api.github.com/repos/" + Owner + "/" + Repo + "/releases/latest";
        public const string ReleasesPage = "https://github.com/" + Owner + "/" + Repo + "/releases";
        // The repository is moving to the TechSavageWorks organization. GitHub redirects the old addresses after the
        // move and then reports release and download links under the new owner, so both owners are NoCap's own.
        // The feed above stays on the old owner until the move (it redirects afterwards).
        public static readonly string[] Owners = { Owner, "TechSavageWorks" };
        public const string SumsAsset = "SHA256SUMS";
        public const string PortableAsset = "NoCap.exe";
        public const string InstallerAsset = "NoCap-Setup.exe";
        public const long MaxDownloadBytes = 200L * 1024 * 1024;

        public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan FocusInterval = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan ManualCooldown = TimeSpan.FromSeconds(10);

        // Release downloads redirect from github.com to GitHub's asset hosts; nothing else is accepted.
        private static readonly string[] AllowedHosts =
        {
            "api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com",
        };

        private readonly AppSettings _settings;
        private readonly HttpClient _http;
        private DispatcherTimer _timer;
        private UpdateState _state = new UpdateState { Kind = UpdateKind.Idle };
        private GitHubRelease _release;
        private bool _checking, _downloading;
        private DateTime _lastAttemptUtc = DateTime.MinValue;
        private DateTime _lastManualUtc = DateTime.MinValue;
        private DateTime _notBeforeUtc = DateTime.MinValue;
        private int _failures;
        private UpdateCache _cache;

        public event Action StateChanged;
        public UpdateState State => _state.Copy();
        public bool IsInstalling { get; private set; }

        /// <summary>For tests: replaces the HTTP layer.</summary>
        public UpdateService(AppSettings settings, HttpMessageHandler handler = null)
        {
            _settings = settings;
            _http = new HttpClient(handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
            {
                Timeout = TimeSpan.FromSeconds(30),
            };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NoCap-Updater", AppPaths.CurrentVersionText));
        }

        public static string AssetName => AppPaths.IsInstalledEdition ? InstallerAsset : PortableAsset;

        public void Start()
        {
            LoadCache();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _timer.Tick += (s, e) => { if (DueForAutoCheck(CheckInterval)) CheckNow(false); };
            _timer.Start();
            if (Application.Current != null)
                Application.Current.Activated += (s, e) => { if (DueForAutoCheck(FocusInterval)) CheckNow(false); };
            NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
            // First check shortly after startup so the tray icon and hotkeys are never held up by the network.
            var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            first.Tick += (s, e) => { first.Stop(); if (_settings.AutoCheckUpdates) CheckNow(false); };
            first.Start();
        }

        private void OnNetworkChanged(object sender, NetworkAvailabilityEventArgs e)
        {
            if (!e.IsAvailable) return;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => { if (DueForAutoCheck(FocusInterval)) CheckNow(false); }));
        }

        private bool DueForAutoCheck(TimeSpan interval)
        {
            if (!_settings.AutoCheckUpdates || _checking || _downloading || IsInstalling) return false;
            var now = DateTime.UtcNow;
            return now >= _notBeforeUtc && now - _lastAttemptUtc >= interval;
        }

        public bool IsPostponed(string version) =>
            !string.IsNullOrEmpty(version) && string.Equals(_settings.PostponedVersion, version, StringComparison.OrdinalIgnoreCase);

        public void Postpone(string version)
        {
            _settings.PostponedVersion = version;
            try { _settings.Save(); } catch (Exception ex) { Log.Warn("Postpone not saved: " + ex.Message); }
            Raise();
        }

        private void Publish(UpdateState s)
        {
            s.NextCheckUtc = _settings.AutoCheckUpdates ? (DateTime?)Max(_lastAttemptUtc + CheckInterval, _notBeforeUtc) : null;
            _state = s;
            Raise();
        }

        private void Raise()
        {
            try { StateChanged?.Invoke(); } catch (Exception ex) { Log.Error("Update listener failed", ex); }
        }

        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

        // ---------------- checking ----------------

        /// <summary>Checks now. Manual checks show progress and a cooldown applies; automatic checks stay quiet unless something is found.</summary>
        public async void CheckNow(bool manual)
        {
            try { await CheckAsync(manual); }
            catch (Exception ex) { Log.Error("Update check crashed", ex); }
        }

        public async Task CheckAsync(bool manual)
        {
            if (_checking || _downloading || IsInstalling) return; // single flight
            var now = DateTime.UtcNow;
            if (manual && now - _lastManualUtc < ManualCooldown && _state.Kind != UpdateKind.Error) return;
            if (now < _notBeforeUtc)
            {
                if (manual) Publish(Failed(UpdatePhase.Check, "GitHub asked NoCap to wait before checking again. Try after " + _notBeforeUtc.ToLocalTime().ToShortTimeString() + ".", false));
                return;
            }
            if (manual) _lastManualUtc = now;
            _lastAttemptUtc = now;

            if (!NetworkInterface.GetIsNetworkAvailable())
            {
                Publish(Failed(UpdatePhase.Check, "You're offline, so NoCap couldn't check for updates.", true));
                return;
            }

            _checking = true;
            var keep = _state.Kind == UpdateKind.Ready || _state.Kind == UpdateKind.Available;
            if (manual || !keep)
            {
                var checking = _state.Copy(); checking.Kind = UpdateKind.Checking; checking.Message = null;
                if (manual) Publish(checking);
            }
            try
            {
                var release = await FetchLatestAsync();
                _failures = 0;
                _notBeforeUtc = DateTime.MinValue;
                ApplyRelease(release, DateTime.UtcNow);
            }
            catch (RateLimitException rl)
            {
                _notBeforeUtc = rl.RetryAtUtc;
                Publish(Failed(UpdatePhase.Check, "GitHub is limiting update checks right now. NoCap will try again after " + rl.RetryAtUtc.ToLocalTime().ToShortTimeString() + ".", false));
            }
            catch (Exception ex)
            {
                _failures++;
                // back off: 5, 10, 20, 40, then 60 minutes between automatic tries
                _notBeforeUtc = DateTime.UtcNow + TimeSpan.FromMinutes(Math.Min(60, 5 * Math.Pow(2, Math.Min(4, _failures - 1))));
                Log.Warn("Update check failed: " + ex.Message);
                bool offline = ex is HttpRequestException || ex is TaskCanceledException || ex is WebException;
                Publish(Failed(UpdatePhase.Check, offline ? "NoCap couldn't reach GitHub to check for updates." : "The update check failed: " + ex.Message, offline));
            }
            finally { _checking = false; }
        }

        private UpdateState Failed(UpdatePhase phase, string message, bool offline)
        {
            var s = _state.Copy();
            s.Kind = UpdateKind.Error;
            s.FailedPhase = phase;
            s.Message = message;
            s.Offline = offline;
            return s;
        }

        private sealed class RateLimitException : Exception
        {
            public DateTime RetryAtUtc { get; }
            public RateLimitException(DateTime at) : base("rate limited") { RetryAtUtc = at; }
        }

        private async Task<GitHubRelease> FetchLatestAsync()
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl))
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                if (!string.IsNullOrEmpty(_cache?.ETag) && !string.IsNullOrEmpty(_cache.ReleaseJson))
                    request.Headers.TryAddWithoutValidation("If-None-Match", _cache.ETag);
                using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
                {
                    if (response.StatusCode == HttpStatusCode.NotModified && _cache?.ReleaseJson != null)
                    {
                        _cache.LastCheckUtc = DateTime.UtcNow; SaveCache();
                        return ParseRelease(_cache.ReleaseJson);
                    }
                    if ((int)response.StatusCode == 403 || (int)response.StatusCode == 429)
                    {
                        throw new RateLimitException(RetryAt(response));
                    }
                    if (response.StatusCode == HttpStatusCode.NotFound) return null; // no release published yet
                    response.EnsureSuccessStatusCode();
                    string json = await ReadLimitedStringAsync(response.Content, 2 * 1024 * 1024);
                    var release = ParseRelease(json);
                    _cache = new UpdateCache { ETag = response.Headers.ETag?.ToString(), ReleaseJson = json, LastCheckUtc = DateTime.UtcNow };
                    SaveCache();
                    return release;
                }
            }
        }

        private static DateTime RetryAt(HttpResponseMessage response)
        {
            var now = DateTime.UtcNow;
            var ra = response.Headers.RetryAfter;
            if (ra?.Delta != null) return now + ra.Delta.Value;
            if (ra?.Date != null) return ra.Date.Value.UtcDateTime;
            if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values) && long.TryParse(values.FirstOrDefault(), out long epoch))
                return DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime.AddSeconds(5);
            return now + TimeSpan.FromMinutes(15);
        }

        private static async Task<string> ReadLimitedStringAsync(HttpContent content, int limit)
        {
            using (var stream = await content.ReadAsStreamAsync())
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[16384];
                int read;
                while ((read = await stream.ReadAsync(chunk, 0, chunk.Length)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > limit) throw new InvalidDataException("The response was larger than expected.");
                }
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        public static GitHubRelease ParseRelease(string json)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (GitHubRelease)new DataContractJsonSerializer(typeof(GitHubRelease)).ReadObject(ms);
        }

        /// <summary>Turns a release (or null when none exists) into a state. Public for the self-test.</summary>
        public void ApplyRelease(GitHubRelease release, DateTime checkedUtc)
        {
            var s = new UpdateState { LastCheckUtc = checkedUtc };
            if (release == null || release.Draft || release.Prerelease || ParseVersion(release.TagName) == null)
            {
                _release = null;
                s.Kind = UpdateKind.UpToDate;
                Publish(s);
                return;
            }
            _release = release;
            s.Latest = ParseVersion(release.TagName).ToString(3);
            s.Notes = release.Body ?? "";
            s.ReleaseUrl = SafeReleaseUrl(release.HtmlUrl);
            var asset = release.Assets?.FirstOrDefault(a => a.Name == AssetName);
            s.SizeBytes = asset?.Size ?? 0;

            if (!s.HasNewer) { s.Kind = UpdateKind.UpToDate; Publish(s); return; }
            if (_state.Kind == UpdateKind.Ready && _state.Latest == s.Latest && File.Exists(_state.ReadyFile))
            {
                s.Kind = UpdateKind.Ready; s.ReadyFile = _state.ReadyFile; s.DownloadedBytes = s.SizeBytes;
                Publish(s); return;
            }
            if (asset == null || release.Assets.All(a => a.Name != SumsAsset))
            {
                s.Kind = UpdateKind.Error; s.FailedPhase = UpdatePhase.Check;
                s.Message = "NoCap " + s.Latest + " is out, but its " + AssetName + " download isn't ready yet. NoCap will look again shortly.";
                Publish(s); return;
            }
            s.Kind = UpdateKind.Available;
            Publish(s);
        }

        internal static string SafeReleaseUrl(string url) =>
            url != null && Owners.Any(o => url.StartsWith("https://github.com/" + o + "/" + Repo + "/releases/", StringComparison.Ordinal)) ? url : ReleasesPage;

        public static Version ParseVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string t = tag.Trim().TrimStart('v', 'V');
            if (!Version.TryParse(t, out var v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        public static int Compare(string a, string b)
        {
            var va = ParseVersion(a); var vb = ParseVersion(b);
            if (va == null || vb == null) return 0;
            return va.CompareTo(vb);
        }

        // ---------------- downloading ----------------

        /// <summary>Downloads and verifies the update. Only runs when the user presses Download.</summary>
        public async void Download()
        {
            try { await DownloadAsync(); }
            catch (Exception ex) { Log.Error("Update download crashed", ex); }
        }

        public async Task DownloadAsync()
        {
            bool canStart = _state.Kind == UpdateKind.Available || (_state.Kind == UpdateKind.Error && _state.FailedPhase != UpdatePhase.Check && _release != null);
            if (_downloading || _checking || IsInstalling || !canStart || _release == null) return;
            var release = _release;
            var asset = release.Assets.First(a => a.Name == AssetName);
            var sumsAsset = release.Assets.First(a => a.Name == SumsAsset);
            string version = ParseVersion(release.TagName).ToString(3);
            _downloading = true;
            string partial = null;
            try
            {
                if (!NetworkInterface.GetIsNetworkAvailable()) throw new UpdateException("You're offline. Connect to the internet and try again.");
                if (asset.Size <= 0 || asset.Size > MaxDownloadBytes) throw new UpdateException("The release lists an unexpected download size.");
                CheckAssetUrl(asset);       // refuse a foreign link before fetching anything
                CheckAssetUrl(sumsAsset);

                var s = _state.Copy(); s.Kind = UpdateKind.Downloading; s.DownloadedBytes = 0; s.SizeBytes = asset.Size; s.Message = null;
                Publish(s);

                string expected = await ExpectedHashAsync(sumsAsset, asset);
                string dir = Path.Combine(AppPaths.UpdateDirectory, version);
                CleanUpdateDirectory(keep: null);
                Directory.CreateDirectory(dir);
                string final = Path.Combine(dir, asset.Name);
                partial = final + ".partial";

                string actual = await DownloadFileAsync(asset, partial);

                var v = _state.Copy(); v.Kind = UpdateKind.Verifying; v.DownloadedBytes = asset.Size;
                Publish(v);
                await Task.Run(() => Verify(partial, expected, actual, asset, version));

                if (File.Exists(final)) File.Delete(final);
                File.Move(partial, final);
                partial = null;
                var r = _state.Copy(); r.Kind = UpdateKind.Ready; r.ReadyFile = final; r.Message = null;
                Publish(r);
                Log.Info("Update " + version + " downloaded and verified: " + final);
            }
            catch (Exception ex)
            {
                Log.Warn("Update download failed: " + ex);
                string msg = ex is UpdateException ? ex.Message
                           : ex is HttpRequestException || ex is TaskCanceledException || ex is IOException ? "The download didn't finish. Check your connection and try again."
                           : "The download failed: " + ex.Message;
                Publish(Failed(UpdatePhase.Download, msg, false));
            }
            finally
            {
                _downloading = false;
                if (partial != null) try { File.Delete(partial); } catch { }
            }
        }

        private sealed class UpdateException : Exception { public UpdateException(string m) : base(m) { } }

        public static void CheckUrl(Uri uri)
        {
            if (uri == null || uri.Scheme != Uri.UriSchemeHttps || !AllowedHosts.Contains(uri.Host.ToLowerInvariant()))
                throw new UpdateException("The download came from an unexpected address (" + (uri?.Host ?? "none") + "), so NoCap stopped.");
        }

        internal static bool IsOwnAssetUrl(string url, string name) =>
            url != null && name != null
            && Owners.Any(o => url.StartsWith("https://github.com/" + o + "/" + Repo + "/releases/download/", StringComparison.Ordinal))
            && url.EndsWith("/" + name, StringComparison.Ordinal);

        private static void CheckAssetUrl(GitHubAsset asset)
        {
            if (!IsOwnAssetUrl(asset.Url, asset.Name))
                throw new UpdateException("The release points " + asset.Name + " at an unexpected address, so NoCap stopped.");
        }

        private async Task<string> ExpectedHashAsync(GitHubAsset sums, GitHubAsset asset)
        {
            CheckAssetUrl(sums);
            using (var response = await _http.GetAsync(sums.Url, HttpCompletionOption.ResponseHeadersRead))
            {
                CheckUrl(response.RequestMessage.RequestUri);
                response.EnsureSuccessStatusCode();
                string text = await ReadLimitedStringAsync(response.Content, 64 * 1024);
                string hash = ParseSums(text, asset.Name);
                if (hash == null) throw new UpdateException("The release's SHA256SUMS doesn't list " + asset.Name + ".");
                // GitHub also publishes its own digest per asset; when present the two must agree.
                if (!string.IsNullOrEmpty(asset.Digest) && asset.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(asset.Digest.Substring(7), hash, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateException("The release's checksums disagree, so NoCap won't use this download.");
                return hash;
            }
        }

        public static string ParseSums(string text, string name)
        {
            foreach (var raw in (text ?? "").Split('\n'))
            {
                var line = raw.Trim();
                int space = line.IndexOf(' ');
                if (space != 64) continue;
                string hash = line.Substring(0, 64);
                string file = line.Substring(space).Trim().TrimStart('*');
                if (file == name && hash.All(Uri.IsHexDigit)) return hash.ToLowerInvariant();
            }
            return null;
        }

        private async Task<string> DownloadFileAsync(GitHubAsset asset, string path)
        {
            CheckAssetUrl(asset);
            using (var response = await _http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead))
            {
                CheckUrl(response.RequestMessage.RequestUri);
                response.EnsureSuccessStatusCode();
                long? length = response.Content.Headers.ContentLength;
                if (length.HasValue && length.Value != asset.Size) throw new UpdateException("The download is a different size from the release listing.");
                using (var sha = SHA256.Create())
                using (var input = await response.Content.ReadAsStreamAsync())
                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    var lastReport = DateTime.MinValue;
                    int read;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > asset.Size || total > MaxDownloadBytes) throw new UpdateException("The download is larger than the release listing.");
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        await output.WriteAsync(buffer, 0, read);
                        if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(120))
                        {
                            lastReport = DateTime.UtcNow;
                            var p = _state.Copy(); p.DownloadedBytes = total; _state = p; Raise();
                        }
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    if (total != asset.Size) throw new UpdateException("The download stopped early.");
                    var done = _state.Copy(); done.DownloadedBytes = total; _state = done; Raise();
                    return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
        }

        /// <summary>Hash, PE image, version, product, Authenticode and publisher checks. Throws when anything is off.</summary>
        public static void Verify(string path, string expectedHash, string actualHash, GitHubAsset asset, string version)
        {
            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download doesn't match the release's SHA-256 digest, so NoCap deleted it.");
            CheckPe(path);
            var info = FileVersionInfo.GetVersionInfo(path);
            if (asset.Name == PortableAsset)
            {
                if (!string.Equals(info.ProductName, "NoCap", StringComparison.Ordinal))
                    throw new UpdateException("The download isn't NoCap (product name \"" + info.ProductName + "\").");
                var fileVersion = ParseVersion(info.ProductVersion?.Split('+')[0]);
                if (fileVersion == null || fileVersion.ToString(3) != version)
                    throw new UpdateException("The download says it's version " + info.ProductVersion + ", not " + version + ".");
            }
            VerifySignature(path);
        }

        public static void CheckPe(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                if (fs.Length < 1024 || br.ReadUInt16() != 0x5A4D) throw new UpdateException("The download isn't a Windows program.");
                fs.Position = 0x3C;
                int peOffset = br.ReadInt32();
                if (peOffset <= 0 || peOffset > fs.Length - 24) throw new UpdateException("The download isn't a valid Windows program.");
                fs.Position = peOffset;
                if (br.ReadUInt32() != 0x00004550) throw new UpdateException("The download isn't a valid Windows program.");
            }
        }

        public static void VerifySignature(string path)
        {
            int trust = Native.VerifyAuthenticode(path);
            if (trust != 0) throw new UpdateException("The download isn't validly signed (code 0x" + trust.ToString("X8") + "), so NoCap won't install it.");
            string newSigner = SignerName(path);
            string current = SignerName(AppPaths.ExecutablePath);
            if (current == null)
            {
                Log.Warn("This copy of NoCap isn't signed (a development build); accepting the update's signer " + newSigner);
                return;
            }
            if (!string.Equals(current, newSigner, StringComparison.Ordinal))
                throw new UpdateException("The download is signed by \"" + newSigner + "\", not by NoCap's publisher \"" + current + "\".");
        }

        /// <summary>The signer's CN and O, which stay the same when Artifact Signing rotates its short-lived certificates.</summary>
        public static string SignerName(string path)
        {
            try
            {
                var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
                string cn = cert.GetNameInfo(X509NameType.SimpleName, false);
                string o = cert.Subject.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("O=", StringComparison.Ordinal));
                return cn + (o != null ? " (" + o.Substring(2) + ")" : "");
            }
            catch { return null; }
        }

        // ---------------- installing ----------------

        /// <summary>Starts the verified update and asks NoCap to close. Returns an error message, or null on success.</summary>
        public string Install(string updatedFrom)
        {
            var s = _state;
            if (s.Kind != UpdateKind.Ready || !File.Exists(s.ReadyFile)) return "The update isn't ready yet. Download it first.";
            try
            {
                // Re-check right before running it: the file sat on disk since it was verified.
                CheckPe(s.ReadyFile);
                VerifySignature(s.ReadyFile);
                IsInstalling = true;
                var i = s.Copy(); i.Kind = UpdateKind.Installing; Publish(i);
                int pid = Process.GetCurrentProcess().Id;
                ProcessStartInfo psi;
                if (AppPaths.IsInstalledEdition)
                {
                    psi = new ProcessStartInfo(s.ReadyFile,
                        "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATEDFROM=" + updatedFrom + " /WAITPID=" + pid) { UseShellExecute = false };
                }
                else
                {
                    psi = new ProcessStartInfo(s.ReadyFile,
                        "--apply-update \"" + AppPaths.ExecutablePath + "\" " + pid + " " + updatedFrom) { UseShellExecute = false };
                }
                Process.Start(psi);
                Log.Info("Started update to " + s.Latest + " (" + (AppPaths.IsInstalledEdition ? "installer" : "portable") + ")");
                return null;
            }
            catch (Exception ex)
            {
                IsInstalling = false;
                Log.Error("Update install failed to start", ex);
                Publish(Failed(UpdatePhase.Install, "The update couldn't start: " + ex.Message, false));
                return "The update couldn't start: " + ex.Message;
            }
        }

        public void CancelInstalling()
        {
            IsInstalling = false;
            if (_state.Kind == UpdateKind.Installing) { var s = _state.Copy(); s.Kind = UpdateKind.Ready; Publish(s); }
        }

        public static void CleanUpdateDirectory(string keep)
        {
            try
            {
                if (!Directory.Exists(AppPaths.UpdateDirectory)) return;
                foreach (var dir in Directory.GetDirectories(AppPaths.UpdateDirectory))
                {
                    if (keep != null && string.Equals(Path.GetFullPath(dir), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
                    try { Directory.Delete(dir, true); } catch { /* the helper may still be running from it; next start cleans it */ }
                }
            }
            catch (Exception ex) { Log.Warn("Update folder cleanup: " + ex.Message); }
        }

        // ---------------- cache ----------------

        private void LoadCache()
        {
            try
            {
                if (!File.Exists(AppPaths.UpdateCacheFile)) return;
                using (var fs = File.OpenRead(AppPaths.UpdateCacheFile))
                    _cache = (UpdateCache)new DataContractJsonSerializer(typeof(UpdateCache)).ReadObject(fs);
                if (_cache?.ReleaseJson == null) return;
                // Show what we already know straight away; a real check follows shortly.
                var release = ParseRelease(_cache.ReleaseJson);
                if (release != null && Compare(release.TagName, AppPaths.CurrentVersionText) > 0) ApplyRelease(release, _cache.LastCheckUtc);
                else _state = new UpdateState { Kind = UpdateKind.Idle, LastCheckUtc = _cache.LastCheckUtc };
            }
            catch (Exception ex) { Log.Warn("Update cache unreadable: " + ex.Message); _cache = null; }
        }

        private void SaveCache()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LocalDirectory);
                string temp = AppPaths.UpdateCacheFile + ".tmp";
                using (var fs = File.Create(temp)) new DataContractJsonSerializer(typeof(UpdateCache)).WriteObject(fs, _cache);
                if (File.Exists(AppPaths.UpdateCacheFile)) File.Delete(AppPaths.UpdateCacheFile);
                File.Move(temp, AppPaths.UpdateCacheFile);
            }
            catch (Exception ex) { Log.Warn("Update cache not saved: " + ex.Message); }
        }

        public void Dispose()
        {
            _timer?.Stop();
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
            _http.Dispose();
        }
    }
}
