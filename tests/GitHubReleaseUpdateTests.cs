using System;
using System.Net;
using System.Threading;

namespace QuotaBar
{
    internal static class GitHubReleaseUpdateTests
    {
        public static void NewerStableReleaseIsDetected()
        {
            GitHubReleaseUpdateSnapshot result = GitHubReleaseUpdateService.EvaluateReleaseUrl(
                "https://github.com/floretly/QuotaBar/releases/tag/v1.1.0");
            Assert(result != null && result.UpdateAvailable, "new release was not detected");
            Assert(result.LatestVersion == "1.1.0", result == null ? "missing result" : result.LatestVersion);
        }

        public static void PrereleaseIsIgnored()
        {
            GitHubReleaseUpdateSnapshot result = GitHubReleaseUpdateService.EvaluateReleaseUrl(
                "https://github.com/floretly/QuotaBar/releases/tag/v1.1.0-beta.1");
            Assert(result == null, "prerelease was accepted");
        }

        public static void ForeignReleaseUrlIsRejected()
        {
            GitHubReleaseUpdateSnapshot result = GitHubReleaseUpdateService.EvaluateReleaseUrl(
                "https://example.com/floretly/QuotaBar/releases/tag/v1.1.0");
            Assert(result == null, "foreign release URL was accepted");
        }

        public static void CurrentReleaseDoesNotPrompt()
        {
            GitHubReleaseUpdateSnapshot result = GitHubReleaseUpdateService.EvaluateReleaseUrl(
                "https://github.com/floretly/QuotaBar/releases/tag/v" + ProductInfo.Version);
            Assert(result != null && !result.UpdateAvailable, "current release prompted an update");
        }

        private const string ReleaseUrl = "https://github.com/floretly/QuotaBar/releases/tag/v1.1.0";
        private const string ApiResult = "{\"draft\":false,\"prerelease\":false,\"tag_name\":\"v1.1.0\"," +
            "\"published_at\":\"2026-12-23T08:20:43Z\",\"html_url\":\"" + ReleaseUrl + "\"}";

        public static void ApiFallbackRequiresPublishedStableRelease()
        {
            Assert(GitHubReleaseUpdateService.ParseApiReleaseUrl(ApiResult) == ReleaseUrl,
                "published QuotaBar release rejected");
            foreach (string invalid in new[] {
                "<html>access denied</html>",
                ApiResult.Replace("\"draft\":false", "\"draft\":true"),
                ApiResult.Replace("\"prerelease\":false", "\"prerelease\":true"),
                ApiResult.Replace("\"draft\":false,", String.Empty),
                ApiResult.Replace("1.1.0", "1.1.0-beta"),
                ApiResult.Replace("floretly/QuotaBar", "other/QuotaBar"),
                ApiResult.Replace("tag/v1.1.0", "tag/v1.2.0"),
                ApiResult.Replace("\"2026-12-23T08:20:43Z\"", "null"),
                ApiResult + new string(' ', 256 * 1024) })
                Assert(GitHubReleaseUpdateService.ParseApiReleaseUrl(invalid) == null, "untrusted GitHub metadata accepted");
        }

        public static void UpdatePollIntervalsAndManualOverride()
        {
            DateTime now = DateTime.UtcNow;
            Assert(GitHubReleaseUpdateService.ShouldCheck(now, null, false, false), "startup check skipped");
            Assert(!GitHubReleaseUpdateService.ShouldCheck(now, now.AddMinutes(-29), false, false),
                "success interval too short");
            Assert(GitHubReleaseUpdateService.ShouldCheck(now, now.AddMinutes(-30), false, false),
                "success interval too long");
            Assert(!GitHubReleaseUpdateService.ShouldCheck(now, now.AddMinutes(-4), true, false),
                "failed checks retried too fast");
            Assert(GitHubReleaseUpdateService.ShouldCheck(now, now.AddMinutes(-5), true, false),
                "missing failure retry");
            Assert(GitHubReleaseUpdateService.ShouldCheck(now, now, false, true), "manual check throttled");
            Assert(GitHubReleaseUpdateService.ShouldCheck(now, now.AddMinutes(1), false, false),
                "clock rollback prevented checks");
        }

        public static void ChecksRecoverAndReportFailures()
        {
            bool offline = true;
            int requests = 0;
            using (GitHubReleaseUpdateService service = new GitHubReleaseUpdateService(delegate(bool api)
            {
                requests++;
                if (!api) throw new WebException("simulated redirect failure");
                return offline ? null : ApiResult;
            }))
            {
                service.RequestCheck();
                WaitForCheck(service);
                Assert(requests == 2 && !String.IsNullOrEmpty(service.Snapshot().LastError),
                    "empty GitHub response was reported as up to date");
                service.RequestCheck();
                Assert(!service.Snapshot().IsChecking && requests == 2, "immediate automatic retry");
                offline = false;
                service.RequestCheck(true);
                WaitForCheck(service);
                GitHubReleaseUpdateSnapshot update = service.Snapshot();
                Assert(requests == 4 && update.UpdateAvailable && update.ReleaseUrl == ReleaseUrl &&
                    String.IsNullOrEmpty(update.LastError), "API fallback recovery failed");
                offline = true;
                service.RequestCheck(true);
                WaitForCheck(service);
                Assert(service.Snapshot().UpdateAvailable && !String.IsNullOrEmpty(service.Snapshot().LastError),
                    "failure erased already detected release");
            }
        }

        private static void WaitForCheck(GitHubReleaseUpdateService service)
        {
            Assert(SpinWait.SpinUntil(() => !service.Snapshot().IsChecking, 5000) &&
                service.Snapshot().LastCheckedUtc.HasValue, "release check did not finish");
        }

        public static void ReleaseUrlAllowlistIsStrict()
        {
            Assert(GitHubReleaseUpdateService.LatestReleaseUrl ==
                "https://github.com/floretly/QuotaBar/releases/latest", "update check uses the old address");
            Assert(!GitHubReleaseUpdateService.IsAllowedReleaseUrl(
                "https://github.com/floretly/CodexUsageOverlay-Lite/releases/tag/v1.1.0"),
                "a release outside the renamed repository was trusted");
            Assert(GitHubReleaseUpdateService.IsAllowedReleaseUrl(
                "https://github.com/floretly/QuotaBar/releases/tag/v1.1.0"),
                "valid release URL was rejected");
            Assert(!GitHubReleaseUpdateService.IsAllowedReleaseUrl(
                "https://github.com/floretly/QuotaBar/releases/latest"),
                "unversioned release URL was accepted");
            Assert(!GitHubReleaseUpdateService.IsAllowedReleaseUrl(
                "https://github.com/floretly/QuotaBar/releases/tag/v1.1.0?download=1"),
                "release URL with query was accepted");
        }

        public static void InstallerDownloadUrlUsesReleaseVersion()
        {
            GitHubReleaseUpdateSnapshot update = GitHubReleaseUpdateService.EvaluateReleaseUrl(
                "https://github.com/floretly/QuotaBar/releases/tag/v1.1.0");
            string url = GitHubReleaseUpdateService.GetInstallerDownloadUrl(update);
            Assert(url ==
                "https://github.com/floretly/QuotaBar/releases/download/v1.1.0/" +
                "QuotaBar-Setup-1.1.0.exe", url);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
