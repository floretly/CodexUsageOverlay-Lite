using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;

namespace QuotaBar
{
    internal static class RadarRecoveryTests
    {
        public static void AutomaticRetryRecoversWithoutUi()
        {
            int online = 0;
            WithRadar(100, delegate(bool direct)
            {
                if (Thread.VolatileRead(ref online) == 0) throw new WebException("offline");
                return Feed(false);
            }, delegate(ResetRadarService radar, string cache)
            {
                radar.Start();
                WaitFor(radar, Offline, "failed startup did not schedule another check");
                Interlocked.Exchange(ref online, 1);
                WaitFor(radar, Healthy, "background retry never recovered");
                DateTimeOffset? next = radar.Snapshot().NextCheckAt;
                Assert(next.HasValue && next.Value > DateTimeOffset.Now.AddMinutes(9) &&
                    next.Value <= DateTimeOffset.Now.AddMinutes(11), "normal polling interval was not restored");
            });
        }

        public static void ManualReconnectSkipsRetryDelay()
        {
            int online = 0;
            WithRadar(60000, delegate(bool direct)
            {
                if (Thread.VolatileRead(ref online) == 0) throw new WebException("offline");
                return Feed(false);
            }, delegate(ResetRadarService radar, string cache)
            {
                radar.Start();
                WaitFor(radar, Offline, "offline state not recorded");
                ResetRadarData failed = radar.Snapshot();
                Assert(OverlayForm.GetHeaderRadarLabel(failed) == "雷达离线" &&
                    ResetRadarDisplay.PanelDetail(failed, DateTimeOffset.Now).Contains("自动重试"),
                    "offline status does not explain the retry");
                Interlocked.Exchange(ref online, 1);
                Assert(radar.RequestRefresh(true), "manual reconnect declined while idle");
                WaitFor(radar, Healthy, "manual reconnect waited for the scheduled retry");
                Assert(OverlayForm.GetHeaderRadarLabel(radar.Snapshot()) == "雷达在线",
                    "healthy feed without a reset signal must show online");
            });
        }

        public static void RepeatedRequestsDoNotOverlap()
        {
            int calls = 0;
            using (ManualResetEvent release = new ManualResetEvent(false))
            {
                WithRadar(60000, delegate(bool direct)
                {
                    Interlocked.Increment(ref calls);
                    if (!release.WaitOne(5000)) throw new TimeoutException("test gate timed out");
                    return Feed(false);
                }, delegate(ResetRadarService radar, string cache)
                {
                    radar.Start();
                    try
                    {
                        WaitFor(radar, d => d.IsRefreshing && Thread.VolatileRead(ref calls) > 0,
                            "active request was not reported");
                        Assert(!radar.RequestRefresh(true) && !radar.RequestRefresh(true),
                            "duplicate manual checks started while busy");
                    }
                    finally { release.Set(); }
                    WaitFor(radar, Healthy, "in-flight request did not finish");
                    Assert(calls == 1, "duplicate downloads");
                });
            }
        }

        public static void InvalidHtmlFallsBackToDirect()
        {
            string routes = String.Empty;
            WithRadar(60000, delegate(bool direct)
            {
                routes += direct ? "D" : "P";
                return direct ? Feed(false) : "<html>Proxy sign-in required</html>";
            }, delegate(ResetRadarService radar, string cache)
            {
                Assert(radar.RefreshNow() && Healthy(radar.Snapshot()), "direct fallback failed");
                Assert(routes == "PD", "unexpected download order: " + routes);
            });
        }

        public static void DegradedFeedPreservesHealthyCache()
        {
            bool degraded = false;
            WithRadar(60000, direct => Feed(degraded), delegate(ResetRadarService radar, string cache)
            {
                Assert(radar.RefreshNow(), "initial healthy fetch failed");
                string original = File.ReadAllText(cache);
                degraded = true;
                Assert(!radar.RefreshNow(), "degraded feed counted as a successful check");
                ResetRadarData data = radar.Snapshot();
                ResetRadarNotification notification;
                Assert(data.LastSuccessfulCheckAt.HasValue && data.StatusLabel == "源站异常" &&
                    data.LastError.Contains("request_failed"), "upstream degradation was not identified");
                Assert(!data.Detail.Contains("30 小时") && !data.Detail.Contains("过期"),
                    "recent degraded data was reported as expired");
                Assert(!radar.TryCreateNotification(out notification), "degraded data raised a notification");
                Assert(File.ReadAllText(cache) == original, "degraded feed overwrote healthy cache");
            });
        }

        private static bool Offline(ResetRadarData data)
        {
            return !data.IsRefreshing && data.Status == ResetRadarStatus.Offline && data.NextCheckAt.HasValue;
        }

        private static bool Healthy(ResetRadarData data)
        {
            return !data.IsRefreshing && data.NetworkAvailable && !data.IsFromCache &&
                data.Status == ResetRadarStatus.NoSignal;
        }

        private static void WaitFor(ResetRadarService radar, Func<ResetRadarData, bool> ready, string error)
        {
            Assert(SpinWait.SpinUntil(() => ready(radar.Snapshot()), 5000), error);
        }

        private static void WithRadar(int retryMs, Func<bool, string> download, Action<ResetRadarService, string> test)
        {
            string root = Path.Combine(Path.GetTempPath(), "quotabar-radar-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string cache = Path.Combine(root, "cache.json");
            try
            {
                using (ResetRadarService radar = new ResetRadarService(cache, Path.Combine(root, "state.ini"),
                    download, retryMs))
                    test(radar, cache);
            }
            finally { Directory.Delete(root, true); }
        }

        private static string Feed(bool degraded)
        {
            string stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            string monitor = degraded ? "\"degraded\",\"errorCode\":\"request_failed\"" : "\"ok\",\"errorCode\":null";
            string item = degraded ? "{\"kind\":\"reset_completed\",\"announcedAt\":\"" + stamp +
                "\",\"scope\":{\"plans\":[\"all\"],\"windows\":[\"weekly\"]}," +
                "\"source\":{\"origin\":\"operator\",\"postId\":\"op_test\"},\"confidence\":0.95," +
                "\"rationale\":\"Operator-confirmed Codex quota reset without an X announcement.\"," +
                "\"text\":\"Test reset.\"}" : String.Empty;
            return "{\"schemaVersion\":1,\"generatedAt\":\"" + stamp + "\",\"lastSuccessfulCheckAt\":\"" + stamp +
                "\",\"monitor\":{\"status\":" + monitor + "},\"events\":[" + item + "]}";
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
