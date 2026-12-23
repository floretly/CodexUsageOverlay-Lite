using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace QuotaBar
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            AppDataPaths.MigrateLegacyFiles();
            bool snapshot = Array.IndexOf(args, "--snapshot") >= 0;
            bool radarSnapshot = Array.IndexOf(args, "--reset-radar-snapshot") >= 0;
            bool settingsOnly = Array.IndexOf(args, "--settings") >= 0;
            string previewOutput = null;
            const string previewPrefix = "--export-theme-previews=";
            foreach (string argument in args)
            {
                if (argument.StartsWith(previewPrefix, StringComparison.OrdinalIgnoreCase))
                    previewOutput = argument.Substring(previewPrefix.Length).Trim('"');
            }
            if (snapshot || radarSnapshot)
                AttachDiagnosticConsole();

            if (radarSnapshot)
            {
                using (ResetRadarService radarService = new ResetRadarService())
                {
                    bool refreshed = radarService.RefreshNow();
                    ResetRadarData radar = radarService.Snapshot();
                    string[] report = new[]
                    {
                        "RadarStatus=" + radar.Status.ToString(),
                        "RadarLabel=" + radar.StatusLabel,
                        "RadarDetail=" + radar.Detail,
                        "RadarScope=" + radar.ScopeLabel,
                        "RadarEventKind=" + radar.EventKind,
                        "RadarPostId=" + radar.EvidencePostId,
                        "RadarSourceUrl=" + radar.SourceUrl,
                        "RadarConfidence=" + (radar.Confidence.HasValue ? radar.Confidence.Value.ToString("0.####", CultureInfo.InvariantCulture) : String.Empty),
                        "RadarNetworkAvailable=" + radar.NetworkAvailable.ToString(CultureInfo.InvariantCulture),
                        "RadarCheckedAt=" + radar.FetchedAt.ToString("o", CultureInfo.InvariantCulture),
                        "RadarSourceCheckedAt=" + (radar.LastSuccessfulCheckAt.HasValue
                            ? radar.LastSuccessfulCheckAt.Value.ToString("o", CultureInfo.InvariantCulture) : String.Empty),
                        "RadarFromCache=" + radar.IsFromCache.ToString(CultureInfo.InvariantCulture),
                        "RadarLastError=" + radar.LastError
                    };
                    foreach (string line in report) Console.WriteLine(line);
                    File.WriteAllLines(AppDataPaths.GetFile("reset-radar-snapshot.txt"), report, new UTF8Encoding(false));
                    return refreshed ? 0 : 1;
                }
            }

            OverlaySettings settings = String.IsNullOrWhiteSpace(previewOutput)
                ? OverlaySettingsStore.Load() : new OverlaySettings();
            using (UsageService service = new UsageService())
            {
                if (!String.IsNullOrWhiteSpace(previewOutput))
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (OverlayForm form = new OverlayForm(service, settings))
                        form.ExportThemePreviews(previewOutput);
                    return 0;
                }

                if (settingsOnly)
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (SettingsForm form = new SettingsForm(settings))
                    {
                        if (form.ShowDialog() == DialogResult.OK)
                            OverlaySettingsStore.Save(form.SelectedSettings);
                    }
                    return 0;
                }

                if (snapshot)
                {
                    IntPtr window = CodexWindow.Find();
                    bool refreshed = service.RefreshNow();
                    UsageData data = service.Snapshot();
                    string[] report = new[]
                    {
                        String.Format(CultureInfo.InvariantCulture, "CodexWindow={0}", window != IntPtr.Zero ? "found" : "not-found"),
                        "DataSource=" + data.Source,
                        "Error=" + (String.IsNullOrWhiteSpace(data.LastError) ? "none" : "present")
                    };
                    foreach (string line in report) Console.WriteLine(line);
                    File.WriteAllLines(AppDataPaths.GetFile("snapshot.txt"), report, new UTF8Encoding(false));
                    return refreshed ? 0 : 1;
                }

                bool created;
                // Share the original mutex so a running legacy copy cannot draw a second bar.
                using (Mutex mutex = new Mutex(true, "Local\\CodexUsageOverlay-7E2EBB20", out created))
                {
                    if (!created)
                        return 0;

                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new OverlayForm(service, settings));
                }
            }
            return 0;
        }

        private static void AttachDiagnosticConsole()
        {
            NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
            try
            {
                Stream output = Console.OpenStandardOutput();
                Console.SetOut(new StreamWriter(output, new UTF8Encoding(false)) { AutoFlush = true });
            }
            catch
            {
                // The report is also written to the private app-data directory.
            }
        }
    }

    internal sealed class UsageRefreshState
    {
        public bool IsRefreshing;
        public DateTime LastAttemptStartedUtc = DateTime.MinValue;
        public DateTime LastAttemptCompletedUtc = DateTime.MinValue;
        public bool LastAttemptSucceeded;
        public int ConsecutiveFailures;
        public string LastError = String.Empty;
    }

    internal sealed class UsageService : IDisposable
    {
        private readonly object sync = new object();
        private readonly string cachePath;
        private readonly IUsageReader appServer;
        private UsageData data;
        private DateTime lastRefreshUtc = DateTime.MinValue;
        private DateTime lastCompletedRefreshUtc = DateTime.MinValue;
        private bool lastRefreshSucceeded;
        private int consecutiveFailures;
        private bool refreshRunning;
        private bool retryRequested;

        public UsageService()
            : this(new CodexAppServerClient(), AppDataPaths.GetFile("usage-cache.ini"))
        {
        }

        internal UsageService(IUsageReader appServer, string cachePath)
        {
            if (appServer == null)
                throw new ArgumentNullException("appServer");
            if (String.IsNullOrWhiteSpace(cachePath))
                throw new ArgumentException("Cache path is required.", "cachePath");
            this.appServer = appServer;
            this.cachePath = cachePath;
            data = CacheStore.Load(cachePath);
        }

        public UsageData Snapshot()
        {
            lock (sync)
                return data.Clone();
        }

        public UsageRefreshState RefreshState()
        {
            lock (sync)
            {
                return new UsageRefreshState
                {
                    IsRefreshing = refreshRunning,
                    LastAttemptStartedUtc = lastRefreshUtc,
                    LastAttemptCompletedUtc = lastCompletedRefreshUtc,
                    LastAttemptSucceeded = lastRefreshSucceeded,
                    ConsecutiveFailures = consecutiveFailures,
                    LastError = data.LastError ?? String.Empty
                };
            }
        }

        public bool RequestRefresh(int refreshSeconds, bool force)
        {
            refreshSeconds = Math.Max(5, Math.Min(3600, refreshSeconds));
            lock (sync)
            {
                if (refreshRunning)
                {
                    // A click during an automatic read opts that read into one retry.
                    retryRequested |= force;
                    return false;
                }
                DateTime now = DateTime.UtcNow;
                if (!force && now >= lastRefreshUtc && (now - lastRefreshUtc).TotalSeconds < refreshSeconds)
                    return false;
                refreshRunning = true;
                retryRequested = force;
                lastRefreshUtc = now;
            }
            if (ThreadPool.QueueUserWorkItem(delegate { RunRefresh(); }))
                return true;
            return FinishRefresh(false, "无法启动额度刷新");
        }

        public bool RefreshNow()
        {
            lock (sync)
            {
                if (refreshRunning)
                    return false;
                refreshRunning = true;
                retryRequested = true;
                lastRefreshUtc = DateTime.UtcNow;
            }
            return RunRefresh();
        }

        private bool RunRefresh()
        {
            try
            {
                if (TryRefreshOnce())
                    return FinishRefresh(true, null);

                appServer.ResetConnection();
                lock (sync)
                {
                    if (!retryRequested)
                        return FinishRefresh(false, appServer.LastError);
                }
                bool recovered = TryRefreshOnce();
                if (!recovered)
                    appServer.ResetConnection();
                return FinishRefresh(recovered, appServer.LastError);
            }
            catch (Exception exception)
            {
                return FinishRefresh(false, exception.Message);
            }
        }

        private bool FinishRefresh(bool succeeded, string error)
        {
            lock (sync)
            {
                refreshRunning = false;
                lastCompletedRefreshUtc = DateTime.UtcNow;
                lastRefreshSucceeded = succeeded;
                consecutiveFailures = succeeded ? 0 : consecutiveFailures + 1;
                data.LastError = succeeded ? String.Empty : error ?? String.Empty;
            }
            return succeeded;
        }

        private bool TryRefreshOnce()
        {
            UsageData current;
            if (!appServer.TryReadUsage(out current))
                return false;
            current.LastError = String.Empty;
            Merge(current);
            return true;
        }

        private void Merge(UsageData incoming)
        {
            lock (sync)
            {
                bool changed = UsageDataMerger.MergeInto(data, incoming);
                if (changed)
                {
                    data.UpdatedUtc = DateTime.UtcNow;
                    CacheStore.Save(cachePath, data);
                }
            }
        }

        public void Dispose()
        {
            appServer.Dispose();
        }
    }

    internal sealed class OverlayForm : Form
    {
        private readonly UsageService service;
        private readonly ResetRadarService resetRadarService;
        private readonly System.Windows.Forms.Timer timer;
        private OverlaySettings settings;
        private IntPtr codexWindow = IntPtr.Zero;
        private string displayText = "QuotaBar 正在读取额度";
        private UsageData displayUsage = new UsageData();
        private string lastRenderedText = String.Empty;
        private Rectangle lastRenderedBounds = Rectangle.Empty;
        private bool settingsExpanded;
        private bool gearHovered;
        private bool gearPressed;
        private bool radarHovered;
        private bool headerRefreshHovered;
        private readonly ToolTip refreshTip = new ToolTip { ShowAlways = true };
        private OverlaySettings draftSettings;
        private readonly string[] fontOptions;
        private readonly NotifyIcon resetNotifyIcon;
        private readonly GitHubReleaseUpdateService releaseUpdateService;
        private readonly NotifyIcon releaseUpdateNotifyIcon;
        private readonly ResetRadarBannerForm resetRadarBanner;
        private ResetRadarData resetRadar = new ResetRadarData();
        private string lastRadarRevision = String.Empty;
        private string lastRadarClockRevision = String.Empty;
        private string notificationSourceUrl = String.Empty;
        private string availableVersion = String.Empty;
        private string updateButtonText = "检查更新";
        private DateTime? manualUpdateCheckUtc;
        private DateTime updateFeedbackUntilUtc;
        private string lastReleaseUpdateRevision = String.Empty;
        private DateTimeOffset? resetRadarDisplayNow;
        private float dpiScale = 1f;
        private bool radarBannerDismissed;
        private bool usageRefreshRequested;
        private DateTime usageRefreshTrackedAttemptUtc;
        private string usageRefreshFeedback = String.Empty;
        private DateTime usageRefreshFeedbackUntilUtc;
        private string settingsRevision;
        private bool rightDownStartedInMainUsage;
        private Rectangle renderedMainUsageBounds = Rectangle.Empty;
        private Rectangle renderedResetRadarBounds = Rectangle.Empty;
        private Rectangle HeaderRefreshBounds { get; set; }
        private Rectangle renderedGearBounds = Rectangle.Empty;
        private int measuredHeaderContentWidth;

        private const int HeaderHeight = 30;
        private readonly HeaderTextAlignment headerText = new HeaderTextAlignment(HeaderHeight);
        private const int ExpandedHeight = 238;
        private const int BaseOverlayWidth = 720;
        private const int HeaderHorizontalMargin = 12;
        private const int HeaderRightOffset = 26;

        public OverlayForm(UsageService service, OverlaySettings settings)
        {
            this.service = service;
            this.settings = settings;
            settingsRevision = OverlaySettingsStore.GetRevision();
            fontOptions = BuildFontOptions(settings.FontName);
            resetRadarService = new ResetRadarService();
            resetRadar = resetRadarService.Snapshot();
            resetNotifyIcon = new NotifyIcon();
            resetNotifyIcon.Icon = SystemIcons.Information;
            resetNotifyIcon.Text = "QuotaBar · 重置雷达";
            resetNotifyIcon.BalloonTipClicked += delegate { OpenExternalUrl(notificationSourceUrl); };
            resetNotifyIcon.DoubleClick += delegate { OpenRadarSource(); };
            releaseUpdateService = new GitHubReleaseUpdateService();
            releaseUpdateNotifyIcon = new NotifyIcon();
            releaseUpdateNotifyIcon.Icon = SystemIcons.Information;
            releaseUpdateNotifyIcon.Text = "QuotaBar 更新";
            releaseUpdateNotifyIcon.BalloonTipClicked += delegate { OpenReleaseUpdate(); };
            releaseUpdateNotifyIcon.DoubleClick += delegate { OpenReleaseUpdate(); };
            resetRadarBanner = new ResetRadarBannerForm(OpenRadarPage, DismissRadarBanner);
            ApplyNotificationVisibility();
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Width = BaseOverlayWidth;
            Height = 30;

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 250;
            timer.Tick += OnTick;
            timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                refreshTip.Dispose();
                resetRadarService.Dispose();
                releaseUpdateService.Dispose();
                resetRadarBanner.Dispose();
                resetNotifyIcon.Visible = false;
                resetNotifyIcon.Dispose();
                releaseUpdateNotifyIcon.Visible = false;
                releaseUpdateNotifyIcon.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE |
                    NativeMethods.WS_EX_LAYERED;
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            resetRadarService.Start();
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOWNOACTIVATE);
        }

        private void OnTick(object sender, EventArgs e)
        {
            ReloadSettingsIfChanged();
            CheckForReleaseUpdate();
            ResetRadarData latestRadar = resetRadarService.Snapshot();
            bool radarChanged = !String.Equals(latestRadar.RevisionKey, lastRadarRevision, StringComparison.Ordinal);
            if (radarChanged)
            {
                resetRadar = latestRadar;
                lastRadarRevision = latestRadar.RevisionKey;
            }
            if (settings.ResetNotificationsEnabled)
            {
                ResetRadarNotification notification;
                if (resetRadarService.TryCreateNotification(out notification))
                    ShowResetNotification(notification);
            }

            // Keep the local usage cache fresh even while the overlay is hidden.
            // Visibility follows the focused Codex window, but synchronization
            // must not stop just because another application has focus.
            UpdateUsageRefreshFeedback();
            service.RequestRefresh(settings.RefreshSeconds, false);

            IntPtr foregroundWindow = NativeMethods.GetForegroundWindow();
            if (CodexWindow.IsCandidate(foregroundWindow))
            {
                // Codex can expose more than one visible ChatGPT window. Follow the
                // one that is actually focused instead of keeping the first window
                // returned by EnumWindows, which may make the overlay disappear.
                codexWindow = foregroundWindow;
            }
            else if (codexWindow == IntPtr.Zero || !NativeMethods.IsWindow(codexWindow))
            {
                codexWindow = CodexWindow.Find();
            }

            if (codexWindow == IntPtr.Zero || NativeMethods.IsIconic(codexWindow) ||
                !NativeMethods.IsWindowVisible(codexWindow) ||
                (!settingsExpanded && NativeMethods.GetForegroundWindow() != codexWindow))
            {
                resetRadarBanner.HideBanner();
                Hide();
                return;
            }

            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(codexWindow, out rect))
            {
                resetRadarBanner.HideBanner();
                Hide();
                return;
            }

            NativeMethods.RECT visibleRect;
            if (NativeMethods.TryGetVisibleWindowRect(codexWindow, out visibleRect))
                rect = visibleRect;

            int windowWidth = rect.Right - rect.Left;
            float newDpiScale = NativeMethods.GetWindowDpiScale(codexWindow);
            bool dpiChanged = Math.Abs(newDpiScale - dpiScale) > 0.01f;
            dpiScale = newDpiScale;
            OverlaySettings layoutSettings = settingsExpanded && draftSettings != null ? draftSettings : settings;
            int minimumWidth = OverlaySettings.ScaleHorizontalLayout(240, layoutSettings.FontSize);
            int windowMargin = OverlaySettings.ScaleHorizontalLayout(32, layoutSettings.FontSize);
            int preferredWidth = OverlaySettings.ScaleHorizontalLayout(BaseOverlayWidth, layoutSettings.FontSize);
            if (measuredHeaderContentWidth > 0)
            {
                preferredWidth = Math.Max(preferredWidth,
                    measuredHeaderContentWidth + ScaleHeaderSpacing(HeaderHorizontalMargin * 2));
            }
            int availableWidth = Math.Max(ScalePixels(minimumWidth), windowWidth - ScalePixels(windowMargin));
            int overlayWidth = Math.Min(ScalePixels(preferredWidth), availableWidth);
            int overlayLeft = OverlayInteraction.GetCenteredOverlayLeft(rect.Left, windowWidth, overlayWidth);
            int titleBarHeight = ScalePixels(36);
            int overlayHeight = ScalePixels(settingsExpanded ? ExpandedHeight : HeaderHeight);
            Screen targetScreen = Screen.FromHandle(codexWindow);
            int visibleTitleBarTop = Math.Max(rect.Top, targetScreen.Bounds.Top);
            int overlayTop = visibleTitleBarTop + (titleBarHeight - ScalePixels(HeaderHeight)) / 2;
            bool radarEventDismissed = !String.IsNullOrWhiteSpace(resetRadar.EvidencePostId) &&
                String.Equals(settings.DismissedRadarEventId, resetRadar.EvidencePostId, StringComparison.Ordinal);
            bool showRadarBanner = !settingsExpanded && !radarBannerDismissed && !radarEventDismissed &&
                ResetRadarBannerForm.ShouldShow(resetRadar);
            int radarBannerHeight = ScalePixels(ResetRadarBannerForm.LogicalHeight);
            int radarBannerGap = ScalePixels(ResetRadarBannerForm.LogicalGap);
            int radarBannerWidth = Math.Min(overlayWidth, ScalePixels(ResetRadarBannerForm.LogicalWidth));
            int radarBannerLeft = overlayLeft + (overlayWidth - radarBannerWidth) / 2;
            int radarBannerTop = overlayTop - radarBannerHeight - radarBannerGap;
            Rectangle desiredBounds = new Rectangle(overlayLeft, overlayTop, overlayWidth, overlayHeight);
            bool boundsChanged = desiredBounds != lastRenderedBounds;
            if (boundsChanged)
            {
                SetBounds(desiredBounds.X, desiredBounds.Y, desiredBounds.Width, desiredBounds.Height, BoundsSpecified.All);
                lastRenderedBounds = desiredBounds;
            }

            bool becameVisible = !Visible;
            if (!Visible)
            {
                Show();
                NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOWNOACTIVATE);
            }
            if (showRadarBanner)
            {
                Rectangle bannerBounds = new Rectangle(
                    radarBannerLeft,
                    radarBannerTop,
                    radarBannerWidth,
                    radarBannerHeight);
                resetRadarBanner.UpdateBanner(resetRadar, settings, bannerBounds, dpiScale);
            }
            else
            {
                resetRadarBanner.HideBanner();
            }

            UsageData usage = service.Snapshot();
            displayUsage = usage.Clone();
            displayText = BuildDisplayText(usage, Int32.MaxValue);
            bool scheduledRadar = resetRadar.Status == ResetRadarStatus.ScheduledToday ||
                resetRadar.Status == ResetRadarStatus.ScheduledUpcoming;
            string radarClockRevision = scheduledRadar && resetRadar.EffectiveAt.HasValue
                ? DateTimeOffset.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
                : String.Empty;
            bool radarClockChanged = !String.Equals(
                radarClockRevision,
                lastRadarClockRevision,
                StringComparison.Ordinal);
            if (becameVisible || boundsChanged || dpiChanged || radarChanged || usageRefreshRequested ||
                radarClockChanged || !String.Equals(displayText, lastRenderedText, StringComparison.Ordinal))
            {
                RenderLayered();
                lastRenderedText = displayText;
                lastRadarClockRevision = radarClockRevision;
            }
        }

        internal static string BuildDisplayText(UsageData usage, int availableTextWidth)
        {
            bool hasQuotaData = usage.RateLimitStatus != "待刷新";
            string tokensText = !String.IsNullOrWhiteSpace(usage.ProfileTokensText)
                ? usage.ProfileTokensText
                : "待刷新";

            System.Collections.Generic.List<string> sections = new System.Collections.Generic.List<string>();
            if (usage.ShowShortQuota)
                sections.Add(BuildShortQuotaText(usage, hasQuotaData));
            sections.Add(BuildWeeklyQuotaText(usage, hasQuotaData));
            if ((availableTextWidth >= 500 || availableTextWidth < 390) &&
                IsAbnormalRateLimitStatus(usage.RateLimitStatus))
                sections.Add(usage.RateLimitStatus);
            if (usage.AvailableResetCredits.HasValue)
                sections.Add("重置券 " + usage.AvailableResetCredits.Value.ToString(CultureInfo.InvariantCulture));
            sections.Add(tokensText + " Token");
            return String.Join("   ", sections.ToArray());
        }

        private static string BuildWeeklyQuotaText(UsageData usage, bool hasQuotaData)
        {
            string result = "本周 " + FormatRemaining(usage.WeeklyRemaining, hasQuotaData);
            if (HasResetText(usage.WeeklyResetText))
                result += " · " + FormatResetText(usage.WeeklyResetText);
            return result;
        }

        private static string BuildShortQuotaText(UsageData usage, bool hasQuotaData)
        {
            string result = GetShortWindowLabel(usage) + " " + FormatRemaining(usage.ShortRemaining, hasQuotaData);
            if (HasResetText(usage.ShortResetText))
                result += " · " + FormatResetText(usage.ShortResetText);
            return result;
        }

        private static bool HasResetText(string resetText)
        {
            return !String.IsNullOrWhiteSpace(resetText) &&
                resetText != "—" && resetText != "待刷新";
        }

        private static string FormatRemaining(int? remaining, bool hasQuotaData)
        {
            return remaining.HasValue
                ? remaining.Value.ToString(CultureInfo.InvariantCulture) + "%"
                : (hasQuotaData ? "—" : "待刷新");
        }

        private static bool IsAbnormalRateLimitStatus(string status)
        {
            return !String.IsNullOrWhiteSpace(status) && status != "正常" && status != "待刷新";
        }

        private int ScalePixels(int logicalPixels)
        {
            return Math.Max(1, (int)Math.Round(logicalPixels * dpiScale));
        }

        private int UnscalePixels(int physicalPixels)
        {
            return (int)Math.Round(physicalPixels / Math.Max(0.5f, dpiScale));
        }

        private int CanvasWidth { get { return UnscalePixels(Width); } }
        private int CanvasHeight { get { return UnscalePixels(Height); } }

        private static string FormatResetText(string resetText)
        {
            if (String.IsNullOrWhiteSpace(resetText) || resetText == "—" || resetText == "待刷新")
                return resetText;
            Match date = Regex.Match(resetText.Trim(), @"^(\d{1,2})月(\d{1,2})日\s*(.+)$");
            if (date.Success)
                return date.Groups[1].Value + "/" + date.Groups[2].Value + " " + date.Groups[3].Value;
            return resetText.Trim();
        }

        private void RenderLayered()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0)
                return;

            using (Bitmap bitmap = BuildRenderedBitmap())
                NativeMethods.UpdateLayeredBitmap(Handle, bitmap, Left, Top);
        }

        private Bitmap BuildRenderedBitmap()
        {
            Bitmap bitmap = UiRendering.CreateLayeredBitmap(Width, Height);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                graphics.Clear(Color.Transparent);
                graphics.ScaleTransform(dpiScale, dpiScale);

                int canvasWidth = CanvasWidth;
                int canvasHeight = CanvasHeight;
                Color borderColor = Color.FromArgb(105, 48, 180, 255);
                Color textColor = Color.FromArgb(255, 21, 120, 164);
                OverlaySettings visualSettings = settingsExpanded && draftSettings != null ? draftSettings : settings;

                if (visualSettings.Theme == "FrostedGlass")
                {
                    borderColor = Color.FromArgb(150, 255, 255, 255);
                    textColor = Color.FromArgb(255, 28, 55, 78);
                }
                else if (visualSettings.Theme == "OrangeGradient")
                {
                    borderColor = Color.FromArgb(180, 216, 95, 49);
                    textColor = Color.FromArgb(255, 216, 95, 49);
                }
                else if (visualSettings.Theme == "PinkGradient")
                {
                    borderColor = Color.FromArgb(180, 195, 63, 145);
                    textColor = Color.FromArgb(255, 195, 63, 145);
                }
                else if (visualSettings.Theme == "Custom")
                {
                    Color custom = Color.FromArgb(visualSettings.CustomBackgroundArgb);
                    int brightness = (custom.R * 299 + custom.G * 587 + custom.B * 114) / 1000;
                    double scale = brightness > 180 ? 0.58d : 1d;
                    textColor = Color.FromArgb(255,
                        (int)Math.Round(custom.R * scale),
                        (int)Math.Round(custom.G * scale),
                        (int)Math.Round(custom.B * scale));
                    borderColor = Color.FromArgb(180, textColor.R, textColor.G, textColor.B);
                }
                else if (visualSettings.Theme == "RainbowText")
                {
                    borderColor = Color.Transparent;
                    textColor = Color.FromArgb(255, 25, 105, 145);
                }

                if (settingsExpanded)
                {
                    Rectangle settingsPanel = new Rectangle(1, HeaderHeight + 1,
                        canvasWidth - 3, Math.Max(1, canvasHeight - HeaderHeight - 3));
                    using (GraphicsPath panelPath = RoundedRectangle(settingsPanel, 10))
                    using (LinearGradientBrush panelBackground = new LinearGradientBrush(settingsPanel,
                        Color.FromArgb(210, 245, 251, 255), Color.FromArgb(178, 186, 220, 238),
                        LinearGradientMode.Vertical))
                    using (Pen panelBorder = new Pen(Color.FromArgb(145, 70, 181, 225), 1f))
                    {
                        graphics.FillPath(panelBackground, panelPath);
                        graphics.DrawPath(panelBorder, panelPath);
                    }
                }

                DrawDesignedHeader(graphics, visualSettings, textColor);

                if (settingsExpanded && draftSettings != null)
                    DrawInlineSettings(graphics, textColor, borderColor, visualSettings);
            }
            return bitmap;
        }

        private void DrawDesignedHeader(
            Graphics graphics,
            OverlaySettings visualSettings,
            Color textColor)
        {
            int canvasWidth = CanvasWidth;
            float baseSize = OverlaySettings.ClampFontSize(visualSettings.FontSize);
            bool showShort = displayUsage.ShowShortQuota;
            string shortLabel = showShort ? GetShortWindowLabel(displayUsage) : String.Empty;
            string shortRemaining = showShort
                ? FormatRemaining(displayUsage.ShortRemaining, displayUsage.RateLimitStatus != "待刷新")
                : String.Empty;
            string shortReset = showShort && HasResetText(displayUsage.ShortResetText)
                ? FormatResetText(displayUsage.ShortResetText)
                : String.Empty;
            string weeklyRemaining = FormatRemaining(
                displayUsage.WeeklyRemaining,
                displayUsage.RateLimitStatus != "待刷新");
            string weeklyReset = HasResetText(displayUsage.WeeklyResetText)
                ? FormatResetText(displayUsage.WeeklyResetText)
                : String.Empty;
            string creditsValue = displayUsage.AvailableResetCredits.HasValue
                ? displayUsage.AvailableResetCredits.Value.ToString(CultureInfo.InvariantCulture)
                : "—";
            string tokenValue = !String.IsNullOrWhiteSpace(displayUsage.ProfileTokensText)
                ? displayUsage.ProfileTokensText
                : "待刷新";
            string radarLabel = GetHeaderRadarLabel(resetRadar);

            Color dividerColor = Color.FromArgb(105, textColor.R, textColor.G, textColor.B);

            using (Font normalFont = UiRendering.CreateTextFont(
                visualSettings.FontName, baseSize, FontStyle.Regular))
            using (Font strongFont = UiRendering.CreateTextFont(
                visualSettings.FontName, baseSize, FontStyle.Bold))
            using (Font iconFont = CreateHeaderIconFont(Math.Max(9f, baseSize + 1f)))
            using (Brush textBrush = CreateDisplayTextBrush(
                new RectangleF(0, 0, canvasWidth, HeaderHeight),
                textColor,
                visualSettings.Theme == "RainbowText"))
            using (StringFormat near = UiRendering.CreateTextFormat())
            using (StringFormat center = UiRendering.CreateTextFormat())
            {
                near.Alignment = StringAlignment.Near;
                near.LineAlignment = StringAlignment.Center;
                near.FormatFlags |= StringFormatFlags.NoWrap;
                center.Alignment = StringAlignment.Center;
                center.LineAlignment = StringAlignment.Center;
                center.FormatFlags |= StringFormatFlags.NoWrap;

                int textGap = ScaleHeaderSpacing(7);
                int dividerPadding = ScaleHeaderSpacing(10);
                int radarDotSize = ScaleHeaderSpacing(5);
                int radarDotGap = ScaleHeaderSpacing(7);
                int gearSize = ScaleHeaderSpacing(18);
                int refreshSize = Math.Max(22, Math.Min(HeaderHeight - 2, ScaleHeaderSpacing(24)));
                int iconGap = ScaleHeaderSpacing(3);

                int shortLabelWidth = MeasureHeaderText(graphics, shortLabel, normalFont);
                int shortRemainingWidth = MeasureHeaderText(graphics, shortRemaining, strongFont);
                int shortResetWidth = MeasureHeaderText(graphics, shortReset, normalFont);
                int weeklyLabelWidth = MeasureHeaderText(graphics, "周", normalFont);
                int weeklyRemainingWidth = MeasureHeaderText(graphics, weeklyRemaining, strongFont);
                int weeklyResetWidth = MeasureHeaderText(graphics, weeklyReset, normalFont);
                int creditsLabelWidth = MeasureHeaderText(graphics, "重置券", normalFont);
                int creditsValueWidth = MeasureHeaderText(graphics, creditsValue, strongFont);
                int tokenLabelWidth = MeasureHeaderText(graphics, "Token", normalFont);
                int tokenValueWidth = MeasureHeaderText(graphics, tokenValue, strongFont);
                int radarTextWidth = MeasureHeaderText(graphics, radarLabel, normalFont);

                int shortWidth = shortLabelWidth + textGap + shortRemainingWidth +
                    (shortResetWidth > 0 ? textGap + shortResetWidth : 0);
                int weeklyWidth = weeklyLabelWidth + textGap + weeklyRemainingWidth +
                    (weeklyResetWidth > 0 ? textGap + weeklyResetWidth : 0);
                int creditsWidth = creditsLabelWidth + textGap + creditsValueWidth;
                int tokenWidth = tokenLabelWidth + textGap + tokenValueWidth;
                int radarWidth = radarDotSize + radarDotGap + radarTextWidth;
                int actionWidth = refreshSize + iconGap + gearSize;
                int dividerCount = showShort ? 5 : 4;
                int labelWidth = (showShort ? shortWidth : 0) + weeklyWidth + creditsWidth +
                    tokenWidth + radarWidth + dividerCount;
                measuredHeaderContentWidth = labelWidth + 2 * dividerCount * dividerPadding + actionWidth;

                // Compact the gaps first. Only scale the labels when the window is narrower
                // still, leaving both controls at their regular, clickable size.
                int available = Math.Max(1, canvasWidth - 8 - actionWidth);
                dividerPadding = Math.Max(4, Math.Min(dividerPadding, (available - labelWidth) / (2 * dividerCount)));
                int textWidth = labelWidth + 2 * dividerCount * dividerPadding;
                float textScale = Math.Min(1f, (float)available / textWidth);
                int x = OverlayInteraction.GetHeaderLeft(
                    canvasWidth, Math.Min(textWidth, available) + actionWidth, ScaleHeaderSpacing(HeaderRightOffset));
                int mainStart = x;
                GraphicsState original = graphics.Save();
                LinearGradientBrush gradient = textBrush as LinearGradientBrush;
                if (textScale < 1f)
                {
                    graphics.TranslateTransform(x * (1f - textScale), HeaderHeight * (1f - textScale) / 2);
                    graphics.ScaleTransform(textScale, textScale);
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    if (gradient != null)
                        gradient.ScaleTransform(1f / textScale, 1f);
                }

                if (showShort)
                {
                    x = headerText.Draw(graphics, shortLabel, normalFont, textBrush, near, x, shortLabelWidth);
                    x += textGap;
                    x = headerText.Draw(graphics, shortRemaining, strongFont, textBrush, near,
                        x, shortRemainingWidth);
                    if (shortResetWidth > 0)
                    {
                        x += textGap;
                        x = headerText.Draw(graphics, shortReset, normalFont, textBrush, near, x, shortResetWidth);
                    }
                    x = DrawHeaderDivider(graphics, x, dividerPadding, dividerColor);
                }

                x = headerText.Draw(graphics, "周", normalFont, textBrush, near, x, weeklyLabelWidth);
                x += textGap;
                x = headerText.Draw(graphics, weeklyRemaining, strongFont, textBrush, near,
                    x, weeklyRemainingWidth);
                if (weeklyResetWidth > 0)
                {
                    x += textGap;
                    x = headerText.Draw(graphics, weeklyReset, normalFont, textBrush, near, x, weeklyResetWidth);
                }

                x = DrawHeaderDivider(graphics, x, dividerPadding, dividerColor);
                x = headerText.Draw(graphics, "重置券", normalFont, textBrush, near, x, creditsLabelWidth);
                x += textGap;
                x = headerText.Draw(graphics, creditsValue, strongFont, textBrush, near, x, creditsValueWidth);

                x = DrawHeaderDivider(graphics, x, dividerPadding, dividerColor);
                x = headerText.Draw(graphics, "Token", normalFont, textBrush, near, x, tokenLabelWidth);
                x += textGap;
                x = headerText.Draw(graphics, tokenValue, strongFont, textBrush, near, x, tokenValueWidth);
                renderedMainUsageBounds = OverlayInteraction.ScaleHeaderHitArea(
                    new Rectangle(mainStart, 1, x - mainStart, HeaderHeight - 3), mainStart, textScale);

                x = DrawHeaderDivider(graphics, x, dividerPadding, dividerColor);
                int radarStart = x;
                Rectangle radarBounds = new Rectangle(
                    radarStart - ScaleHeaderSpacing(3), 3,
                    radarWidth + ScaleHeaderSpacing(6), HeaderHeight - 6);
                if (radarHovered)
                {
                    using (GraphicsPath hoverPath = RoundedRectangle(radarBounds, 8))
                    using (Brush hover = new SolidBrush(Color.FromArgb(
                        20, textColor.R, textColor.G, textColor.B)))
                        graphics.FillPath(hover, hoverPath);
                }
                graphics.FillEllipse(textBrush, x,
                    (HeaderHeight - radarDotSize) / 2f, radarDotSize, radarDotSize);
                x += radarDotSize + radarDotGap;
                x = headerText.Draw(graphics, radarLabel, normalFont, textBrush, near, x, radarTextWidth);
                renderedResetRadarBounds = OverlayInteraction.ScaleHeaderHitArea(radarBounds, mainStart, textScale);

                DrawHeaderDivider(graphics, x, dividerPadding, dividerColor);
                graphics.Restore(original);
                if (gradient != null && textScale < 1f)
                    gradient.ResetTransform();
                x = mainStart + Math.Min(textWidth, available);
                HeaderRefreshBounds = new Rectangle(x, (HeaderHeight - refreshSize) / 2, refreshSize, refreshSize);
                DrawHeaderRefresh(graphics, iconFont, textBrush, textColor, center);
                x += refreshSize + iconGap;
                Rectangle gearBounds = new Rectangle(x, (HeaderHeight - gearSize) / 2, gearSize, gearSize);
                if (gearHovered || gearPressed || settingsExpanded)
                {
                    int alpha = gearPressed ? 52 : 28;
                    using (Brush gearHighlight = new SolidBrush(Color.FromArgb(
                        alpha, textColor.R, textColor.G, textColor.B)))
                        graphics.FillEllipse(gearHighlight, gearBounds);
                }
                headerText.Draw(graphics, "\uE713", iconFont, textBrush, center, gearBounds.Left, gearBounds.Width);
                if (availableVersion.Length > 0)
                {
                    // Keep a visible update indicator even when Windows suppresses the balloon.
                    using (Brush badge = new SolidBrush(Color.FromArgb(244, 66, 51)))
                        graphics.FillEllipse(badge, gearBounds.Right - 5, Math.Max(1, gearBounds.Top - 1), 7, 7);
                }
                renderedGearBounds = gearBounds;
            }
        }

        private void DrawHeaderRefresh(Graphics graphics, Font iconFont, Brush textBrush,
            Color textColor, StringFormat center)
        {
            Rectangle bounds = HeaderRefreshBounds;
            // Alpha-zero pixels in a layered window pass clicks straight through to Codex.
            using (Brush hitArea = new SolidBrush(Color.FromArgb(1, textColor)))
                graphics.FillRectangle(hitArea, bounds);
            if (headerRefreshHovered || usageRefreshRequested)
            {
                using (Brush hover = new SolidBrush(Color.FromArgb(usageRefreshRequested ? 42 : 28, textColor)))
                    graphics.FillEllipse(hover, Rectangle.Inflate(bounds, -1, -1));
            }
            if (usageRefreshRequested)
            {
                int inset = (bounds.Width - ScaleHeaderSpacing(12)) / 2;
                using (Pen spinner = new Pen(textBrush, 1.6f))
                {
                    spinner.StartCap = spinner.EndCap = LineCap.Round;
                    graphics.DrawArc(spinner, Rectangle.Inflate(bounds, -inset, -inset),
                        (Environment.TickCount & 0x7fffffff) % 1500 * 0.24f, 265f);
                }
            }
            else if (usageRefreshFeedback.Length != 0)
            {
                bool success = usageRefreshFeedback == "已刷新";
                using (Brush status = new SolidBrush(success ? Color.FromArgb(24, 166, 104) : Color.FromArgb(226, 66, 74)))
                    headerText.Draw(graphics, success ? "\uE73E" : "\uE783", iconFont, status, center, bounds.Left, bounds.Width);
            }
            else
                headerText.Draw(graphics, "\uE72C", iconFont, textBrush, center, bounds.Left, bounds.Width);
        }

        private static Font CreateHeaderIconFont(float size)
        {
            Font font = new Font("Segoe Fluent Icons", size, FontStyle.Regular, GraphicsUnit.Point);
            if (String.Equals(font.Name, "Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase))
                return font;
            font.Dispose();
            return new Font("Segoe MDL2 Assets", size, FontStyle.Regular, GraphicsUnit.Point);
        }

        private static int MeasureHeaderText(Graphics graphics, string text, Font font)
        {
            if (String.IsNullOrEmpty(text))
                return 0;
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                return (int)Math.Ceiling(graphics.MeasureString(text, font, 10000, format).Width);
            }
        }

        private static int DrawHeaderDivider(Graphics graphics, int x, int padding, Color color)
        {
            x += padding;
            using (Pen separator = new Pen(color, 1f))
                graphics.DrawLine(separator, x, 7, x, HeaderHeight - 7);
            return x + 1 + padding;
        }

        private static string GetShortWindowLabel(UsageData usage)
        {
            long minutes = usage.ShortWindowMinutes.HasValue && usage.ShortWindowMinutes.Value > 0
                ? usage.ShortWindowMinutes.Value
                : 300;
            return minutes % 60 == 0
                ? (minutes / 60).ToString(CultureInfo.InvariantCulture) + "小时"
                : minutes.ToString(CultureInfo.InvariantCulture) + "分钟";
        }

        internal static string GetHeaderRadarLabel(ResetRadarData radar)
        {
            if (radar.Status == ResetRadarStatus.Loading)
                return "检测中";
            if (radar.IsRefreshing && !radar.NetworkAvailable)
                return "重连中";
            if (radar.Status == ResetRadarStatus.Offline)
                return radar.StatusLabel;
            if (radar.IsFromCache)
                return "检测中";
            if (radar.Status == ResetRadarStatus.CompletedToday)
                return "今日已重置";
            if (radar.Status == ResetRadarStatus.ScheduledToday ||
                radar.Status == ResetRadarStatus.ScheduledUpcoming)
                return "重置预告";
            return radar.IsRefreshing ? "检测中" : "雷达在线";
        }

        public void ExportThemePreviews(string outputDirectory)
        {
            string[] themes = new[] { "NeonBlue", "FrostedGlass", "OrangeGradient", "PinkGradient", "RainbowText" };
            string[] names = new[] { "neon-blue", "frosted-glass", "orange-gradient", "pink-gradient", "rainbow-text" };
            OverlaySettings originalSettings = settings;
            OverlaySettings originalDraft = draftSettings;
            string originalText = displayText;
            UsageData originalUsage = displayUsage;
            bool originalExpanded = settingsExpanded;
            ResetRadarData originalResetRadar = resetRadar;
            DateTimeOffset? originalResetRadarDisplayNow = resetRadarDisplayNow;
            float originalDpiScale = dpiScale;
            Size originalSize = Size;

            Directory.CreateDirectory(outputDirectory);
            try
            {
                displayUsage = new UsageData
                {
                    Plan = "Plus",
                    ShortRemaining = 54,
                    ShortWindowMinutes = 300,
                    ShortResetText = "19:17",
                    WeeklyRemaining = 59,
                    WeeklyResetText = "9月21日 08:57",
                    AvailableResetCredits = 3,
                    ProfileTokensText = "27.1亿",
                    RateLimitStatus = "正常"
                };
                displayText = BuildDisplayText(displayUsage, Int32.MaxValue);
                resetRadar = new ResetRadarData
                {
                    Status = ResetRadarStatus.NoSignal,
                    StatusLabel = "暂无重置信号",
                    Detail = "今天没有明确的全局重置信号",
                    FetchedAt = new DateTimeOffset(2026, 8, 10, 10, 2, 27, TimeSpan.FromHours(8)),
                    NetworkAvailable = true
                };
                resetRadarDisplayNow = new DateTimeOffset(2026, 8, 10, 10, 2, 27, TimeSpan.FromHours(8));
                dpiScale = 1f;
                Width = OverlaySettings.ScaleHorizontalLayout(BaseOverlayWidth, originalSettings.FontSize);

                for (int index = 0; index < themes.Length; index++)
                {
                    settings = originalSettings.Clone();
                    settings.Theme = themes[index];

                    settingsExpanded = false;
                    draftSettings = null;
                    Height = HeaderHeight;
                    using (Bitmap collapsed = BuildRenderedBitmap())
                        collapsed.Save(Path.Combine(outputDirectory, names[index] + "-collapsed.png"), ImageFormat.Png);

                    settingsExpanded = true;
                    draftSettings = settings.Clone();
                    Height = ExpandedHeight;
                    using (Bitmap expanded = BuildRenderedBitmap())
                        expanded.Save(Path.Combine(outputDirectory, names[index] + "-expanded.png"), ImageFormat.Png);
                }

                displayUsage.Plan = "Pro";
                settingsExpanded = false;
                draftSettings = null;
                Height = HeaderHeight;
                using (Bitmap weekly = BuildRenderedBitmap())
                    weekly.Save(Path.Combine(outputDirectory, "rainbow-text-weekly.png"), ImageFormat.Png);

                OverlaySettings bannerSettings = originalSettings.Clone();
                bannerSettings.Theme = "RainbowText";
                resetRadar = new ResetRadarData
                {
                    Status = ResetRadarStatus.ScheduledToday,
                    StatusLabel = "今日有预告",
                    Detail = "Tibo 已预告重置 · 预计 8月10日 15:00—8月11日 14:59（本地时间）",
                    ScopeLabel = "全部计划 · 周额度",
                    SourceUrl = "https://x.com/thsottiaux/status/2086189414292865249",
                    EvidencePostId = "2086189414292865249",
                    EffectiveAt = new DateTimeOffset(2026, 8, 10, 15, 0, 0, TimeSpan.FromHours(8)),
                    EffectiveUntil = new DateTimeOffset(2026, 8, 11, 14, 59, 0, TimeSpan.FromHours(8)),
                    Confidence = 0.92d,
                    NetworkAvailable = true
                };
                resetRadarBanner.ExportPreviews(
                    outputDirectory,
                    resetRadar,
                    bannerSettings,
                    resetRadarDisplayNow.Value);
            }
            finally
            {
                settings = originalSettings;
                draftSettings = originalDraft;
                displayText = originalText;
                displayUsage = originalUsage;
                settingsExpanded = originalExpanded;
                resetRadar = originalResetRadar;
                resetRadarDisplayNow = originalResetRadarDisplayNow;
                dpiScale = originalDpiScale;
                Size = originalSize;
            }
        }

        private void DrawInlineSettings(Graphics graphics, Color textColor, Color borderColor, OverlaySettings visualSettings)
        {
            Color boxColor = Color.FromArgb(30, textColor.R, textColor.G, textColor.B);
            using (Pen separator = new Pen(Color.FromArgb(75, borderColor.R, borderColor.G, borderColor.B), 1f))
                graphics.DrawLine(separator, 12, HeaderHeight + 2, CanvasWidth - 12, HeaderHeight + 2);

            using (Font labelFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold, GraphicsUnit.Point))
            using (Font valueFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold, GraphicsUnit.Point))
            using (Brush textBrush = CreateDisplayTextBrush(
                new RectangleF(0, HeaderHeight, CanvasWidth, Math.Max(1, CanvasHeight - HeaderHeight)),
                textColor, visualSettings.Theme == "RainbowText"))
            using (StringFormat left = UiRendering.CreateTextFormat())
            using (StringFormat center = UiRendering.CreateTextFormat())
            {
                left.Alignment = StringAlignment.Near;
                left.LineAlignment = StringAlignment.Center;
                center.Alignment = StringAlignment.Center;
                center.LineAlignment = StringAlignment.Center;

                DrawInlineLabel(graphics, "字体", InlineRowBounds(0), labelFont, textBrush, left);
                Rectangle fontBox = FontNameValueBounds;
                DrawInlineBox(graphics, fontBox, boxColor, borderColor);
                graphics.DrawString("‹", valueFont, textBrush,
                    new Rectangle(FontPreviousBounds.Left, FontPreviousBounds.Top - 1,
                        FontPreviousBounds.Width, FontPreviousBounds.Height), center);
                graphics.DrawString(visualSettings.FontName, valueFont, textBrush,
                    new Rectangle(fontBox.Left + 34, fontBox.Top, fontBox.Width - 68, fontBox.Height), center);
                graphics.DrawString("›", valueFont, textBrush,
                    new Rectangle(FontNextBounds.Left, FontNextBounds.Top - 1,
                        FontNextBounds.Width, FontNextBounds.Height), center);

                graphics.DrawString("字号", labelFont, textBrush, FontSizeLabelBounds, left);
                Rectangle fontSizeBox = FontSizeValueBounds;
                DrawInlineBox(graphics, fontSizeBox, boxColor, borderColor);
                graphics.DrawString("−", valueFont, textBrush,
                    new Rectangle(FontSizeMinusBounds.Left, FontSizeMinusBounds.Top - 1,
                        FontSizeMinusBounds.Width, FontSizeMinusBounds.Height), center);
                graphics.DrawString(
                    OverlaySettings.ClampFontSize(visualSettings.FontSize).ToString("0.0", CultureInfo.InvariantCulture) + " pt",
                    valueFont,
                    textBrush,
                    new Rectangle(fontSizeBox.Left + 30, fontSizeBox.Top, fontSizeBox.Width - 60, fontSizeBox.Height),
                    center);
                graphics.DrawString("+", valueFont, textBrush,
                    new Rectangle(FontSizePlusBounds.Left, FontSizePlusBounds.Top - 1,
                        FontSizePlusBounds.Width, FontSizePlusBounds.Height), center);

                DrawInlineLabel(graphics, "外观", InlineRowBounds(1), labelFont, textBrush, left);
                string[] themeLabels = new[] { "荧光蓝", "磨砂", "渐变橙", "渐变粉", "自定义", "彩字" };
                for (int index = 0; index < themeLabels.Length; index++)
                {
                    Rectangle theme = ThemeChoiceBounds(index);
                    bool selected = InlineThemeIndex(visualSettings.Theme) == index;
                    Color fill = selected ? Color.FromArgb(85, textColor.R, textColor.G, textColor.B) : boxColor;
                    DrawInlineBox(graphics, theme, fill, borderColor);
                    graphics.DrawString(themeLabels[index], labelFont, textBrush, theme, center);
                }

                graphics.DrawString("背景颜色", labelFont, textBrush, BackgroundLabelBounds, left);
                Rectangle colorBox = BackgroundColorBounds;
                DrawInlineBox(graphics, colorBox, boxColor, borderColor);
                Color custom = Color.FromArgb(visualSettings.CustomBackgroundArgb);
                using (Brush swatch = new SolidBrush(Color.FromArgb(255, custom.R, custom.G, custom.B)))
                    graphics.FillRectangle(swatch, new Rectangle(colorBox.Left + 8, colorBox.Top + 6, 42, colorBox.Height - 12));
                graphics.DrawString("选择颜色", labelFont, textBrush,
                    new Rectangle(colorBox.Left + 60, colorBox.Top, colorBox.Width - 68, colorBox.Height), left);

                graphics.DrawString("自动刷新", labelFont, textBrush, RefreshLabelBounds, left);
                Rectangle refreshBox = RefreshValueBounds;
                DrawInlineBox(graphics, refreshBox, boxColor, borderColor);
                graphics.DrawString("−", valueFont, textBrush,
                    new Rectangle(RefreshMinusBounds.Left, RefreshMinusBounds.Top - 1,
                        RefreshMinusBounds.Width, RefreshMinusBounds.Height), center);
                graphics.DrawString(visualSettings.RefreshSeconds.ToString(CultureInfo.InvariantCulture) + " 秒", valueFont, textBrush,
                    new Rectangle(refreshBox.Left + 42, refreshBox.Top, refreshBox.Width - 84, refreshBox.Height), center);
                graphics.DrawString("+", valueFont, textBrush,
                    new Rectangle(RefreshPlusBounds.Left, RefreshPlusBounds.Top - 1,
                        RefreshPlusBounds.Width, RefreshPlusBounds.Height), center);

                Color usageRefreshFill = boxColor;
                Color usageRefreshBorder = borderColor;
                if (usageRefreshRequested)
                    usageRefreshFill = Color.FromArgb(78, textColor.R, textColor.G, textColor.B);
                else if (String.Equals(usageRefreshFeedback, "已刷新", StringComparison.Ordinal))
                {
                    usageRefreshFill = Color.FromArgb(72, 27, 154, 102);
                    usageRefreshBorder = Color.FromArgb(220, 71, 205, 151);
                }
                else if (String.Equals(usageRefreshFeedback, "刷新失败", StringComparison.Ordinal))
                {
                    usageRefreshFill = Color.FromArgb(72, 196, 71, 85);
                    usageRefreshBorder = Color.FromArgb(220, 234, 127, 139);
                }
                DrawInlineBox(graphics, UsageRefreshBounds, usageRefreshFill, usageRefreshBorder);
                string usageRefreshText = usageRefreshRequested
                    ? "刷新中..."
                    : (String.IsNullOrWhiteSpace(usageRefreshFeedback) ? "刷新额度" : usageRefreshFeedback);
                graphics.DrawString(usageRefreshText, valueFont, textBrush, UsageRefreshBounds, center);

                DrawResetRadarPanel(graphics, textColor, borderColor, visualSettings);

                graphics.DrawString(ProductInfo.Name + "   v" + ProductInfo.Version, valueFont, textBrush,
                    new Rectangle(16, ExitBounds.Top, UpdateButtonBounds.Left - 20, ExitBounds.Height), left);
                bool hasUpdate = availableVersion.Length > 0;
                DrawInlineBox(graphics, UpdateButtonBounds, hasUpdate ? Color.FromArgb(20, 109, 180) : boxColor, borderColor);
                graphics.DrawString(updateButtonText, valueFont, hasUpdate ? Brushes.White : textBrush, UpdateButtonBounds, center);
                DrawInlineBox(graphics, ExitBounds, Color.FromArgb(158, 225, 92, 104), Color.FromArgb(220, 255, 170, 178));
                using (Brush exitText = new SolidBrush(Color.White))
                using (StringFormat exitCenter = (StringFormat)center.Clone())
                {
                    exitCenter.FormatFlags |= StringFormatFlags.NoWrap;
                    graphics.DrawString("退出工具", valueFont, exitText, ExitBounds, exitCenter);
                }

                DrawInlineBox(graphics, CancelBounds, boxColor, borderColor);
                DrawInlineBox(graphics, SaveBounds, Color.FromArgb(85, textColor.R, textColor.G, textColor.B), borderColor);
                graphics.DrawString("取消", labelFont, textBrush, CancelBounds, center);
                graphics.DrawString("保存", valueFont, textBrush, SaveBounds, center);
            }
        }

        private static void DrawInlineLabel(Graphics graphics, string text, Rectangle row, Font font, Brush brush, StringFormat format, int labelLeft = 16)
        {
            int labelWidth = labelLeft >= 100 ? 76 : 94;
            graphics.DrawString(text, font, brush, new Rectangle(labelLeft, row.Top, labelWidth, row.Height), format);
        }

        private static void DrawInlineBox(Graphics graphics, Rectangle bounds, Color fillColor, Color borderColor)
        {
            using (GraphicsPath path = RoundedRectangle(bounds, 6))
            using (Brush fill = new SolidBrush(fillColor))
            using (Pen border = new Pen(Color.FromArgb(105, borderColor.R, borderColor.G, borderColor.B), 1f))
            {
                graphics.FillPath(fill, path);
                graphics.DrawPath(border, path);
            }
        }

        private void DrawResetRadarPanel(Graphics graphics, Color textColor, Color borderColor, OverlaySettings visualSettings)
        {
            Color fill;
            Color semanticBorder;
            Color dot;
            GetResetRadarColors(resetRadar.Status, out fill, out semanticBorder, out dot);
            Rectangle panel = ResetRadarPanelBounds;
            DrawInlineBox(graphics, panel, Color.FromArgb(38, fill.R, fill.G, fill.B), semanticBorder);

            using (Font titleFont = CreateDisplayFont(visualSettings, 8.5f))
            using (Font detailFont = CreateDisplayFont(visualSettings, 7.8f))
            using (Brush titleBrush = new SolidBrush(textColor))
            using (Brush detailBrush = new SolidBrush(Color.FromArgb(225, textColor.R, textColor.G, textColor.B)))
            using (Brush dotBrush = new SolidBrush(dot))
            using (StringFormat left = UiRendering.CreateTextFormat())
            using (StringFormat detailFormat = UiRendering.CreateTextFormat())
            using (StringFormat center = UiRendering.CreateTextFormat())
            {
                left.Alignment = StringAlignment.Near;
                left.LineAlignment = StringAlignment.Center;
                left.FormatFlags |= StringFormatFlags.NoWrap;
                detailFormat.Alignment = StringAlignment.Near;
                detailFormat.LineAlignment = StringAlignment.Center;
                detailFormat.Trimming = StringTrimming.EllipsisCharacter;
                detailFormat.FormatFlags |= StringFormatFlags.NoWrap;
                center.Alignment = StringAlignment.Center;
                center.LineAlignment = StringAlignment.Center;

                graphics.FillEllipse(dotBrush, panel.Left + 10, panel.Top + 10, 7, 7);
                DateTimeOffset displayNow = resetRadarDisplayNow ?? DateTimeOffset.Now;
                string title = "RESET RADAR · " +
                    ResetRadarDisplay.BuildHeadline(resetRadar, displayNow) +
                    ResetRadarDisplay.ConfidenceSuffix(resetRadar) + " · 非官方";
                graphics.DrawString(title, titleFont, titleBrush,
                    new Rectangle(panel.Left + 23, panel.Top + 4, Math.Max(40, ResetSourceBounds.Width - 25), 20), left);
                string detail = ResetRadarDisplay.PanelDetail(resetRadar, displayNow);
                graphics.DrawString(detail, detailFont, detailBrush,
                    new Rectangle(panel.Left + 10, panel.Top + 23, Math.Max(40, ResetSourceBounds.Width - 12), 19), detailFormat);

                DrawInlineBox(graphics, ResetRadarRefreshBounds,
                    resetRadar.IsRefreshing ? Color.FromArgb(70, dot.R, dot.G, dot.B) :
                        Color.FromArgb(34, textColor.R, textColor.G, textColor.B),
                    resetRadar.IsRefreshing ? semanticBorder : borderColor);
                graphics.DrawString(resetRadar.IsRefreshing ? "检测中…" :
                    (resetRadar.NetworkAvailable ? "重新检测" : "立即重连"),
                    titleFont, titleBrush, ResetRadarRefreshBounds, center);

                bool enabled = visualSettings.ResetNotificationsEnabled;
                Color toggleFill = enabled
                    ? Color.FromArgb(105, dot.R, dot.G, dot.B)
                    : Color.FromArgb(34, textColor.R, textColor.G, textColor.B);
                DrawInlineBox(graphics, ResetNotificationBounds, toggleFill, enabled ? semanticBorder : borderColor);
                graphics.DrawString(enabled ? "提醒  开" : "提醒  关", titleFont, titleBrush, ResetNotificationBounds, center);
            }
        }

        private Rectangle InlineRowBounds(int row)
        {
            return new Rectangle(14, 36 + row * 34, CanvasWidth - 28, 27);
        }

        private Rectangle InlineValueBounds(int row)
        {
            Rectangle rowBounds = InlineRowBounds(row);
            return new Rectangle(116, rowBounds.Top, Math.Max(100, CanvasWidth - 132), rowBounds.Height);
        }

        private Rectangle FontNameValueBounds
        {
            get
            {
                Rectangle box = InlineValueBounds(0);
                int sizeAreaWidth = Math.Min(178, Math.Max(150, box.Width / 3));
                return new Rectangle(box.Left, box.Top, Math.Max(150, box.Width - sizeAreaWidth), box.Height);
            }
        }
        private Rectangle FontPreviousBounds { get { Rectangle box = FontNameValueBounds; return new Rectangle(box.Left, box.Top, 34, box.Height); } }
        private Rectangle FontNextBounds { get { Rectangle box = FontNameValueBounds; return new Rectangle(box.Right - 34, box.Top, 34, box.Height); } }
        private Rectangle FontSizeLabelBounds
        {
            get
            {
                Rectangle fontBox = FontNameValueBounds;
                return new Rectangle(fontBox.Right + 10, fontBox.Top, 38, fontBox.Height);
            }
        }
        private Rectangle FontSizeValueBounds
        {
            get
            {
                Rectangle label = FontSizeLabelBounds;
                int right = InlineValueBounds(0).Right;
                return new Rectangle(label.Right + 2, label.Top, Math.Max(84, right - label.Right - 2), label.Height);
            }
        }
        private Rectangle FontSizeMinusBounds { get { Rectangle box = FontSizeValueBounds; return new Rectangle(box.Left, box.Top, 30, box.Height); } }
        private Rectangle FontSizePlusBounds { get { Rectangle box = FontSizeValueBounds; return new Rectangle(box.Right - 30, box.Top, 30, box.Height); } }
        private Rectangle BackgroundLabelBounds { get { return new Rectangle(16, 104, 74, 27); } }
        private Rectangle BackgroundColorBounds { get { return new Rectangle(92, 104, 174, 27); } }
        private Rectangle RefreshLabelBounds { get { return new Rectangle(280, 104, 72, 27); } }
        private Rectangle UsageRefreshBounds { get { return new Rectangle(Math.Max(510, CanvasWidth - 112), 104, 96, 27); } }
        private Rectangle RefreshValueBounds
        {
            get
            {
                int right = UsageRefreshBounds.Left - 8;
                return new Rectangle(354, 104, Math.Max(140, right - 354), 27);
            }
        }
        private Rectangle RefreshMinusBounds { get { Rectangle box = RefreshValueBounds; return new Rectangle(box.Left, box.Top, 38, box.Height); } }
        private Rectangle RefreshPlusBounds { get { Rectangle box = RefreshValueBounds; return new Rectangle(box.Right - 38, box.Top, 38, box.Height); } }
        private Rectangle ResetRadarPanelBounds { get { return new Rectangle(16, 140, Math.Max(180, CanvasWidth - 32), 46); } }
        private Rectangle ResetRadarRefreshBounds { get { Rectangle panel = ResetRadarPanelBounds; return new Rectangle(panel.Right - 184, panel.Top + 9, 82, 28); } }
        private Rectangle ResetNotificationBounds { get { Rectangle panel = ResetRadarPanelBounds; return new Rectangle(panel.Right - 92, panel.Top + 9, 82, 28); } }
        private Rectangle ResetSourceBounds { get { Rectangle panel = ResetRadarPanelBounds; return new Rectangle(panel.Left, panel.Top, Math.Max(80, panel.Width - 192), panel.Height); } }
        private Rectangle UpdateButtonBounds
        {
            get
            {
                int left = Math.Min(158, ExitBounds.Left - 126);
                return new Rectangle(left, 198, Math.Min(154, ExitBounds.Left - left - 8), 30);
            }
        }
        private Rectangle ExitBounds { get { return new Rectangle(Math.Max(228, CanvasWidth - 208), 198, 60, 30); } }
        private Rectangle CancelBounds { get { return new Rectangle(Math.Max(296, CanvasWidth - 140), 198, 60, 30); } }
        private Rectangle SaveBounds { get { return new Rectangle(Math.Max(364, CanvasWidth - 72), 198, 60, 30); } }

        private Rectangle ThemeChoiceBounds(int index)
        {
            Rectangle box = InlineValueBounds(1);
            int width = box.Width / 6;
            int left = box.Left + index * width;
            int right = index == 5 ? box.Right : left + width - 3;
            return new Rectangle(left, box.Top, Math.Max(1, right - left), box.Height);
        }

        private Rectangle GearBounds
        {
            get
            {
                return renderedGearBounds.IsEmpty
                    ? new Rectangle(Math.Max(0, CanvasWidth - 28), 4, 22, 22)
                    : renderedGearBounds;
            }
        }

        private Rectangle ResetRadarBounds
        {
            get
            {
                return renderedResetRadarBounds.IsEmpty
                    ? new Rectangle(Math.Max(0, GearBounds.Left - 104), 4, 98, 22)
                    : renderedResetRadarBounds;
            }
        }

        private Rectangle MainUsageBounds
        {
            get
            {
                return renderedMainUsageBounds.IsEmpty
                    ? OverlayInteraction.GetMainUsageBounds(ResetRadarBounds.Left, HeaderHeight)
                    : renderedMainUsageBounds;
            }
        }

        private int ScaleHeaderSpacing(int value)
        {
            OverlaySettings visualSettings = settingsExpanded && draftSettings != null ? draftSettings : settings;
            return OverlaySettings.ScaleHorizontalLayout(value, visualSettings.FontSize);
        }

        private static void GetResetRadarColors(ResetRadarStatus status, out Color fill, out Color border, out Color dot)
        {
            if (status == ResetRadarStatus.CompletedToday)
            {
                fill = Color.FromArgb(205, 18, 126, 87);
                border = Color.FromArgb(235, 92, 224, 163);
                dot = Color.FromArgb(255, 120, 255, 190);
            }
            else if (status == ResetRadarStatus.ScheduledToday || status == ResetRadarStatus.ScheduledUpcoming)
            {
                fill = Color.FromArgb(210, 184, 105, 18);
                border = Color.FromArgb(240, 255, 202, 89);
                dot = Color.FromArgb(255, 255, 224, 118);
            }
            else if (status == ResetRadarStatus.Offline)
            {
                fill = Color.FromArgb(200, 126, 68, 78);
                border = Color.FromArgb(230, 239, 137, 148);
                dot = Color.FromArgb(255, 255, 166, 176);
            }
            else if (status == ResetRadarStatus.NoSignal)
            {
                fill = Color.FromArgb(190, 62, 91, 118);
                border = Color.FromArgb(225, 135, 176, 211);
                dot = Color.FromArgb(255, 163, 207, 239);
            }
            else
            {
                fill = Color.FromArgb(185, 82, 92, 104);
                border = Color.FromArgb(220, 157, 169, 181);
                dot = Color.FromArgb(255, 190, 201, 212);
            }
        }

        private Font CreateDisplayFont(OverlaySettings visualSettings)
        {
            return CreateDisplayFont(visualSettings, 8.5f);
        }

        private Font CreateDisplayFont(OverlaySettings visualSettings, float size)
        {
            return UiRendering.CreateTextFont(visualSettings.FontName, size, FontStyle.Bold);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == NativeMethods.WM_LBUTTONDOWN)
            {
                long packed = message.LParam.ToInt64();
                Point client = ToLogicalPoint(new Point(unchecked((short)(packed & 0xffff)), unchecked((short)((packed >> 16) & 0xffff))));
                if (GearBounds.Contains(client))
                {
                    gearPressed = true;
                    ToggleInlineSettings();
                    message.Result = IntPtr.Zero;
                    return;
                }
            }
            if (message.Msg == NativeMethods.WM_NCHITTEST)
            {
                long packed = message.LParam.ToInt64();
                int screenX = unchecked((short)(packed & 0xffff));
                int screenY = unchecked((short)((packed >> 16) & 0xffff));
                Point client = ToLogicalPoint(PointToClient(new Point(screenX, screenY)));
                bool interactive = MainUsageBounds.Contains(client) || GearBounds.Contains(client) ||
                    HeaderRefreshBounds.Contains(client) ||
                    ResetRadarBounds.Contains(client) ||
                    (settingsExpanded && client.Y >= HeaderHeight &&
                        new Rectangle(0, 0, CanvasWidth, CanvasHeight).Contains(client));
                message.Result = (IntPtr)(interactive ? NativeMethods.HTCLIENT : NativeMethods.HTTRANSPARENT);
                return;
            }
            base.WndProc(ref message);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Point logicalLocation = ToLogicalPoint(e.Location);
            bool rightDownInUsage = rightDownStartedInMainUsage;
            if (e.Button == MouseButtons.Right)
                rightDownStartedInMainUsage = false;
            if (OverlayInteraction.DecideMouseUp(
                e.Button,
                logicalLocation,
                MainUsageBounds,
                rightDownInUsage) ==
                OverlayMouseAction.ExitApplication)
            {
                Application.Exit();
                return;
            }
            if (e.Button == MouseButtons.Left && HeaderRefreshBounds.Contains(logicalLocation))
            {
                refreshTip.Hide(this);
                RequestUsageRefresh();
                return;
            }
            if (e.Button == MouseButtons.Left && ResetRadarBounds.Contains(logicalLocation))
            {
                if (ResetRadarBannerForm.ShouldShow(resetRadar))
                    ShowRadarBanner();
                else
                    RequestRadarRefresh();
                return;
            }
            if (e.Button == MouseButtons.Left && GearBounds.Contains(logicalLocation))
            {
                gearPressed = false;
                RefreshInlinePanel();
                return;
            }
            if (e.Button != MouseButtons.Left || !settingsExpanded || draftSettings == null)
                return;

            if (ResetRadarRefreshBounds.Contains(logicalLocation)) RequestRadarRefresh();
            else if (ResetNotificationBounds.Contains(logicalLocation)) ToggleResetNotifications();
            else if (ResetSourceBounds.Contains(logicalLocation)) OpenRadarSource();
            else if (UsageRefreshBounds.Contains(logicalLocation)) RequestUsageRefresh();
            else if (FontPreviousBounds.Contains(logicalLocation)) CycleFont(-1);
            else if (FontNextBounds.Contains(logicalLocation)) CycleFont(1);
            else if (FontSizeMinusBounds.Contains(logicalLocation)) ChangeFontSize(-0.5f);
            else if (FontSizePlusBounds.Contains(logicalLocation)) ChangeFontSize(0.5f);
            else if (BackgroundColorBounds.Contains(logicalLocation)) ChooseInlineColor();
            else if (RefreshMinusBounds.Contains(logicalLocation)) ChangeRefreshSeconds(-5);
            else if (RefreshPlusBounds.Contains(logicalLocation)) ChangeRefreshSeconds(5);
            else if (UpdateButtonBounds.Contains(logicalLocation))
            {
                if (availableVersion.Length > 0) OpenReleaseUpdate();
                else if (!manualUpdateCheckUtc.HasValue)
                {
                    manualUpdateCheckUtc = DateTime.UtcNow;
                    releaseUpdateService.RequestCheck(true);
                    CheckForReleaseUpdate();
                    RefreshInlinePanel();
                }
            }
            else if (ExitBounds.Contains(logicalLocation)) Application.Exit();
            else if (CancelBounds.Contains(logicalLocation)) CloseInlineSettings(false);
            else if (SaveBounds.Contains(logicalLocation)) CloseInlineSettings(true);
            else
            {
                for (int index = 0; index < 6; index++)
                {
                    if (ThemeChoiceBounds(index).Contains(logicalLocation))
                    {
                        draftSettings.Theme = InlineThemeName(index);
                        RefreshInlinePanel();
                        break;
                    }
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
                rightDownStartedInMainUsage = MainUsageBounds.Contains(ToLogicalPoint(e.Location));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point logicalLocation = ToLogicalPoint(e.Location);
            bool hovered = GearBounds.Contains(logicalLocation);
            bool refreshHovered = HeaderRefreshBounds.Contains(logicalLocation);
            bool resetHovered = ResetRadarBounds.Contains(logicalLocation) ||
                (settingsExpanded && (ResetSourceBounds.Contains(logicalLocation) ||
                    ResetRadarRefreshBounds.Contains(logicalLocation) ||
                    ResetNotificationBounds.Contains(logicalLocation)));
            if (hovered != gearHovered || resetHovered != radarHovered || refreshHovered != headerRefreshHovered)
            {
                gearHovered = hovered;
                radarHovered = resetHovered;
                if (headerRefreshHovered != refreshHovered)
                {
                    headerRefreshHovered = refreshHovered;
                    Cursor = refreshHovered ? Cursors.Hand : Cursors.Default;
                    if (refreshHovered && Visible)
                        refreshTip.Show("刷新额度", this, ScalePixels(HeaderRefreshBounds.Left),
                            ScalePixels(HeaderHeight + 2), 2200);
                    else
                        refreshTip.Hide(this);
                }
                RefreshInlinePanel();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (gearHovered || gearPressed || radarHovered || headerRefreshHovered)
            {
                gearHovered = false;
                gearPressed = false;
                radarHovered = false;
                headerRefreshHovered = false;
                Cursor = Cursors.Default;
                refreshTip.Hide(this);
                RefreshInlinePanel();
            }
        }

        private Point ToLogicalPoint(Point physicalPoint)
        {
            return new Point(UnscalePixels(physicalPoint.X), UnscalePixels(physicalPoint.Y));
        }

        private void ToggleInlineSettings()
        {
            if (settingsExpanded)
                CloseInlineSettings(true);
            else
            {
                draftSettings = settings.Clone();
                settingsExpanded = true;
                resetRadarBanner.HideBanner();
                RefreshInlinePanel();
            }
        }

        private void CycleFont(int direction)
        {
            if (fontOptions.Length == 0)
                return;
            int index = Array.IndexOf(fontOptions, draftSettings.FontName);
            if (index < 0) index = 0;
            index = (index + direction + fontOptions.Length) % fontOptions.Length;
            draftSettings.FontName = fontOptions[index];
            RefreshInlinePanel();
        }

        private void ChangeFontSize(float delta)
        {
            float current = OverlaySettings.ClampFontSize(draftSettings.FontSize);
            draftSettings.FontSize = OverlaySettings.ClampFontSize(current + delta);
            RefreshInlinePanel();
        }

        private void ChangeRefreshSeconds(int delta)
        {
            draftSettings.RefreshSeconds = Math.Max(5, Math.Min(3600, draftSettings.RefreshSeconds + delta));
            RefreshInlinePanel();
        }

        private void ToggleResetNotifications()
        {
            draftSettings.ResetNotificationsEnabled = !draftSettings.ResetNotificationsEnabled;
            RefreshInlinePanel();
        }

        private void RequestRadarRefresh()
        {
            resetRadarService.RequestRefresh(true);
            resetRadar = resetRadarService.Snapshot();
            RefreshInlinePanel();
        }

        private void RequestUsageRefresh()
        {
            service.RequestRefresh(settings.RefreshSeconds, true);
            UsageRefreshState current = service.RefreshState();
            usageRefreshRequested = true;
            usageRefreshTrackedAttemptUtc = current.LastAttemptStartedUtc;
            usageRefreshFeedback = String.Empty;
            usageRefreshFeedbackUntilUtc = DateTime.MinValue;
            RefreshInlinePanel();
        }

        private void UpdateUsageRefreshFeedback()
        {
            bool changed = false;
            DateTime nowUtc = DateTime.UtcNow;
            if (usageRefreshRequested)
            {
                UsageRefreshState state = service.RefreshState();
                if (!state.IsRefreshing &&
                    state.LastAttemptCompletedUtc >= usageRefreshTrackedAttemptUtc &&
                    usageRefreshTrackedAttemptUtc != DateTime.MinValue)
                {
                    usageRefreshRequested = false;
                    usageRefreshFeedback = state.LastAttemptSucceeded ? "已刷新" : "刷新失败";
                    usageRefreshFeedbackUntilUtc = nowUtc.AddSeconds(4);
                    changed = true;
                }
            }
            else if (!String.IsNullOrWhiteSpace(usageRefreshFeedback) &&
                nowUtc >= usageRefreshFeedbackUntilUtc)
            {
                usageRefreshFeedback = String.Empty;
                usageRefreshFeedbackUntilUtc = DateTime.MinValue;
                changed = true;
            }

            if (changed)
                lastRenderedText = String.Empty;
        }

        private void ApplyNotificationVisibility()
        {
            if (resetNotifyIcon != null)
                resetNotifyIcon.Visible = settings.ResetNotificationsEnabled;
        }

        private void ShowResetNotification(ResetRadarNotification notification)
        {
            if (notification == null || resetNotifyIcon == null)
                return;
            notificationSourceUrl = notification.SourceUrl ?? String.Empty;
            resetNotifyIcon.Visible = true;
            resetNotifyIcon.ShowBalloonTip(8000, notification.Title, notification.Body, ToolTipIcon.Info);
        }

        private void CheckForReleaseUpdate()
        {
            releaseUpdateService.RequestCheck();
            GitHubReleaseUpdateSnapshot update = releaseUpdateService.Snapshot();
            DateTime now = DateTime.UtcNow;
            if (manualUpdateCheckUtc.HasValue &&
                (!update.IsChecking || now - manualUpdateCheckUtc.Value >= TimeSpan.FromSeconds(22)))
            {
                manualUpdateCheckUtc = null;
                updateFeedbackUntilUtc = now.AddSeconds(5);
            }
            string version = update.UpdateAvailable ? update.LatestVersion : String.Empty;
            string label = version.Length > 0 ? "更新至 v" + version :
                manualUpdateCheckUtc.HasValue ? "检查中…" :
                now >= updateFeedbackUntilUtc ? "检查更新" :
                (update.IsChecking || !String.IsNullOrEmpty(update.LastError)) ? "检查失败，重试" : "已是最新版本";
            if (availableVersion != version || updateButtonText != label)
            {
                availableVersion = version;
                updateButtonText = label;
                lastRenderedText = String.Empty;
            }
            if (version.Length == 0)
            {
                releaseUpdateNotifyIcon.Visible = false;
                return;
            }
            string revision = version + "|" + update.ReleaseUrl;
            if (String.Equals(revision, lastReleaseUpdateRevision, StringComparison.Ordinal))
                return;

            lastReleaseUpdateRevision = revision;
            releaseUpdateNotifyIcon.Text = "QuotaBar 新版本 v" + version.Substring(0, Math.Min(32, version.Length));
            releaseUpdateNotifyIcon.Visible = true;
            releaseUpdateNotifyIcon.ShowBalloonTip(
                10000,
                "QuotaBar 有新版本",
                "发现 v" + update.LatestVersion + "，点击下载更新。",
                ToolTipIcon.Info);
        }

        private void OpenReleaseUpdate()
        {
            GitHubReleaseUpdateSnapshot update = releaseUpdateService.Snapshot();
            if (update.UpdateAvailable && !String.IsNullOrWhiteSpace(update.ReleaseUrl))
            {
                DialogResult choice = MessageBox.Show(
                    this,
                    "发现 QuotaBar v" + update.LatestVersion +
                    "。是否下载并自动安装？\r\n\r\n安装包会先通过 SHA-256 校验。",
                    "发现新版本",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);
                if (choice == DialogResult.Yes)
                {
                    string error;
                    if (UpdateInstaller.TryStartUpdate(update, out error))
                    {
                        Application.Exit();
                        return;
                    }
                    MessageBox.Show(this, error, "更新失败",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
        }

        private void OpenRadarSource()
        {
            OpenExternalUrl(ResetRadarBannerForm.ShouldShow(resetRadar)
                ? resetRadar.SourceUrl : ResetRadarService.SiteUrl);
        }

        private void OpenRadarPage()
        {
            OpenExternalUrl(ResetRadarService.SiteUrl);
        }

        private void DismissRadarBanner()
        {
            radarBannerDismissed = true;
            if (resetRadar != null && !String.IsNullOrWhiteSpace(resetRadar.EvidencePostId))
            {
                settings.DismissedRadarEventId = resetRadar.EvidencePostId;
                OverlaySettingsStore.Save(settings);
                settingsRevision = OverlaySettingsStore.GetRevision();
            }
            resetRadarBanner.HideBanner();
        }

        private void ShowRadarBanner()
        {
            radarBannerDismissed = false;
            if (!String.IsNullOrWhiteSpace(settings.DismissedRadarEventId))
            {
                settings.DismissedRadarEventId = String.Empty;
                OverlaySettingsStore.Save(settings);
                settingsRevision = OverlaySettingsStore.GetRevision();
            }
        }

        private static void OpenExternalUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !uri.IsDefaultPort || !String.IsNullOrEmpty(uri.UserInfo) ||
                !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment))
                return;
            bool isTiboStatus = String.Equals(uri.Host, "x.com", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(uri.AbsolutePath, @"^/thsottiaux/status/\d{1,30}$", RegexOptions.CultureInvariant);
            bool isRadarPage = String.Equals(uri.AbsoluteUri, ResetRadarService.SiteUrl, StringComparison.Ordinal);
            bool isGitHubRelease = GitHubReleaseUpdateService.IsAllowedReleaseUrl(uri.AbsoluteUri);
            if (!isTiboStatus && !isRadarPage && !isGitHubRelease)
                return;
            try
            {
                ProcessStartInfo start = new ProcessStartInfo(uri.AbsoluteUri);
                start.UseShellExecute = true;
                Process.Start(start);
            }
            catch
            {
            }
        }

        private void ChooseInlineColor()
        {
            using (ColorDialog dialog = new ColorDialog())
            {
                dialog.Color = Color.FromArgb(draftSettings.CustomBackgroundArgb);
                dialog.FullOpen = true;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    draftSettings.CustomBackgroundArgb = Color.FromArgb(255, dialog.Color.R, dialog.Color.G, dialog.Color.B).ToArgb();
                    draftSettings.Theme = "Custom";
                    RefreshInlinePanel();
                }
            }
        }

        private void CloseInlineSettings(bool save)
        {
            if (save && draftSettings != null)
            {
                settings = draftSettings.Clone();
                OverlaySettingsStore.Save(settings);
                settingsRevision = OverlaySettingsStore.GetRevision();
                service.RequestRefresh(settings.RefreshSeconds, true);
                ApplyNotificationVisibility();
            }
            settingsExpanded = false;
            draftSettings = null;
            RefreshInlinePanel();
        }

        private void ReloadSettingsIfChanged()
        {
            if (settingsExpanded)
                return;
            string latestRevision = OverlaySettingsStore.GetRevision();
            if (String.Equals(latestRevision, settingsRevision, StringComparison.Ordinal))
                return;

            settings = OverlaySettingsStore.Load();
            settingsRevision = latestRevision;
            lastRenderedText = String.Empty;
            lastRenderedBounds = Rectangle.Empty;
            service.RequestRefresh(settings.RefreshSeconds, true);
            ApplyNotificationVisibility();
        }

        private void RefreshInlinePanel()
        {
            lastRenderedText = String.Empty;
            lastRenderedBounds = Rectangle.Empty;
            int desiredHeight = ScalePixels(settingsExpanded ? ExpandedHeight : HeaderHeight);
            if (Height != desiredHeight)
                SetBounds(Left, Top, Width, desiredHeight, BoundsSpecified.Height);
            RenderLayered();
        }

        private static int InlineThemeIndex(string theme)
        {
            if (theme == "FrostedGlass") return 1;
            if (theme == "OrangeGradient") return 2;
            if (theme == "PinkGradient") return 3;
            if (theme == "Custom") return 4;
            if (theme == "RainbowText") return 5;
            return 0;
        }

        private static string InlineThemeName(int index)
        {
            if (index == 1) return "FrostedGlass";
            if (index == 2) return "OrangeGradient";
            if (index == 3) return "PinkGradient";
            if (index == 4) return "Custom";
            if (index == 5) return "RainbowText";
            return "NeonBlue";
        }

        private static Brush CreateDisplayTextBrush(RectangleF bounds, Color fallback, bool rainbowText)
        {
            if (!rainbowText)
                return new SolidBrush(fallback);

            RectangleF gradientBounds = new RectangleF(bounds.X, bounds.Y, Math.Max(1f, bounds.Width), Math.Max(1f, bounds.Height));
            LinearGradientBrush gradient = new LinearGradientBrush(gradientBounds,
                Color.FromArgb(255, 255, 137, 47), Color.FromArgb(255, 70, 196, 255),
                LinearGradientMode.Horizontal);
            ColorBlend blend = new ColorBlend();
            blend.Positions = new[] { 0f, 0.34f, 0.68f, 1f };
            blend.Colors = new[]
            {
                Color.FromArgb(255, 255, 137, 47),
                Color.FromArgb(255, 255, 48, 145),
                Color.FromArgb(255, 158, 75, 255),
                Color.FromArgb(255, 70, 196, 255)
            };
            gradient.InterpolationColors = blend;
            return gradient;
        }

        private static string[] BuildFontOptions(string currentFont)
        {
            System.Collections.Generic.List<string> options = new System.Collections.Generic.List<string>();
            string[] preferred = new[]
            {
                UiRendering.NormalizeFontName(currentFont),
                "Microsoft YaHei UI", "Segoe UI", "SimSun", "Arial"
            };
            foreach (string candidate in preferred)
            {
                if (!UiRendering.IsSafeTextFontName(candidate) || options.Contains(candidate))
                    continue;
                foreach (FontFamily family in FontFamily.Families)
                {
                    if (String.Equals(family.Name, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        options.Add(family.Name);
                        break;
                    }
                }
            }
            if (options.Count == 0)
                options.Add("Microsoft YaHei UI");
            return options.ToArray();
        }

        private static GraphicsPath RoundedRectangle(Rectangle rectangle, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            Rectangle arc = new Rectangle(rectangle.Location, new Size(diameter, diameter));
            path.AddArc(arc, 180, 90);
            arc.X = rectangle.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = rectangle.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = rectangle.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Rendering is handled by UpdateLayeredWindow for real per-pixel alpha.
        }

    }

    internal static class CodexWindow
    {
        public static IntPtr Find()
        {
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            if (IsCandidate(foreground))
                return foreground;

            IntPtr result = IntPtr.Zero;
            NativeMethods.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (!IsCandidate(hwnd))
                    return true;

                result = hwnd;
                return false;
            }, IntPtr.Zero);
            return result;
        }

        public static bool IsCandidate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd) ||
                !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd) ||
                NativeMethods.GetWindowText(hwnd) != "ChatGPT")
                return false;

            uint processId;
            NativeMethods.GetWindowThreadProcessId(hwnd, out processId);
            try
            {
                using (Process process = Process.GetProcessById((int)processId))
                {
                    return String.Equals(process.ProcessName, "ChatGPT", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class CacheStore
    {
        public static UsageData Load(string path)
        {
            UsageData result = new UsageData();
            if (!File.Exists(path))
                return result;
            try
            {
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int split = line.IndexOf('=');
                    if (split <= 0)
                        continue;
                    string key = line.Substring(0, split).Trim();
                    string value = line.Substring(split + 1).Trim();
                    int number;
                    long longNumber;
                    if (key == "Plan" && value.Length > 0) result.Plan = value;
                    else if (key == "ShortRemaining" && Int32.TryParse(value, out number)) result.ShortRemaining = number;
                    else if (key == "ShortWindowMinutes" && Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out longNumber)) result.ShortWindowMinutes = longNumber;
                    else if (key == "ShortReset" && value.Length > 0) result.ShortResetText = value;
                    else if (key == "WeeklyRemaining" && Int32.TryParse(value, out number)) result.WeeklyRemaining = number;
                    else if (key == "WeeklyReset" && value.Length > 0) result.WeeklyResetText = value;
                    else if (key == "RateLimitStatus" && value.Length > 0) result.RateLimitStatus = value;
                    else if (key == "AvailableResetCredits" && Int32.TryParse(value, out number)) result.AvailableResetCredits = number;
                    else if (key == "GeneralRemaining" && Int32.TryParse(value, out number)) result.WeeklyRemaining = number;
                    else if (key == "Reset" && value.Length > 0) result.WeeklyResetText = value;
                    else if (key == "ProfileTokensText" && value.Length > 0) result.ProfileTokensText = value;
                    else if (key == "LifetimeTokens" && Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out longNumber)) result.LifetimeTokens = longNumber;
                    else if (key == "UpdatedUtc")
                    {
                        DateTime updated;
                        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out updated)) result.UpdatedUtc = updated;
                    }
                }
                // Older builds persisted the previous short window even for weekly-only plans.
                if (!result.ShowShortQuota && result.ClearShortQuota())
                    Save(path, result);
            }
            catch
            {
            }
            return result;
        }

        public static void Save(string path, UsageData data)
        {
            try
            {
                string temporary = path + ".tmp";
                string[] lines = new[]
                {
                    "Plan=" + data.Plan,
                    "ShortRemaining=" + (data.ShortRemaining.HasValue ? data.ShortRemaining.Value.ToString(CultureInfo.InvariantCulture) : String.Empty),
                    "ShortWindowMinutes=" + (data.ShortWindowMinutes.HasValue ? data.ShortWindowMinutes.Value.ToString(CultureInfo.InvariantCulture) : String.Empty),
                    "ShortReset=" + data.ShortResetText,
                    "WeeklyRemaining=" + (data.WeeklyRemaining.HasValue ? data.WeeklyRemaining.Value.ToString(CultureInfo.InvariantCulture) : String.Empty),
                    "WeeklyReset=" + data.WeeklyResetText,
                    "RateLimitStatus=" + data.RateLimitStatus,
                    "AvailableResetCredits=" + (data.AvailableResetCredits.HasValue ? data.AvailableResetCredits.Value.ToString(CultureInfo.InvariantCulture) : String.Empty),
                    "ProfileTokensText=" + data.ProfileTokensText,
                    "LifetimeTokens=" + (data.LifetimeTokens.HasValue ? data.LifetimeTokens.Value.ToString(CultureInfo.InvariantCulture) : String.Empty),
                    "UpdatedUtc=" + data.UpdatedUtc.ToString("o", CultureInfo.InvariantCulture)
                };
                File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
            }
            catch
            {
            }
        }
    }

    internal static class NativeMethods
    {
        internal const int WS_EX_TRANSPARENT = 0x20;
        internal const int WS_EX_TOOLWINDOW = 0x80;
        internal const int WS_EX_LAYERED = 0x00080000;
        internal const int WS_EX_NOACTIVATE = 0x08000000;
        internal const int SW_SHOWNOACTIVATE = 4;
        internal const int GWLP_HWNDPARENT = -8;
        internal const int WM_KEYDOWN = 0x0100;
        internal const int WM_KEYUP = 0x0101;
        internal const int WM_LBUTTONDOWN = 0x0201;
        internal const int VK_RIGHT = 0x27;
        internal const int VK_ESCAPE = 0x1B;
        internal const int ATTACH_PARENT_PROCESS = -1;
        internal const int WM_NCHITTEST = 0x0084;
        internal const int HTCLIENT = 1;
        internal const int HTTRANSPARENT = -1;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT
        {
            public int X, Y;
            public POINT(int x, int y) { X = x; Y = y; }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SIZE
        {
            public int Width, Height;
            public SIZE(int width, int height) { Width = width; Height = height; }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll")]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        internal static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        internal static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out RECT value, int valueSize);
        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hWnd, int command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll")]
        internal static extern bool PostMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr screenDc, ref POINT destination,
            ref SIZE size, IntPtr sourceDc, ref POINT source, int colorKey, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
        [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
        private static extern uint GetDpiForWindowNative(IntPtr hWnd);
        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr dc, int index);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr gdiObject);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr gdiObject);
        [DllImport("kernel32.dll")]
        internal static extern bool AttachConsole(int processId);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr newLong);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern IntPtr SetWindowLong32(IntPtr hWnd, int index, IntPtr newLong);

        internal static string GetWindowText(IntPtr hWnd)
        {
            StringBuilder text = new StringBuilder(512);
            GetWindowText(hWnd, text, text.Capacity);
            return text.ToString();
        }

        internal static float GetWindowDpiScale(IntPtr hWnd)
        {
            uint dpi = 96;
            try
            {
                dpi = GetDpiForWindowNative(hWnd);
            }
            catch
            {
                IntPtr dc = IntPtr.Zero;
                try
                {
                    dc = GetDC(hWnd);
                    if (dc != IntPtr.Zero)
                    {
                        int detectedDpi = GetDeviceCaps(dc, 88);
                        if (detectedDpi > 0)
                            dpi = (uint)detectedDpi;
                    }
                }
                catch
                {
                }
                finally
                {
                    if (dc != IntPtr.Zero)
                        ReleaseDC(hWnd, dc);
                }
            }

            if (dpi < 72 || dpi > 768)
                dpi = 96;
            return dpi / 96f;
        }

        internal static bool TryGetVisibleWindowRect(IntPtr hWnd, out RECT rect)
        {
            try
            {
                return DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect,
                    Marshal.SizeOf(typeof(RECT))) == 0;
            }
            catch
            {
                rect = new RECT();
                return false;
            }
        }

        internal static void SetOwner(IntPtr hWnd, IntPtr owner)
        {
            if (IntPtr.Size == 8) SetWindowLongPtr64(hWnd, GWLP_HWNDPARENT, owner);
            else SetWindowLong32(hWnd, GWLP_HWNDPARENT, owner);
        }

        internal static void UpdateLayeredBitmap(IntPtr hWnd, Bitmap bitmap, int left, int top)
        {
            const int ULW_ALPHA = 2;
            const byte AC_SRC_OVER = 0;
            const byte AC_SRC_ALPHA = 1;

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memoryDc = CreateCompatibleDC(screenDc);
            IntPtr bitmapHandle = IntPtr.Zero;
            IntPtr previous = IntPtr.Zero;
            try
            {
                bitmapHandle = bitmap.GetHbitmap(Color.FromArgb(0));
                previous = SelectObject(memoryDc, bitmapHandle);
                POINT destination = new POINT(left, top);
                POINT source = new POINT(0, 0);
                SIZE size = new SIZE(bitmap.Width, bitmap.Height);
                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.BlendOp = AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = AC_SRC_ALPHA;
                UpdateLayeredWindow(hWnd, screenDc, ref destination, ref size, memoryDc, ref source, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(memoryDc, previous);
                if (bitmapHandle != IntPtr.Zero) DeleteObject(bitmapHandle);
                if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

    }
}
