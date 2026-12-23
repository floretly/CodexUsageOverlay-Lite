using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace QuotaBar
{
    internal enum ResetRadarStatus
    {
        Loading,
        Offline,
        NoSignal,
        CompletedToday,
        ScheduledToday,
        ScheduledUpcoming
    }

    internal sealed class ResetRadarData
    {
        public ResetRadarStatus Status = ResetRadarStatus.Loading;
        public string StatusLabel = "雷达载入中";
        public string Detail = "正在检查公开重置公告";
        public string ScopeLabel = String.Empty;
        public string EventKind = String.Empty;
        public string EvidencePostId = String.Empty;
        public string SourceUrl = String.Empty;
        public DateTimeOffset? AnnouncedAt;
        public DateTimeOffset? EffectiveAt;
        public DateTimeOffset? EffectiveUntil;
        public DateTimeOffset? LastSuccessfulCheckAt;
        public double? Confidence;
        public DateTimeOffset FetchedAt;
        public DateTimeOffset? NextCheckAt;
        public bool IsRefreshing;
        public bool NetworkAvailable;
        public bool IsFromCache;
        public string LastError = String.Empty;

        public ResetRadarData Clone()
        {
            return (ResetRadarData)MemberwiseClone();
        }

        public string RevisionKey
        {
            get
            {
                return String.Join("|", new[]
                {
                    Status.ToString(), StatusLabel, Detail, ScopeLabel, EventKind,
                    EvidencePostId, SourceUrl, NetworkAvailable ? "1" : "0",
                    IsFromCache ? "1" : "0", LastError,
                    IsRefreshing ? "checking" : "idle",
                    Confidence.HasValue ? Confidence.Value.ToString("0.####", CultureInfo.InvariantCulture) : String.Empty,
                    FetchedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)
                });
            }
        }
    }

    internal static class ResetRadarDisplay
    {
        public static bool ShouldShow(ResetRadarData data, DateTimeOffset now)
        {
            if (data == null || !data.NetworkAvailable || data.IsFromCache ||
                String.IsNullOrWhiteSpace(data.SourceUrl))
                return false;

            if (data.Status == ResetRadarStatus.CompletedToday)
            {
                DateTimeOffset? completedAt = data.EffectiveAt ?? data.AnnouncedAt;
                return completedAt.HasValue &&
                    completedAt.Value.ToLocalTime().Date == now.ToLocalTime().Date;
            }

            bool scheduled = data.Status == ResetRadarStatus.ScheduledToday ||
                data.Status == ResetRadarStatus.ScheduledUpcoming;
            if (!scheduled)
                return false;
            return !data.EffectiveUntil.HasValue || data.EffectiveUntil.Value > now;
        }

        public static string ConfidenceSuffix(ResetRadarData data)
        {
            if (data == null || !data.Confidence.HasValue || data.Status == ResetRadarStatus.Offline ||
                data.Status == ResetRadarStatus.NoSignal || data.IsFromCache)
                return String.Empty;
            int percent = (int)Math.Round(data.Confidence.Value * 100d, MidpointRounding.AwayFromZero);
            return " · 置信度 " + percent.ToString(CultureInfo.InvariantCulture) + "%";
        }

        public static string BuildHeadline(ResetRadarData data, DateTimeOffset now)
        {
            if (data == null)
                return String.Empty;

            bool scheduled = data.Status == ResetRadarStatus.ScheduledToday ||
                data.Status == ResetRadarStatus.ScheduledUpcoming;
            if (!scheduled || !data.EffectiveAt.HasValue)
                return data.StatusLabel;

            DateTimeOffset localStart = data.EffectiveAt.Value.ToLocalTime();
            DateTime localToday = now.ToLocalTime().Date;
            if (now >= data.EffectiveAt.Value &&
                (!data.EffectiveUntil.HasValue || now < data.EffectiveUntil.Value))
                return "重置时段已开始";
            if (localStart.Date == localToday)
                return "预计今日" + FormatLocalTime(localStart) + "后有重置";
            if (localStart.Date == localToday.AddDays(1))
                return "预计明日" + FormatLocalTime(localStart) + "后有重置";
            return "预计" + FormatLocalDateTime(localStart) + "后有重置";
        }

        public static string BuildPillLabel(ResetRadarData data, DateTimeOffset now)
        {
            if (data == null)
                return String.Empty;
            bool scheduled = data.Status == ResetRadarStatus.ScheduledToday ||
                data.Status == ResetRadarStatus.ScheduledUpcoming;
            if (scheduled && data.EffectiveAt.HasValue)
            {
                if (now >= data.EffectiveAt.Value &&
                    (!data.EffectiveUntil.HasValue || now < data.EffectiveUntil.Value))
                    return "重置进行中";
                DateTimeOffset localStart = data.EffectiveAt.Value.ToLocalTime();
                DateTime localToday = now.ToLocalTime().Date;
                if (localStart.Date == localToday)
                    return FormatLocalTime(localStart) + "后重置";
                if (localStart.Date == localToday.AddDays(1))
                    return "明日" + FormatLocalTime(localStart) + "重置";
                return localStart.ToString("M/d", CultureInfo.InvariantCulture) + "重置";
            }
            return data.StatusLabel;
        }

        internal static string PanelDetail(ResetRadarData data, DateTimeOffset now)
        {
            if (data.IsRefreshing || data.Status == ResetRadarStatus.Loading)
                return "正在连接公告源…";
            if (data.Status == ResetRadarStatus.Offline)
                return data.Detail + (data.NextCheckAt.HasValue
                    ? " · " + data.NextCheckAt.Value.ToLocalTime().ToString("HH:mm:ss") + " 自动重试"
                    : String.Empty);
            if (data.Status == ResetRadarStatus.NoSignal)
                return "上次检测 " + data.FetchedAt.ToLocalTime().ToString("HH:mm:ss") +
                    " · 今天暂无全局重置公告";
            return BuildPrimaryLine(data, now);
        }

        public static string BuildPrimaryLine(ResetRadarData data, DateTimeOffset now)
        {
            if (data == null)
                return String.Empty;

            if (data.Status == ResetRadarStatus.CompletedToday)
            {
                DateTimeOffset? completedAt = data.EffectiveAt ?? data.AnnouncedAt;
                return completedAt.HasValue
                    ? "今日已重置：" + FormatLocalDateTime(completedAt.Value)
                    : data.Detail;
            }

            bool scheduled = data.Status == ResetRadarStatus.ScheduledToday ||
                data.Status == ResetRadarStatus.ScheduledUpcoming;
            if (!scheduled || !data.EffectiveAt.HasValue)
                return data.Detail;

            DateTimeOffset start = data.EffectiveAt.Value;
            DateTimeOffset? end = data.EffectiveUntil;
            string schedule = "计划重置：" + FormatLocalDateTime(start);
            if (end.HasValue && end.Value > start)
                schedule += "—" + FormatLocalDateTime(end.Value);

            if (now < start)
            {
                string countdown = FormatCountdown(start - now) + "后";
                if (end.HasValue && end.Value > start)
                    countdown += "—" + FormatCountdown(end.Value - now) + "后";
                return schedule + " · " + countdown;
            }

            if (end.HasValue && end.Value > now)
                return schedule + " · 已开始—还剩" + FormatCountdown(end.Value - now);

            return schedule + " · 计划窗口已结束";
        }

        internal static string FormatCountdown(TimeSpan remaining)
        {
            if (remaining < TimeSpan.Zero)
                remaining = TimeSpan.Zero;
            int hours = (int)Math.Floor(remaining.TotalHours);
            return hours.ToString(CultureInfo.InvariantCulture) + "小时" +
                remaining.Minutes.ToString(CultureInfo.InvariantCulture) + "分" +
                remaining.Seconds.ToString(CultureInfo.InvariantCulture) + "秒";
        }

        private static string FormatLocalDateTime(DateTimeOffset value)
        {
            return value.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.GetCultureInfo("zh-CN"));
        }

        private static string FormatLocalTime(DateTimeOffset value)
        {
            return value.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
    }

    internal sealed class ResetRadarNotification
    {
        public string Title;
        public string Body;
        public string SourceUrl;
    }

    internal sealed class ResetRadarService : IDisposable
    {
        public const string FeedUrl = "https://didcodexreset.com/api/status.json";
        public const string SiteUrl = "https://didcodexreset.com/zh.html";

        private const int RefreshMinutes = 10;
        private const int RequestTimeoutMs = 10000;
        internal const int MaxPayloadCharacters = 1048576;
        private readonly object sync = new object();
        private readonly string cachePath;
        private readonly string statePath;
        private ResetRadarData data;
        private readonly Func<bool, string> download;
        private readonly int retryMilliseconds;
        private Timer timer;
        private HttpWebRequest activeRequest;
        private bool disposed;
        private readonly List<string> notifiedPostIds;

        public ResetRadarService()
            : this(AppDataPaths.GetFile("reset-radar-cache.json"), AppDataPaths.GetFile("reset-radar-state.ini"),
                null, 30000)
        {
        }

        internal ResetRadarService(string cachePath, string statePath, Func<bool, string> download, int retryMilliseconds)
        {
            this.cachePath = cachePath;
            this.statePath = statePath;
            this.download = download ?? DownloadPayload;
            this.retryMilliseconds = retryMilliseconds;
            data = LoadCachedData(cachePath);
            notifiedPostIds = LoadNotifiedPostIds(statePath);
        }

        // Only the resident overlay starts the timer. Diagnostics run a single check.
        public void Start()
        {
            lock (sync)
            {
                if (disposed || timer != null) return;
                timer = new Timer(delegate { RequestRefresh(false); }, null, 0, Timeout.Infinite);
                NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            }
        }

        private void OnNetworkAvailabilityChanged(object sender, NetworkAvailabilityEventArgs args)
        {
            if (args.IsAvailable && !Snapshot().NetworkAvailable)
                RequestRefresh(true);
        }

        public ResetRadarData Snapshot()
        {
            lock (sync)
                return data.Clone();
        }

        private bool BeginRefresh(bool force)
        {
            lock (sync)
            {
                if (disposed || data.IsRefreshing)
                    return false;
                if (!force && data.NextCheckAt.HasValue && data.NextCheckAt.Value > DateTimeOffset.Now)
                {
                    // An early or superseded one-shot callback must not lose the next check.
                    if (timer != null)
                        timer.Change(Math.Max(1, (int)(data.NextCheckAt.Value - DateTimeOffset.Now).TotalMilliseconds), Timeout.Infinite);
                    return false;
                }
                data.IsRefreshing = true;
                data.NextCheckAt = null;
                return true;
            }
        }

        public bool RequestRefresh(bool force)
        {
            if (!BeginRefresh(force)) return false;
            if (ThreadPool.QueueUserWorkItem(delegate { RunRefresh(); })) return true;
            CompleteRefresh(ResetRadarParser.WithNetworkFailure(Snapshot(), "无法启动后台检测", DateTimeOffset.Now));
            return false;
        }

        public bool RefreshNow()
        {
            return BeginRefresh(true) && RunRefresh();
        }

        private bool RunRefresh()
        {
            ResetRadarData incoming;
            try
            {
                try { incoming = Fetch(false); }
                catch (Exception ex)
                {
                    if (!(ex is WebException || ex is IOException || ex is InvalidDataException))
                        throw;
                    // A proxy may return HTML with HTTP 200. Verify each route before trusting it.
                    incoming = Fetch(true);
                }
            }
            catch (Exception ex)
            {
                incoming = ResetRadarParser.WithNetworkFailure(Snapshot(), ex.Message, DateTimeOffset.Now);
                if (ex is InvalidDataException)
                {
                    incoming.StatusLabel = "数据异常";
                    incoming.Detail = "公告格式无法验证";
                }
            }
            CompleteRefresh(incoming);
            return incoming.NetworkAvailable;
        }

        private ResetRadarData Fetch(bool direct)
        {
            string payload = download(direct);
            ResetRadarData incoming;
            string error;
            if (!ResetRadarParser.TryParse(payload, DateTimeOffset.Now, out incoming, out error))
                throw new InvalidDataException(error);
            if (incoming.NetworkAvailable)
                SaveTextAtomically(cachePath, payload);
            return incoming;
        }

        private void CompleteRefresh(ResetRadarData incoming)
        {
            lock (sync)
            {
                if (disposed) return;
                data = incoming;
                data.IsRefreshing = false;
                int delay = data.NetworkAvailable ? RefreshMinutes * 60000 : retryMilliseconds;
                data.NextCheckAt = DateTimeOffset.Now.AddMilliseconds(delay);
                if (timer != null) timer.Change(delay, Timeout.Infinite);
            }
        }

        public bool TryCreateNotification(out ResetRadarNotification notification)
        {
            notification = null;
            ResetRadarData current;
            lock (sync)
            {
                current = data.Clone();
                bool relevant = current.Status == ResetRadarStatus.CompletedToday ||
                    current.Status == ResetRadarStatus.ScheduledToday ||
                    current.Status == ResetRadarStatus.ScheduledUpcoming;
                if (!current.NetworkAvailable || current.IsFromCache || !relevant ||
                    String.IsNullOrWhiteSpace(current.EvidencePostId) ||
                    notifiedPostIds.Contains(current.EvidencePostId))
                    return false;

                notifiedPostIds.Add(current.EvidencePostId);
                while (notifiedPostIds.Count > 20)
                    notifiedPostIds.RemoveAt(0);
                SaveNotifiedPostIds(statePath, notifiedPostIds);
            }

            string body;
            if (current.Status == ResetRadarStatus.CompletedToday)
                body = "公开来源已宣布完成 Codex 额度重置。点击查看来源。";
            else if (current.Status == ResetRadarStatus.ScheduledToday)
                body = "公开来源已预告今天重置 Codex 额度。点击查看来源。";
            else
                body = "公开来源发布了新的 Codex 额度重置预告。点击查看来源。";

            notification = new ResetRadarNotification
            {
                Title = "QuotaBar · 重置雷达",
                Body = body,
                SourceUrl = current.SourceUrl
            };
            return true;
        }

        private static ResetRadarData LoadCachedData(string path)
        {
            ResetRadarData initial = new ResetRadarData();
            if (!File.Exists(path))
                return initial;
            try
            {
                string payload = File.ReadAllText(path, Encoding.UTF8);
                ResetRadarData cached;
                string error;
                if (ResetRadarParser.TryParse(payload, DateTimeOffset.Now, out cached, out error))
                {
                    cached.NetworkAvailable = false;
                    cached.IsFromCache = true;
                    cached.Status = ResetRadarStatus.Loading;
                    cached.StatusLabel = "等待检测";
                    return cached;
                }
            }
            catch
            {
            }
            return initial;
        }

        private string DownloadPayload(bool bypassSystemProxy)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(FeedUrl);
            request.Proxy = bypassSystemProxy ? null : WebRequest.GetSystemWebProxy();
            request.KeepAlive = false;
            request.Method = "GET";
            request.Accept = "application/json";
            request.UserAgent = ProductInfo.UserAgent;
            request.Timeout = RequestTimeoutMs;
            request.ReadWriteTimeout = RequestTimeoutMs;
            request.AllowAutoRedirect = false;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.UseDefaultCredentials = false;
            request.Credentials = null;
            request.Headers[HttpRequestHeader.CacheControl] = "no-cache";

            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException("ResetRadarService");
                activeRequest = request;
            }
            try
            {
                // ReadWriteTimeout only bounds individual reads, not a stalled response as a whole.
                using (Timer deadline = new Timer(delegate { request.Abort(); }, null, RequestTimeoutMs, Timeout.Infinite))
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    return ReadResponse(response);
            }
            catch (WebException error)
            {
                if (error.Response != null) error.Response.Close();
                throw;
            }
            finally
            {
                lock (sync) activeRequest = null;
            }
        }

        private static string ReadResponse(HttpWebResponse response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
                throw new WebException("重置雷达返回 HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
            if (response.ContentLength > MaxPayloadCharacters)
                throw new InvalidDataException("重置雷达数据过大");
            using (Stream stream = response.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
            {
                StringBuilder builder = new StringBuilder();
                char[] buffer = new char[4096];
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    builder.Append(buffer, 0, read);
                    if (builder.Length > MaxPayloadCharacters)
                        throw new InvalidDataException("重置雷达数据过大");
                }
                return builder.ToString();
            }
        }

        private static void SaveTextAtomically(string path, string content)
        {
            try
            {
                string temporary = path + ".tmp";
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
            }
            catch
            {
            }
        }

        private static List<string> LoadNotifiedPostIds(string path)
        {
            List<string> result = new List<string>();
            try
            {
                if (!File.Exists(path)) return result;
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string prefix = line.StartsWith("NotifiedPostId=", StringComparison.Ordinal)
                        ? "NotifiedPostId="
                        : (line.StartsWith("LastNotifiedPostId=", StringComparison.Ordinal)
                            ? "LastNotifiedPostId="
                            : String.Empty);
                    if (prefix.Length == 0)
                        continue;
                    string value = line.Substring(prefix.Length).Trim();
                    if (value.Length <= 30 && IsDigits(value) && !result.Contains(value))
                        result.Add(value);
                }
            }
            catch
            {
            }
            while (result.Count > 20)
                result.RemoveAt(0);
            return result;
        }

        private static void SaveNotifiedPostIds(string path, List<string> postIds)
        {
            StringBuilder content = new StringBuilder();
            foreach (string postId in postIds)
                content.Append("NotifiedPostId=").Append(postId).Append(Environment.NewLine);
            SaveTextAtomically(path, content.ToString());
        }

        private static bool IsDigits(string value)
        {
            if (String.IsNullOrEmpty(value)) return false;
            for (int index = 0; index < value.Length; index++)
                if (!Char.IsDigit(value[index])) return false;
            return true;
        }

        public void Dispose()
        {
            HttpWebRequest request;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                request = activeRequest;
                if (timer != null) timer.Dispose();
            }
            if (timer != null) NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            if (request != null) request.Abort();
        }
    }

    internal static class ResetRadarParser
    {
        private static readonly Regex TimestampPattern = new Regex(
            @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$",
            RegexOptions.CultureInvariant);

        public static bool TryParse(string json, DateTimeOffset now, out ResetRadarData result, out string error)
        {
            result = new ResetRadarData();
            error = String.Empty;
            try
            {
                if (String.IsNullOrWhiteSpace(json))
                    throw new InvalidDataException("重置雷达返回空数据");

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = ResetRadarService.MaxPayloadCharacters;
                ResetFeed feed = serializer.Deserialize<ResetFeed>(json);
                ValidateFeed(feed);

                DateTimeOffset generatedAt = ParseTimestamp(feed.generatedAt, "generatedAt");
                DateTimeOffset? lastSuccessful = String.IsNullOrWhiteSpace(feed.lastSuccessfulCheckAt)
                    ? (DateTimeOffset?)null
                    : ParseTimestamp(feed.lastSuccessfulCheckAt, "lastSuccessfulCheckAt");
                DateTimeOffset nowUtc = now.ToUniversalTime();
                DateTimeOffset generatedUtc = generatedAt.ToUniversalTime();
                if (generatedUtc > nowUtc.AddMinutes(10))
                    throw new InvalidDataException("generatedAt 超出允许的时钟偏差");
                if (lastSuccessful.HasValue &&
                    lastSuccessful.Value.ToUniversalTime() > generatedUtc.AddMinutes(10))
                    throw new InvalidDataException("lastSuccessfulCheckAt 晚于数据生成时间");

                List<ParsedResetEvent> events = new List<ParsedResetEvent>();
                foreach (ResetFeedEvent item in feed.events)
                {
                    try
                    {
                        events.Add(ParseEvent(item));
                    }
                    catch (InvalidDataException)
                    {
                        // A newly introduced event shape must not take the whole
                        // verified feed offline while older valid events remain.
                    }
                }
                if (feed.events.Length > 0 && events.Count == 0)
                    throw new InvalidDataException("重置事件均无法验证");

                TimeSpan age = lastSuccessful.HasValue
                    ? nowUtc - lastSuccessful.Value.ToUniversalTime()
                    : TimeSpan.MaxValue;
                bool fresh = feed.monitor.status == "ok" && lastSuccessful.HasValue &&
                    age.TotalMinutes >= -10d && age.TotalHours <= 30d;
                result = BuildResult(events, fresh, lastSuccessful, now);
                if (!fresh && feed.monitor.status == "degraded")
                {
                    result.StatusLabel = "源站异常";
                    result.Detail = "公告源监测暂时异常";
                    result.LastError = "monitor.degraded: " + feed.monitor.errorCode;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                result = new ResetRadarData
                {
                    Status = ResetRadarStatus.Offline,
                    StatusLabel = "雷达离线",
                    Detail = "非官方重置数据无法验证",
                    LastError = ex.Message,
                    FetchedAt = now
                };
                return false;
            }
        }

        public static ResetRadarData WithNetworkFailure(ResetRadarData previous, string error, DateTimeOffset now)
        {
            ResetRadarData failed = previous == null ? new ResetRadarData() : previous.Clone();
            failed.Status = ResetRadarStatus.Offline;
            failed.StatusLabel = "雷达离线";
            failed.Detail = "无法连接公告源";
            failed.NetworkAvailable = false;
            failed.IsFromCache = !String.IsNullOrWhiteSpace(failed.EvidencePostId);
            failed.LastError = String.IsNullOrWhiteSpace(error) ? "网络请求失败" : error;
            failed.FetchedAt = now;
            return failed;
        }

        private static ResetRadarData BuildResult(
            List<ParsedResetEvent> events,
            bool fresh,
            DateTimeOffset? lastSuccessful,
            DateTimeOffset now)
        {
            ResetRadarData result = new ResetRadarData();
            result.FetchedAt = now;
            result.LastSuccessfulCheckAt = lastSuccessful;

            ParsedResetEvent nextToday = FindNextScheduled(events, now, true);
            ParsedResetEvent latestCompletedToday = FindLatestCompletedToday(events, now);
            ParsedResetEvent nextUpcoming = FindNextScheduled(events, now, false);
            ParsedResetEvent evidence = null;

            if (!fresh)
            {
                result.Status = ResetRadarStatus.Offline;
                result.StatusLabel = lastSuccessful.HasValue ? "公告过期" : "源站异常";
                result.Detail = lastSuccessful.HasValue
                    ? "非官方数据已超过 30 小时未更新"
                    : "非官方数据源当前不可用";
                evidence = LatestEvent(events);
            }
            else if (nextToday != null)
            {
                result.Status = ResetRadarStatus.ScheduledToday;
                result.StatusLabel = "今日有预告";
                result.Detail = FormatScheduleDetail(nextToday);
                evidence = nextToday;
            }
            else if (latestCompletedToday != null)
            {
                result.Status = ResetRadarStatus.CompletedToday;
                result.StatusLabel = "今日已重置";
                result.Detail = "已宣布完成额度重置 · " + FormatLocalTime(latestCompletedToday.OccurrenceAt.Value);
                evidence = latestCompletedToday;
            }
            else if (nextUpcoming != null)
            {
                result.Status = ResetRadarStatus.ScheduledUpcoming;
                result.StatusLabel = "重置已预告";
                result.Detail = FormatScheduleDetail(nextUpcoming);
                evidence = nextUpcoming;
            }
            else
            {
                result.Status = ResetRadarStatus.NoSignal;
                result.StatusLabel = "暂无重置信号";
                result.Detail = "今天没有明确的全局重置信号";
                evidence = FindSameDayCommentary(events, now) ?? LatestEvent(events);
            }

            if (evidence != null)
            {
                result.EventKind = evidence.Kind;
                result.EvidencePostId = evidence.PostId;
                result.SourceUrl = evidence.SourceUrl;
                result.AnnouncedAt = evidence.AnnouncedAt;
                result.EffectiveAt = evidence.EffectiveAt;
                result.EffectiveUntil = evidence.EffectiveUntil;
                result.Confidence = evidence.Confidence;
                result.ScopeLabel = FormatScope(evidence);
            }
            result.NetworkAvailable = fresh;
            result.IsFromCache = false;
            result.LastError = fresh ? String.Empty : result.Detail;
            return result;
        }

        private static void ValidateFeed(ResetFeed feed)
        {
            if (feed == null) throw new InvalidDataException("无法解析重置雷达数据");
            if (feed.schemaVersion != 1) throw new InvalidDataException("不支持的重置雷达数据版本");
            ParseTimestamp(feed.generatedAt, "generatedAt");
            if (!String.IsNullOrWhiteSpace(feed.lastSuccessfulCheckAt))
                ParseTimestamp(feed.lastSuccessfulCheckAt, "lastSuccessfulCheckAt");
            if (feed.monitor == null) throw new InvalidDataException("缺少 monitor");
            if (feed.monitor.status == "ok")
            {
                if (!String.IsNullOrEmpty(feed.monitor.errorCode))
                    throw new InvalidDataException("正常监测状态不能包含错误码");
            }
            else if (feed.monitor.status == "degraded")
            {
                string[] accepted = { "configuration_error", "request_failed", "invalid_response", "uncited_source" };
                if (Array.IndexOf(accepted, feed.monitor.errorCode) < 0)
                    throw new InvalidDataException("监测器错误码无效");
            }
            else
            {
                throw new InvalidDataException("监测器状态无效");
            }
            if (feed.events == null) throw new InvalidDataException("缺少 events");
            if (feed.events.Length > 50) throw new InvalidDataException("重置事件数量过多");
        }

        private static ParsedResetEvent ParseEvent(ResetFeedEvent item)
        {
            if (item == null) throw new InvalidDataException("重置事件为空");
            string normalizedKind = NormalizeEventKind(item);
            string[] kinds = { "reset_completed", "reset_scheduled", "banked_reset", "limit_increase", "uncertain" };
            if (Array.IndexOf(kinds, normalizedKind) < 0) throw new InvalidDataException("重置事件类型无效");
            if (Double.IsNaN(item.confidence) || Double.IsInfinity(item.confidence) || item.confidence < 0d || item.confidence > 1d)
                throw new InvalidDataException("重置事件置信度无效");
            if (String.IsNullOrWhiteSpace(item.text)) throw new InvalidDataException("重置事件缺少原帖文本");
            if (!RationaleMatches(normalizedKind, item.rationale)) throw new InvalidDataException("重置事件解释与类型不匹配");
            if (item.scope == null || item.scope.plans == null || item.scope.windows == null)
                throw new InvalidDataException("重置事件缺少适用范围");
            bool operatorConfirmed = IsOperatorConfirmed(normalizedKind, item.rationale);
            if (item.source == null && !operatorConfirmed)
                throw new InvalidDataException("重置事件缺少来源");
            if (operatorConfirmed && item.source != null && item.source.origin == "operator")
                ValidateOperatorSource(item.source);
            else if (item.source != null)
                ValidateSource(item.source);

            DateTimeOffset announcedAt = ParseTimestamp(item.announcedAt, "announcedAt");
            DateTimeOffset? effectiveAt = String.IsNullOrWhiteSpace(item.effectiveAt)
                ? (DateTimeOffset?)null
                : ParseTimestamp(item.effectiveAt, "effectiveAt");
            if (normalizedKind == "reset_scheduled" && !effectiveAt.HasValue)
                throw new InvalidDataException("重置预告缺少生效时间");
            if ((normalizedKind == "banked_reset" || normalizedKind == "limit_increase" || normalizedKind == "uncertain") && effectiveAt.HasValue)
                throw new InvalidDataException("该重置事件不能包含生效时间");

            ParsedResetEvent parsed = new ParsedResetEvent
            {
                Kind = normalizedKind,
                AnnouncedAt = announcedAt,
                EffectiveAt = effectiveAt,
                OccurrenceAt = normalizedKind == "reset_completed" ? (effectiveAt ?? announcedAt) : (DateTimeOffset?)null,
                PostId = item.source == null ? String.Empty : item.source.postId,
                SourceUrl = item.source == null ? String.Empty :
                    (item.source.origin == "operator" ? ResetRadarService.SiteUrl : item.source.url),
                Confidence = item.confidence,
                Plans = item.scope.plans,
                Windows = item.scope.windows
            };
            if (normalizedKind == "reset_scheduled")
                ResolveScheduleWindow(parsed);
            return parsed;
        }

        private static string NormalizeEventKind(ResetFeedEvent item)
        {
            if (String.IsNullOrWhiteSpace(item.resetType))
                return item.kind;

            // The feed now represents a banked/reset-credit announcement as
            // kind=reset_completed with resetType=banked. Keep it out of the
            // actual-completed path so it cannot trigger a false reset alert.
            if (item.resetType == "banked" &&
                (item.kind == "reset_completed" || item.kind == "banked_reset"))
                return "banked_reset";
            if (item.resetType == "global" &&
                (item.kind == "reset_completed" || item.kind == "reset_scheduled"))
                return item.kind;

            throw new InvalidDataException("重置事件 resetType 与类型不匹配");
        }

        private static void ValidateSource(ResetFeedSource source)
        {
            if (source.handle != "thsottiaux") throw new InvalidDataException("重置事件来源账号无效");
            if (String.IsNullOrEmpty(source.postId) || source.postId.Length > 30 || !AllDigits(source.postId))
                throw new InvalidDataException("重置事件来源编号无效");
            Uri url;
            if (!Uri.TryCreate(source.url, UriKind.Absolute, out url) ||
                url.Scheme != Uri.UriSchemeHttps ||
                !String.Equals(url.Host, "x.com", StringComparison.OrdinalIgnoreCase) ||
                !String.IsNullOrEmpty(url.Query) || !String.IsNullOrEmpty(url.Fragment) ||
                url.AbsolutePath != "/thsottiaux/status/" + source.postId)
                throw new InvalidDataException("重置事件来源链接无效");
        }

        private static void ValidateOperatorSource(ResetFeedSource source)
        {
            if (source.origin != "operator") throw new InvalidDataException("重置事件来源类型无效");
            if (String.IsNullOrEmpty(source.postId) || source.postId.Length > 64 ||
                !source.postId.StartsWith("op_", StringComparison.Ordinal) ||
                !IsSafeIdentifier(source.postId.Substring(3)))
                throw new InvalidDataException("重置事件来源编号无效");
        }

        private static bool RationaleMatches(string kind, string rationale)
        {
            if (kind == "reset_completed") return rationale == "Explicit Codex quota reset announcement." ||
                rationale == "Operator-confirmed Codex quota reset without an X announcement.";
            if (kind == "reset_scheduled") return rationale == "Explicit Codex quota reset schedule." ||
                rationale == "High-probability Codex quota reset preview inferred from context." ||
                rationale == "Operator-confirmed Codex quota reset schedule without an X announcement.";
            if (kind == "banked_reset") return rationale == "Banked reset announcement; not a completed reset." ||
                rationale == "Explicit Codex reset-bank credit announcement.";
            if (kind == "limit_increase") return rationale == "Quota limit increase announcement; not a reset.";
            return rationale == "Not a clear reset signal." ||
                rationale == "Relevant announcement could not be classified safely.";
        }

        private static bool IsOperatorConfirmed(string kind, string rationale)
        {
            return (kind == "reset_completed" &&
                    rationale == "Operator-confirmed Codex quota reset without an X announcement.") ||
                (kind == "reset_scheduled" &&
                    rationale == "Operator-confirmed Codex quota reset schedule without an X announcement.");
        }

        private static DateTimeOffset ParseTimestamp(string value, string field)
        {
            DateTimeOffset parsed;
            if (String.IsNullOrWhiteSpace(value) || !TimestampPattern.IsMatch(value) ||
                !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed))
                throw new InvalidDataException(field + " 必须是带时区的 RFC3339 时间");
            return parsed;
        }

        private static void ResolveScheduleWindow(ParsedResetEvent item)
        {
            DateTimeOffset start = item.EffectiveAt.Value;
            TimeZoneInfo pacific;
            try { pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time"); }
            catch { pacific = TimeZoneInfo.CreateCustomTimeZone("PacificFallback", TimeSpan.FromHours(-8), "Pacific", "Pacific"); }
            DateTimeOffset pacificTime = TimeZoneInfo.ConvertTime(start, pacific);
            bool dateOnly = pacificTime.Hour == 0 && pacificTime.Minute == 0 && pacificTime.Second == 0;
            if (dateOnly)
            {
                DateTime nextLocalMidnight = DateTime.SpecifyKind(pacificTime.Date.AddDays(1), DateTimeKind.Unspecified);
                TimeSpan nextOffset = pacific.GetUtcOffset(nextLocalMidnight);
                item.EffectiveUntil = new DateTimeOffset(nextLocalMidnight, nextOffset).ToUniversalTime().AddMinutes(-1);
            }
            else
            {
                item.EffectiveUntil = start;
            }
            item.IsDateRange = dateOnly;
        }

        private static ParsedResetEvent FindLatestCompletedToday(List<ParsedResetEvent> events, DateTimeOffset now)
        {
            ParsedResetEvent best = null;
            foreach (ParsedResetEvent item in events)
            {
                if (item.Kind != "reset_completed" || !item.OccurrenceAt.HasValue || item.OccurrenceAt.Value > now)
                    continue;
                if (!SameLocalDay(item.OccurrenceAt.Value, now))
                    continue;
                if (best == null || item.AnnouncedAt > best.AnnouncedAt)
                    best = item;
            }
            return best;
        }

        private static ParsedResetEvent FindNextScheduled(List<ParsedResetEvent> events, DateTimeOffset now, bool todayOnly)
        {
            ParsedResetEvent best = null;
            foreach (ParsedResetEvent item in events)
            {
                if (item.Kind != "reset_scheduled" || !item.EffectiveAt.HasValue || !item.EffectiveUntil.HasValue)
                    continue;
                if (item.EffectiveUntil.Value <= now)
                    continue;
                if (ScheduleHasCompleted(item, events, now))
                    continue;
                if (todayOnly && !IntersectsLocalDay(item.EffectiveAt.Value, item.EffectiveUntil.Value, now))
                    continue;
                if (best == null || item.EffectiveAt.Value < best.EffectiveAt.Value)
                    best = item;
            }
            return best;
        }

        private static bool ScheduleHasCompleted(
            ParsedResetEvent schedule,
            List<ParsedResetEvent> events,
            DateTimeOffset now)
        {
            foreach (ParsedResetEvent item in events)
            {
                if (item.Kind != "reset_completed" || !item.OccurrenceAt.HasValue)
                    continue;
                DateTimeOffset occurrence = item.OccurrenceAt.Value;
                if (occurrence <= now && occurrence >= schedule.EffectiveAt.Value &&
                    occurrence <= schedule.EffectiveUntil.Value)
                    return true;
            }
            return false;
        }

        private static ParsedResetEvent FindSameDayCommentary(List<ParsedResetEvent> events, DateTimeOffset now)
        {
            ParsedResetEvent best = null;
            foreach (ParsedResetEvent item in events)
            {
                bool commentary = item.Kind == "uncertain" || item.Kind == "banked_reset" || item.Kind == "limit_increase";
                if (!commentary || !SameLocalDay(item.AnnouncedAt, now))
                    continue;
                if (best == null || item.AnnouncedAt > best.AnnouncedAt)
                    best = item;
            }
            return best;
        }

        private static ParsedResetEvent LatestEvent(List<ParsedResetEvent> events)
        {
            ParsedResetEvent best = null;
            foreach (ParsedResetEvent item in events)
                if (best == null || item.AnnouncedAt > best.AnnouncedAt) best = item;
            return best;
        }

        private static bool SameLocalDay(DateTimeOffset value, DateTimeOffset now)
        {
            return value.ToLocalTime().Date == now.ToLocalTime().Date;
        }

        private static bool IntersectsLocalDay(DateTimeOffset start, DateTimeOffset end, DateTimeOffset now)
        {
            DateTime localDayStart = now.ToLocalTime().Date;
            DateTime localDayEnd = localDayStart.AddDays(1);
            DateTime localStart = start.ToLocalTime().DateTime;
            DateTime localEnd = end.ToLocalTime().DateTime;
            return localEnd >= localDayStart && localStart < localDayEnd;
        }

        private static string FormatScheduleDetail(ParsedResetEvent item)
        {
            if (item.IsDateRange)
                return "已预告重置 · 预计 " + FormatLocalDateTime(item.EffectiveAt.Value) + "—" +
                    FormatLocalDateTime(item.EffectiveUntil.Value) + "（本地时间）";
            return "已预告重置 · 预计 " + FormatLocalDateTime(item.EffectiveAt.Value) + "（本地时间）";
        }

        private static string FormatLocalDateTime(DateTimeOffset value)
        {
            return value.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.GetCultureInfo("zh-CN"));
        }

        private static string FormatLocalTime(DateTimeOffset value)
        {
            return value.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.GetCultureInfo("zh-CN"));
        }

        private static string FormatScope(ParsedResetEvent item)
        {
            List<string> parts = new List<string>();
            if (Array.IndexOf(item.Plans, "all") >= 0) parts.Add("全部计划");
            else
            {
                if (Array.IndexOf(item.Plans, "plus") >= 0) parts.Add("Plus");
                if (Array.IndexOf(item.Plans, "pro") >= 0) parts.Add("Pro");
                if (Array.IndexOf(item.Plans, "team") >= 0) parts.Add("Team");
                if (Array.IndexOf(item.Plans, "business") >= 0) parts.Add("Business");
                if (Array.IndexOf(item.Plans, "enterprise") >= 0) parts.Add("Enterprise");
            }
            if (Array.IndexOf(item.Windows, "weekly") >= 0) parts.Add("周额度");
            if (Array.IndexOf(item.Windows, "five_hour") >= 0) parts.Add("5 小时额度");
            return String.Join(" · ", parts.ToArray());
        }

        private static bool AllDigits(string value)
        {
            for (int index = 0; index < value.Length; index++)
                if (!Char.IsDigit(value[index])) return false;
            return true;
        }

        private static bool IsSafeIdentifier(string value)
        {
            if (String.IsNullOrEmpty(value)) return false;
            for (int index = 0; index < value.Length; index++)
            {
                char ch = value[index];
                if (!(Char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')) return false;
            }
            return true;
        }

        private sealed class ParsedResetEvent
        {
            public string Kind;
            public DateTimeOffset AnnouncedAt;
            public DateTimeOffset? EffectiveAt;
            public DateTimeOffset? EffectiveUntil;
            public DateTimeOffset? OccurrenceAt;
            public bool IsDateRange;
            public string PostId;
            public string SourceUrl;
            public double Confidence;
            public string[] Plans;
            public string[] Windows;
        }

        private sealed class ResetFeed
        {
            public int schemaVersion { get; set; }
            public string generatedAt { get; set; }
            public string lastSuccessfulCheckAt { get; set; }
            public ResetFeedMonitor monitor { get; set; }
            public ResetFeedEvent[] events { get; set; }
        }

        private sealed class ResetFeedMonitor
        {
            public string status { get; set; }
            public string errorCode { get; set; }
        }

        private sealed class ResetFeedEvent
        {
            public string kind { get; set; }
            public string resetType { get; set; }
            public string announcedAt { get; set; }
            public string effectiveAt { get; set; }
            public ResetFeedScope scope { get; set; }
            public ResetFeedSource source { get; set; }
            public double confidence { get; set; }
            public string rationale { get; set; }
            public string text { get; set; }
        }

        private sealed class ResetFeedScope
        {
            public string[] plans { get; set; }
            public string[] windows { get; set; }
        }

        private sealed class ResetFeedSource
        {
            public string origin { get; set; }
            public string handle { get; set; }
            public string postId { get; set; }
            public string url { get; set; }
        }
    }
}
