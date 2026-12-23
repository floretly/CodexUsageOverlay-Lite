using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace QuotaBar
{
    internal sealed class GitHubReleaseUpdateSnapshot
    {
        public string CurrentVersion = GitHubReleaseUpdateService.CurrentVersion;
        public string LatestVersion = String.Empty;
        public string ReleaseUrl = String.Empty;
        public bool UpdateAvailable;
        public bool IsChecking;
        public DateTime? LastCheckedUtc;
        public string LastError = String.Empty;

        public GitHubReleaseUpdateSnapshot Clone()
        {
            return (GitHubReleaseUpdateSnapshot)MemberwiseClone();
        }
    }

    internal sealed class GitHubReleaseUpdateService : IDisposable
    {
        public const string CurrentVersion = ProductInfo.Version;
        public const string LatestReleaseUrl =
            ProductInfo.ReleasesUrl + "latest";
        private const string LatestReleaseApiUrl =
            "https://api.github.com/repos" + ProductInfo.RepositoryPath + "/releases/latest";

        private const string AllowedReleasePrefix =
            ProductInfo.RepositoryPath + "/releases/tag/";
        private const int RequestTimeoutMilliseconds = 8000;
        private const int MaximumApiBytes = 256 * 1024;
        private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(5);
        private static readonly Regex StableVersionPattern = new Regex(
            @"^(?:v)?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private readonly object sync = new object();
        private GitHubReleaseUpdateSnapshot state = new GitHubReleaseUpdateSnapshot();
        private readonly Func<bool, string> fetch;
        private HttpWebRequest activeRequest;
        private bool disposed;

        public GitHubReleaseUpdateService() : this(null) { }

        internal GitHubReleaseUpdateService(Func<bool, string> fetch)
        {
            this.fetch = fetch ?? FetchLatestRelease;
        }

        public GitHubReleaseUpdateSnapshot Snapshot()
        {
            lock (sync)
                return state.Clone();
        }

        public void RequestCheck()
        {
            RequestCheck(false);
        }

        internal static bool ShouldCheck(DateTime now, DateTime? lastChecked, bool failed, bool force)
        {
            // A clock correction must not postpone checking until the old time catches up.
            return force || !lastChecked.HasValue || now < lastChecked.Value ||
                now - lastChecked.Value >= (failed ? RetryInterval : CheckInterval);
        }

        public void RequestCheck(bool force)
        {
            lock (sync)
            {
                if (disposed || state.IsChecking || !ShouldCheck(DateTime.UtcNow,
                    state.LastCheckedUtc, !String.IsNullOrEmpty(state.LastError), force))
                    return;
                state.IsChecking = true;
                state.LastError = String.Empty;
            }

            try
            {
                if (ThreadPool.QueueUserWorkItem(delegate { CheckLatestRelease(); }))
                    return;
            }
            catch
            {
            }

            CompleteCheck(null, "无法启动更新检查，请重试。");
        }

        private void CheckLatestRelease()
        {
            try
            {
                GitHubReleaseUpdateSnapshot updated = EvaluateReleaseUrl(ResolveLatestReleaseUrl());
                CompleteCheck(updated, updated == null ? "GitHub 没有返回可验证的正式版本。" : String.Empty);
            }
            catch
            {
                CompleteCheck(null, "无法从 GitHub 获取最新版本，请检查网络后重试。");
            }
        }

        private void CompleteCheck(GitHubReleaseUpdateSnapshot updated, string error)
        {
            lock (sync)
            {
                if (disposed) return;
                // A temporary outage must not erase an already verified update.
                if (updated != null) state = updated;
                state.LastError = error;
                state.LastCheckedUtc = DateTime.UtcNow;
                state.IsChecking = false;
            }
        }

        private string ResolveLatestReleaseUrl()
        {
            try
            {
                string url = fetch(false);
                if (IsAllowedReleaseUrl(url)) return url;
            }
            catch (WebException) { }
            catch (IOException) { }

            // The website may be unavailable or return HTML instead of a redirect.
            return ParseApiReleaseUrl(fetch(true));
        }

        private string FetchLatestRelease(bool useApi)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(useApi ? LatestReleaseApiUrl : LatestReleaseUrl);
            request.Method = "GET";
            request.Accept = useApi ? "application/vnd.github+json" : "text/html";
            request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            request.UserAgent = ProductInfo.UserAgent;
            request.Timeout = RequestTimeoutMilliseconds;
            request.ReadWriteTimeout = RequestTimeoutMilliseconds;
            request.AllowAutoRedirect = false;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.UseDefaultCredentials = false;
            request.Credentials = null;
            request.Headers[HttpRequestHeader.CacheControl] = "no-cache";

            lock (sync)
            {
                if (disposed)
                {
                    request.Abort();
                    throw new ObjectDisposedException("GitHubReleaseUpdateService");
                }
                activeRequest = request;
            }

            try
            {
                using (Timer deadline = new Timer(delegate { request.Abort(); }, null, RequestTimeoutMilliseconds, Timeout.Infinite))
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    if (useApi) return ReadApiPayload(response);
                    int code = (int)response.StatusCode;
                    if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)
                        return null;
                    Uri destination;
                    string location = response.Headers[HttpResponseHeader.Location];
                    return Uri.TryCreate(new Uri(LatestReleaseUrl), location, out destination)
                        ? destination.AbsoluteUri : null;
                }
            }
            catch (WebException ex)
            {
                if (ex.Response != null) ex.Response.Close();
                throw;
            }
            finally
            {
                lock (sync) activeRequest = null;
            }
        }

        private static string ReadApiPayload(HttpWebResponse response)
        {
            if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaximumApiBytes)
                return null;
            using (Stream input = response.GetResponseStream())
            using (MemoryStream payload = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (payload.Length + count > MaximumApiBytes) return null;
                    payload.Write(buffer, 0, count);
                }
                return Encoding.UTF8.GetString(payload.GetBuffer(), 0, (int)payload.Length);
            }
        }

        internal static string ParseApiReleaseUrl(string json)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > MaximumApiBytes) return null;
            IDictionary<string, object> release;
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = MaximumApiBytes };
                release = serializer.DeserializeObject(json) as IDictionary<string, object>;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            object draft, prerelease, published, tag, url;
            DateTimeOffset publishedAt;
            string releaseTag;
            if (release == null ||
                !release.TryGetValue("draft", out draft) || !Object.Equals(draft, false) ||
                !release.TryGetValue("prerelease", out prerelease) || !Object.Equals(prerelease, false) ||
                !release.TryGetValue("published_at", out published) ||
                !DateTimeOffset.TryParse(published as string, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out publishedAt) ||
                !release.TryGetValue("tag_name", out tag) ||
                !release.TryGetValue("html_url", out url) ||
                !TryGetReleaseTag(url as string, out releaseTag) ||
                !String.Equals(releaseTag, tag as string, StringComparison.Ordinal) ||
                !IsAllowedReleaseUrl(url as string))
                return null;
            return (string)url;
        }

        internal static GitHubReleaseUpdateSnapshot EvaluateReleaseUrl(string releaseUrl)
        {
            string releaseTag;
            SemanticVersion current;
            SemanticVersion latest;
            if (!TryGetReleaseTag(releaseUrl, out releaseTag) ||
                !SemanticVersion.TryParse(CurrentVersion, out current) ||
                !SemanticVersion.TryParse(releaseTag, out latest))
                return null;

            GitHubReleaseUpdateSnapshot result = new GitHubReleaseUpdateSnapshot();
            result.LatestVersion = latest.DisplayVersion;
            result.ReleaseUrl = releaseUrl;
            result.UpdateAvailable = latest.CompareTo(current) > 0;
            return result;
        }

        internal static string GetInstallerDownloadUrl(GitHubReleaseUpdateSnapshot update)
        {
            if (update == null || !update.UpdateAvailable ||
                String.IsNullOrWhiteSpace(update.ReleaseUrl))
                return String.Empty;

            string releaseTag;
            if (!TryGetReleaseTag(update.ReleaseUrl, out releaseTag))
                return String.Empty;

            SemanticVersion latest;
            if (!SemanticVersion.TryParse(releaseTag, out latest))
                return String.Empty;

            string fileName = ProductInfo.InstallerPrefix + latest.DisplayVersion + ".exe";
            return ProductInfo.ReleasesUrl + "download/" +
                Uri.EscapeDataString(releaseTag) + "/" + Uri.EscapeDataString(fileName);
        }

        internal static bool IsAllowedReleaseUrl(string value)
        {
            string releaseTag;
            SemanticVersion version;
            return TryGetReleaseTag(value, out releaseTag) &&
                SemanticVersion.TryParse(releaseTag, out version);
        }

        private static bool TryGetReleaseTag(string value, out string releaseTag)
        {
            releaseTag = String.Empty;
            if (String.IsNullOrWhiteSpace(value))
                return false;

            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                !String.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Port != 443 || !String.IsNullOrEmpty(uri.UserInfo) ||
                !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment))
                return false;

            string path = "/" + uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
            if (!path.StartsWith(AllowedReleasePrefix, StringComparison.Ordinal))
                return false;

            string escapedTag = path.Substring(AllowedReleasePrefix.Length);
            if (escapedTag.Length == 0 || escapedTag.IndexOf('/') >= 0 ||
                escapedTag.IndexOf('\\') >= 0)
                return false;

            try { releaseTag = Uri.UnescapeDataString(escapedTag); }
            catch { return false; }
            return true;
        }

        public void Dispose()
        {
            HttpWebRequest request;
            lock (sync)
            {
                if (disposed)
                    return;
                disposed = true;
                state.IsChecking = false;
                request = activeRequest;
                activeRequest = null;
            }

            if (request != null)
            {
                try { request.Abort(); }
                catch { }
            }
        }

        private struct SemanticVersion : IComparable<SemanticVersion>
        {
            private ulong major;
            private ulong minor;
            private ulong patch;
            private string displayVersion;

            public string DisplayVersion
            {
                get { return displayVersion; }
            }

            public static bool TryParse(string value, out SemanticVersion version)
            {
                version = new SemanticVersion();
                if (String.IsNullOrEmpty(value))
                    return false;

                Match match = StableVersionPattern.Match(value);
                ulong major;
                ulong minor;
                ulong patch;
                if (!match.Success ||
                    !UInt64.TryParse(match.Groups[1].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out major) ||
                    !UInt64.TryParse(match.Groups[2].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out minor) ||
                    !UInt64.TryParse(match.Groups[3].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out patch))
                    return false;

                version.major = major;
                version.minor = minor;
                version.patch = patch;
                version.displayVersion = value.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                    ? value.Substring(1)
                    : value;
                return true;
            }

            public int CompareTo(SemanticVersion other)
            {
                int result = major.CompareTo(other.major);
                if (result != 0) return result;
                result = minor.CompareTo(other.minor);
                if (result != 0) return result;
                return patch.CompareTo(other.patch);
            }
        }
    }
}
