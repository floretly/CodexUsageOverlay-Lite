# QuotaBar

**在 Windows 的 Codex 窗口顶部查看剩余额度和重置时间。** 移动窗口、最大化或切换显示器时，额度条会跟着移动。切换到其他应用时，它会自动隐藏。

[下载 QuotaBar v1.0.22](https://github.com/floretly/QuotaBar/releases/download/v1.0.22/QuotaBar-Setup-1.0.22.exe) · [SHA-256 校验文件](https://github.com/floretly/QuotaBar/releases/download/v1.0.22/SHA256SUMS.txt) · [全部版本](https://github.com/floretly/QuotaBar/releases)

![QuotaBar 彩字主题预览，依次显示 5 小时额度、周额度、重置券、累计 Token 和重置雷达](docs/images/themes/rainbow-text-collapsed.png)

## 看懂额度条

百分比表示**剩余**额度，旁边是对应的本地重置时间。QuotaBar 根据 Codex 返回的套餐调整显示内容。

| 套餐 | 5 小时额度 | 周额度 |
| --- | --- | --- |
| Plus | 剩余百分比和重置时间 | 剩余百分比和重置时间 |
| Pro、Pro Lite | 隐藏 | 剩余百分比和重置时间 |

从 Plus 切换到 Pro 或 Pro Lite 后，QuotaBar 会清除旧的 5 小时数值和重置时间，并重新居中。切回 Plus 后，5 小时栏会随新数据恢复。重置券数量、累计 Token 和重置雷达在两种布局中都保留。

![Pro 和 Pro Lite 的周额度布局](docs/images/themes/rainbow-text-weekly.png)

## 安装和升级

1. 在 Windows 10 或 11 上打开 Codex 桌面应用并登录。QuotaBar 使用本机 Codex CLI 的 `app-server` 接口读取用量，需要可用的 CLI 和 .NET Framework 4.x。
2. 运行 `QuotaBar-Setup-1.0.22.exe`。安装程序只为当前用户安装，创建桌面和登录时自动启动的快捷方式，无需管理员权限。
3. 启动 QuotaBar，点击 Codex 窗口。多窗口时，额度条跟随当前获得焦点的窗口。

**正在使用 QuotaBar v1.0.19** 的用户可以打开桌面的 **QuotaBar 控制面板 → 检查更新**，或点击系统更新通知。v1.0.18 及更早版本只识别原仓库地址，需要从 [QuotaBar 发布页](https://github.com/floretly/QuotaBar/releases/latest) 手动下载并覆盖安装一次。

从 v1.0.20 起，安装器会将已登记的默认安装目录 `%LOCALAPPDATA%\Programs\Codex Usage Overlay Lite` 迁至 `%LOCALAPPDATA%\Programs\QuotaBar`，同步更新桌面、开始菜单、登录自启和卸载路径。自定义安装目录保持不变。设置和缓存会保留，无法识别的文件留在原处。如果迁移目标已有文件，安装器会停止，请先检查并备份冲突文件。

### 如何收到更新提醒

从 v1.0.20 起，额度条启动时会检查 GitHub 最新正式版，此后每 30 分钟检查一次，失败后 5 分钟重试。发现新版本时，Windows 会尝试发送通知，齿轮旁会出现红点。即使错过通知，也可以打开齿轮，点击底部的 **更新至 v…**，或在 **QuotaBar 控制面板** 中检查更新。

确认更新后，QuotaBar 会下载安装包并核对同一版本的 SHA-256 校验值。校验通过后会安装并重新启动额度条，校验失败时会停止安装。

## 日常使用

| 操作 | 效果 |
| --- | --- |
| 点击右侧齿轮 | 展开设置，调整字体、字号、主题和自动刷新间隔，点击“保存”生效 |
| 点击雷达与齿轮之间的 ↻ | 立即刷新个人额度。绿色对勾表示成功，红色感叹号表示失败，4 秒后恢复刷新图标 |
| 点击齿轮面板里的“刷新额度” | 立即读取当前账户额度，无需等待自动刷新或点击保存 |
| 点击雷达状态 | 有活动公告时重新打开提醒卡片，其他时候立即检测或重连 |
| 关闭提醒卡片 | 记住已关闭的公告，出现新公告时再提示 |
| 右键点击额度数字所在区域 | 退出 QuotaBar，Codex 继续运行 |

字号默认为 8.5 pt，可在 7.5–11 pt 之间以 0.5 pt 调整。顶部文字和图标会按字号与屏幕缩放自动对齐。窗口变窄时会先收紧间距，保留刷新与设置按钮的点击区域。自动刷新默认为 15 秒，可设为 5–3600 秒。外观支持荧光蓝、磨砂、渐变橙、渐变粉、彩字和自定义颜色。

![QuotaBar 展开的设置面板，展示字体、外观、刷新间隔、刷新额度按钮和重置雷达设置](docs/images/themes/neon-blue-expanded.png)

重置雷达读取 [Did Codex Reset](https://didcodexreset.com/zh.html) 的非官方公开公告，支持 Windows 通知。公告时间供参考，具体额度和重置时间以账户返回的数据为准。雷达离线时，个人额度仍可独立刷新。

### 雷达离线时如何重连

点击顶部的 **雷达离线**，或打开齿轮设置，在重置雷达一栏点击 **立即重连**。检测中重复点击不会发起并行请求。恢复后会显示 **雷达在线** 或当前公告，设置中可查看检测时间。雷达在线且没有公告，表示当前没有可用的全局重置信号。

雷达正常时每 10 分钟检查一次。连接失败后，后台会在 30 秒后自动重试，Windows 报告网络恢复时会提前重试。设置中会显示下次重试时间。若显示 **源站异常**、**公告过期** 或 **数据异常**，表示上游监测异常、公告源超过 30 小时未成功检查或返回内容未通过校验。程序会继续重试，不会用旧缓存发出重置通知。

## 连接排查

### 顶部没有显示额度条

在控制面板中确认 QuotaBar 正在运行，再还原并点击 Codex 窗口。最小化或切换到其他应用后，额度条会隐藏，后台仍会刷新缓存。

### 额度没有更新

点击雷达右侧的 **↻**，或打开 **齿轮 → 刷新额度**。读取期间顶部图标转动，设置面板里的按钮显示“刷新中…”，结束后显示“已刷新”或“刷新失败”，4 秒后恢复。正在自动刷新时手动点击，会共用当前请求。首次读取失败后会重建本地 Codex 连接并重试一次，仍然失败则保留上次可信的额度。个人额度刷新与重置雷达的“立即重连”互相独立。

从 QuotaBar 控制面板打开安装目录，在该目录启动 PowerShell 并运行诊断。

```powershell
Start-Process -FilePath .\QuotaBar.exe -ArgumentList '--snapshot' -Wait -WindowStyle Hidden
Get-Content -LiteralPath "$env:LOCALAPPDATA\QuotaBar\snapshot.txt" -Encoding UTF8
```

| 诊断字段 | 含义 |
| --- | --- |
| `CodexWindow=found` | 已找到 Codex 窗口 |
| `DataSource=Codex CLI app-server` | 本次成功读取实时数据 |
| `DataSource=缓存` | 本次未取得实时数据，显示上一次可信结果或等待首次刷新 |
| `Error=present` | 本次读取出现错误，请检查 CLI 登录状态、路径和网络 |
| `Error=none` | 本次未报告错误 |

### 电脑上有多个 Codex CLI

用 PowerShell 查看可从命令行调用的 CLI 和用户指定的路径。随桌面应用安装的 CLI 也可能位于 `PATH` 之外。

```powershell
Get-Command codex.exe,codex.cmd -All -ErrorAction SilentlyContinue
[Environment]::GetEnvironmentVariable("CODEX_CLI_PATH", "User")
```

需要指定版本时，将用户环境变量 `CODEX_CLI_PATH` 设为实际的 `codex.exe` 或 `codex.cmd` 完整路径，再重新打开控制面板并重启 QuotaBar。该变量只存放路径。若 CLI 尚未登录，请本人在 Codex 中完成登录，或使用已安装的 CLI 进行设备授权。

```powershell
codex login --device-auth
```

## 数据和隐私

- 设置和额度缓存保存在 `%LOCALAPPDATA%\QuotaBar` 中，分别为 `settings.ini` 和 `usage-cache.ini`。后者含有用量数据，请勿公开分享。
- QuotaBar 通过本机 CLI 请求账户及用量信息，不直接读写 `~/.codex/auth.json`，不扫描会话目录，也不上传对话正文、邮箱、密码、令牌或设备授权信息。
- `--snapshot` 诊断报告只包含窗口状态、数据来源和错误标记。提交问题时只需附上这三项和程序版本。
- 版本检查访问 GitHub，重置雷达读取 Did Codex Reset 的公开信息。QuotaBar 无需修改 Codex 主程序或 Windows 安全策略。

## 部署和开发

可在下载目录中执行静默安装。

```powershell
.\QuotaBar-Setup-1.0.22.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS
```

如需从源码构建，在仓库根目录运行测试与构建脚本。脚本使用 Windows 自带的 .NET Framework 编译器。

```powershell
powershell.exe -NoProfile -File .\test.ps1
powershell.exe -NoProfile -File .\build.ps1
```

构建产物为 `bin\QuotaBar.exe` 和 `bin\QuotaBarLauncher.exe`。使用 Inno Setup 编译 `installer.iss` 可生成安装包。发布时同步更新版本号、构建产物和下载链接，在同一 GitHub Release 中附上 `QuotaBar-Setup-<版本号>.exe` 与 `SHA256SUMS.txt`，使用 `v主版本.次版本.修订号` 标签并标记为 Latest 正式版。仅推送提交或标签不会触发客户端更新提示。

## 许可证和来源

QuotaBar 基于上游 Codex Usage Overlay 修改，按 GNU Affero General Public License v3.0 发布。重置雷达部分逻辑改编自 [Codex Runway](https://github.com/Licoy/codex-runway)。再分发时请保留 [LICENSE](LICENSE) 和 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
