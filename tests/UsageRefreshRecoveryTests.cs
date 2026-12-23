using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using QuotaBar;

internal static class UsageRefreshRecoveryTests
{
    public static void ManualRefreshReconnectsAndRetries()
    {
        string cachePath = TemporaryCachePath();
        FakeUsageReader reader = new FakeUsageReader(false, true);
        try
        {
            using (UsageService service = new UsageService(reader, cachePath))
            {
                Assert(service.RefreshNow(), "manual refresh did not recover");
                UsageRefreshState state = service.RefreshState();
                Assert(reader.Attempts == 2, "manual refresh did not retry once");
                Assert(reader.ResetCount == 1, "stale connection was not reset");
                Assert(state.LastAttemptSucceeded, "successful retry was not recorded");
                Assert(state.ConsecutiveFailures == 0, "failure count was not cleared");
            }
        }
        finally
        {
            if (File.Exists(cachePath)) File.Delete(cachePath);
        }
    }

    public static void AutomaticFailureResetsConnectionForNextAttempt()
    {
        string cachePath = TemporaryCachePath();
        FakeUsageReader reader = new FakeUsageReader(false, true);
        try
        {
            using (UsageService service = new UsageService(reader, cachePath))
            {
                Assert(service.RequestRefresh(5, false), "automatic refresh did not start");
                WaitForRefresh(service);
                UsageRefreshState failed = service.RefreshState();
                Assert(!failed.LastAttemptSucceeded, "failed automatic refresh was marked successful");
                Assert(failed.ConsecutiveFailures == 1, "failure count was not recorded");
                Assert(reader.ResetCount == 1, "failed automatic refresh did not reset the connection");

                Assert(service.RequestRefresh(5, true), "recovery refresh did not start");
                WaitForRefresh(service);
                UsageRefreshState recovered = service.RefreshState();
                Assert(recovered.LastAttemptSucceeded, "fresh connection did not recover");
                Assert(recovered.ConsecutiveFailures == 0, "recovery did not clear failure count");
                Assert(reader.Attempts == 2, "unexpected recovery attempt count");
            }
        }
        finally
        {
            if (File.Exists(cachePath)) File.Delete(cachePath);
        }
    }

    public static void ClickDuringAutomaticRefreshSharesOneRetry()
    {
        string cachePath = TemporaryCachePath();
        FakeUsageReader reader = new FakeUsageReader(false, true);
        try
        {
            using (ManualResetEvent release = new ManualResetEvent(false))
            using (UsageService service = new UsageService(reader, cachePath))
            {
                reader.BlockFirstAttempt = release;
                Assert(service.RequestRefresh(60, false), "automatic refresh did not start");
                try
                {
                    for (int click = 0; click < 5; click++)
                        Assert(!service.RequestRefresh(60, true), "started a competing refresh");
                }
                finally { release.Set(); }
                WaitForRefresh(service);
                Assert(reader.Attempts == 2 && reader.ResetCount == 1, "clicks must share a single retry");
                Assert(service.RefreshState().LastAttemptSucceeded, "joined refresh did not recover");
                Assert(!service.RequestRefresh(60, false), "automatic interval was lost");
            }
        }
        finally
        {
            if (File.Exists(cachePath)) File.Delete(cachePath);
        }
    }

    public static void FailedRetryKeepsTrustedCache()
    {
        string cachePath = TemporaryCachePath();
        FakeUsageReader reader = new FakeUsageReader(true, false, false);
        try
        {
            using (UsageService service = new UsageService(reader, cachePath))
            {
                Assert(service.RefreshNow(), "expected an initial reading");
                Assert(service.Snapshot().WeeklyRemaining == 92, "initial quota was not applied");
                string saved = File.ReadAllText(cachePath);
                Assert(service.RequestRefresh(3600, true), "manual click should bypass the interval");
                WaitForRefresh(service);
                UsageRefreshState state = service.RefreshState();
                Assert(!state.LastAttemptSucceeded && state.ConsecutiveFailures == 1, "failure not reported");
                Assert(reader.Attempts == 3, "manual refresh did not stop after one retry");
                Assert(service.Snapshot().WeeklyRemaining == 92, "last known quota disappeared");
                Assert(File.ReadAllText(cachePath) == saved, "failed retry overwrote cache");
            }
        }
        finally
        {
            if (File.Exists(cachePath)) File.Delete(cachePath);
        }
    }

    private static void WaitForRefresh(UsageService service)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (service.RefreshState().IsRefreshing && DateTime.UtcNow < deadline)
            Thread.Sleep(10);
        Assert(!service.RefreshState().IsRefreshing, "refresh did not finish");
    }

    private static string TemporaryCachePath()
    {
        return Path.Combine(Path.GetTempPath(), "codex-overlay-usage-test-" +
            Guid.NewGuid().ToString("N") + ".ini");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FakeUsageReader : IUsageReader
    {
        private readonly Queue<bool> results;

        public FakeUsageReader(params bool[] results)
        {
            this.results = new Queue<bool>(results);
        }

        public int Attempts { get; private set; }
        public int ResetCount { get; private set; }
        public string LastError { get; private set; }
        public ManualResetEvent BlockFirstAttempt { get; set; }

        public bool TryReadUsage(out UsageData usage)
        {
            Attempts++;
            if (Attempts == 1 && BlockFirstAttempt != null)
                Assert(BlockFirstAttempt.WaitOne(5000), "blocked test request timed out");
            bool succeeds = results.Count > 0 && results.Dequeue();
            usage = new UsageData();
            if (!succeeds)
            {
                LastError = "simulated stale connection";
                return false;
            }

            LastError = String.Empty;
            usage.HasPlan = true;
            usage.HasShortRemaining = true;
            usage.HasShortWindowMinutes = true;
            usage.HasShortResetText = true;
            usage.HasWeeklyRemaining = true;
            usage.HasWeeklyResetText = true;
            usage.HasRateLimitStatus = true;
            usage.Plan = "Plus";
            usage.ShortRemaining = 50;
            usage.ShortWindowMinutes = 300;
            usage.ShortResetText = "19:06";
            usage.WeeklyRemaining = 92;
            usage.WeeklyResetText = "9月30日 14:06";
            usage.RateLimitStatus = "正常";
            usage.ProfileTokensText = "28.9亿";
            usage.LifetimeTokens = 2888131177L;
            usage.Source = "test";
            usage.UpdatedUtc = DateTime.UtcNow;
            return true;
        }

        public void ResetConnection()
        {
            ResetCount++;
        }

        public void Dispose()
        {
        }
    }
}
