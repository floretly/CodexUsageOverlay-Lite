using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace QuotaBar
{
    internal static class OverlayLauncherProgram
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (OverlayLauncherForm form = new OverlayLauncherForm())
            {
                if (Array.IndexOf(args, "--stop") >= 0)
                    form.StopOverlayProcesses();
                else
                    Application.Run(form);
            }
        }
    }

    internal sealed class OverlayLauncherForm : Form
    {
        private readonly string overlayPath;
        private readonly Label statusLabel;
        private readonly Timer statusTimer;
        private readonly GitHubReleaseUpdateService updateService;
        private Button updateButton;
        private bool updateCheckRequested;
        private DateTime updateCheckStartedUtc;

        public OverlayLauncherForm()
        {
            overlayPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuotaBar.exe");

            Text = "QuotaBar 控制面板";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(430, 250);
            BackColor = Color.FromArgb(245, 248, 252);

            Label title = new Label();
            title.AutoSize = false;
            title.Text = ProductInfo.Name + "   v" + ProductInfo.Version;
            title.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(28, 42, 62);
            title.Location = new Point(26, 20);
            title.Size = new Size(370, 34);

            Label description = new Label();
            description.AutoSize = false;
            description.Text = "在 Codex 顶部查看剩余额度和重置时间。\r\n切换到其他窗口时，悬浮条会自动隐藏。";
            description.Font = new Font("Microsoft YaHei UI", 9.5f);
            description.ForeColor = Color.FromArgb(80, 96, 116);
            description.Location = new Point(28, 62);
            description.Size = new Size(370, 46);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            statusLabel.Location = new Point(28, 112);
            statusLabel.Size = new Size(370, 26);

            Button startButton = CreateButton("启动悬浮条", 28, 158, 112);
            startButton.Click += delegate { StartOverlay(); };

            Button restartButton = CreateButton("重启悬浮条", 154, 158, 112);
            restartButton.Click += delegate { RestartOverlay(); };

            Button settingsButton = CreateButton("打开设置", 280, 158, 112);
            settingsButton.Click += delegate { OpenSettings(); };

            Button folderButton = CreateButton("打开目录", 28, 198, 112);
            folderButton.Click += delegate { OpenFolder(); };

            updateButton = CreateButton("检查更新", 154, 198, 112);
            updateButton.Click += delegate { CheckForUpdates(); };

            Controls.Add(title);
            Controls.Add(description);
            Controls.Add(statusLabel);
            Controls.Add(startButton);
            Controls.Add(restartButton);
            Controls.Add(settingsButton);
            Controls.Add(folderButton);
            Controls.Add(updateButton);

            updateService = new GitHubReleaseUpdateService();

            statusTimer = new Timer();
            statusTimer.Interval = 1000;
            statusTimer.Tick += delegate { UpdateStatus(); };
            statusTimer.Start();
            UpdateStatus();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && statusTimer != null)
                statusTimer.Dispose();
            if (disposing && updateService != null)
                updateService.Dispose();
            base.Dispose(disposing);
        }

        private static Button CreateButton(string text, int left, int top, int width)
        {
            Button button = new Button();
            button.Text = text;
            button.Font = new Font("Microsoft YaHei UI", 9f);
            button.Location = new Point(left, top);
            button.Size = new Size(width, 32);
            button.FlatStyle = FlatStyle.System;
            return button;
        }

        private void StartOverlay()
        {
            if (!EnsureOverlayExists())
                return;
            if (IsOverlayRunning())
            {
                UpdateStatus();
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = overlayPath,
                    WorkingDirectory = Path.GetDirectoryName(overlayPath),
                    UseShellExecute = true
                });
                UpdateStatus();
            }
            catch (Exception exception)
            {
                ShowError("启动悬浮条失败", exception);
            }
        }

        private void RestartOverlay()
        {
            if (!EnsureOverlayExists())
                return;

            try
            {
                StopOverlayProcesses();
                StartOverlay();
            }
            catch (Exception exception)
            {
                ShowError("重启悬浮条失败", exception);
            }
        }

        private void OpenSettings()
        {
            if (!EnsureOverlayExists())
                return;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = overlayPath,
                    Arguments = "--settings",
                    WorkingDirectory = Path.GetDirectoryName(overlayPath),
                    UseShellExecute = true
                });
            }
            catch (Exception exception)
            {
                ShowError("打开设置失败", exception);
            }
        }

        private void OpenFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.GetDirectoryName(overlayPath),
                    UseShellExecute = true
                });
            }
            catch (Exception exception)
            {
                ShowError("打开目录失败", exception);
            }
        }

        private bool EnsureOverlayExists()
        {
            if (File.Exists(overlayPath))
                return true;
            MessageBox.Show(this,
                "找不到 QuotaBar.exe。请重新安装 QuotaBar。",
                "文件不存在", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private bool IsOverlayRunning()
        {
            Process[] overlays = Process.GetProcessesByName(ProductInfo.Name);
            try
            {
                foreach (Process overlay in overlays)
                {
                    try
                    {
                        if (!overlay.HasExited && IsCurrentOverlay(overlay))
                            return true;
                    }
                    catch
                    {
                    }
                }
                return false;
            }
            finally
            {
                foreach (Process overlay in overlays)
                    overlay.Dispose();
            }
        }

        private bool IsCurrentOverlay(Process overlay)
        {
            try
            {
                return String.Equals(overlay.MainModule.FileName, overlayPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal void StopOverlayProcesses()
        {
            Process[] overlays = Process.GetProcessesByName(ProductInfo.Name);
            try
            {
                foreach (Process overlay in overlays)
                {
                    try
                    {
                        if (!overlay.HasExited && IsCurrentOverlay(overlay))
                        {
                            overlay.CloseMainWindow();
                            if (!overlay.WaitForExit(1500) && !overlay.HasExited)
                                overlay.Kill();
                        }
                    }
                    catch
                    {
                        // A process that already exited needs no further action.
                    }
                }
            }
            finally
            {
                foreach (Process overlay in overlays)
                    overlay.Dispose();
            }
        }

        private void UpdateStatus()
        {
            bool running = IsOverlayRunning();
            statusLabel.Text = running ? "● 悬浮条运行中" : "○ 悬浮条未运行";
            statusLabel.ForeColor = running ? Color.FromArgb(23, 139, 78) : Color.FromArgb(120, 92, 40);
            if (Visible && !updateCheckRequested)
            {
                updateService.RequestCheck();
                GitHubReleaseUpdateSnapshot current = updateService.Snapshot();
                if (current.UpdateAvailable)
                    statusLabel.Text += "     可更新至 v" + current.LatestVersion;
            }
            PollUpdateCheck();
        }

        private void CheckForUpdates()
        {
            if (updateCheckRequested)
                return;

            updateCheckRequested = true;
            updateCheckStartedUtc = DateTime.UtcNow;
            updateButton.Enabled = false;
            updateButton.Text = "检查中...";
            updateService.RequestCheck(true);
        }

        private void PollUpdateCheck()
        {
            if (!updateCheckRequested)
                return;

            GitHubReleaseUpdateSnapshot update = updateService.Snapshot();
            bool pending = update.IsChecking || !update.LastCheckedUtc.HasValue ||
                update.LastCheckedUtc.Value < updateCheckStartedUtc;
            if (pending && DateTime.UtcNow - updateCheckStartedUtc < TimeSpan.FromSeconds(22))
                return;

            updateCheckRequested = false;
            updateButton.Enabled = true;
            updateButton.Text = "检查更新";
            if (pending || !String.IsNullOrWhiteSpace(update.LastError))
            {
                MessageBox.Show(this, pending ? "检查超时，请稍后重试。" : update.LastError, "检查更新失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!update.UpdateAvailable)
            {
                MessageBox.Show(this, "当前已经是最新版本 v" + GitHubReleaseUpdateService.CurrentVersion + "。",
                    "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            DialogResult choice = MessageBox.Show(
                this,
                "发现 QuotaBar v" + update.LatestVersion + "。是否下载并自动安装？\r\n\r\n安装包会先通过 SHA-256 校验。",
                "发现新版本",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (choice != DialogResult.Yes)
                return;

            string error;
            if (!UpdateInstaller.TryStartUpdate(update, out error))
            {
                MessageBox.Show(this, error, "更新失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            Application.Exit();
        }

        private void ShowError(string title, Exception exception)
        {
            MessageBox.Show(this, exception.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            UpdateStatus();
        }
    }
}
