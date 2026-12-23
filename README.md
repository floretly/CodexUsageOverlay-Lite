# QuotaBar

**在 Windows 的 Codex 窗口顶部查看剩余额度和重置时间。** 移动窗口、最大化或切换显示器时，额度条会跟着移动。切换到其他应用时，它会自动隐藏。

[下载 QuotaBar v1.0.19](https://github.com/floretly/QuotaBar/releases/download/v1.0.19/QuotaBar-Setup-1.0.19.exe) · [SHA-256 校验文件](https://github.com/floretly/QuotaBar/releases/download/v1.0.19/SHA256SUMS.txt) · [全部版本](https://github.com/floretly/QuotaBar/releases)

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
2. 运行 `QuotaBar-Setup-1.0.19.exe`。安装程序只为当前用户安装，创建桌面和登录时自动启动的快捷方式，无需管理员权限。
3. 启动 QuotaBar，点击 Codex 窗口。多窗口时，额度条跟随当前获得焦点的窗口。

**从 Codex Usage Overlay Lite v1.0.18 或更早版本升级**时，请从 [QuotaBar 发布页](https://github.com/floretly/QuotaBar/releases/latest) 手动下载并覆盖安装一次。旧版只识别原仓库地址。升级会沿用原安装目录，首次启动时自动迁移旧版设置和缓存。此后 QuotaBar 从新仓库检查更新。

全新安装的程序默认位于 `%LOCALAPPDATA%\Programs\QuotaBar`。在桌面打开 **QuotaBar 控制面板**，可以启动或重启额度条、打开设置、查看安装目录及检查更新。发现新版本后，确认更新才会下载安装包。QuotaBar 会核对同一版本的 SHA-256 校验值，校验失败时停止安装。

## 日常使用

| 操作 | 效果 |
| --- | --- |
| 点击右侧齿轮 | 展开设置，调整字体、字号、主题和自动刷新间隔，点击“保存”生效 |
| 点击雷达状态 | 重新查看当前可用的重置提醒 |
| 关闭提醒卡片 | 记住已关闭的公告，出现新公告时再提示 |
| 右键点击额度数字所在区域 | 退出 QuotaBar，Codex 继续运行 |

字号默认为 8.5 pt，可在 7.5–11 pt 之间以 0.5 pt 调整。自动刷新默认为 15 秒，可设为 5–3600 秒。外观支持荧光蓝、磨砂、渐变橙、渐变粉、彩字和自定义颜色。

![QuotaBar 展开的设置面板，展示字体、外观、刷新间隔和重置雷达设置](docs/images/themes/neon-blue-expanded.png)

重置雷达使用 [Codex Runway](https://www.codexrunway.com/zh.html) 的非官方公开公告，支持 Windows 通知。公告时间供参考，具体额度和重置时间以账户返回的数据为准。雷达离线时，个人额度仍可独立刷新。

## 连接排查

### 顶部没有显示额度条

在控制面板中确认 QuotaBar 正在运行，再还原并点击 Codex 窗口。最小化或切换到其他应用后，额度条会隐藏，后台仍会刷新缓存。

### 额度没有更新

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
- 版本检查访问 GitHub，重置雷达读取 Codex Runway 的公开信息。QuotaBar 无需修改 Codex 主程序或 Windows 安全策略。

## 部署和开发

可在下载目录中执行静默安装。

```powershell
.\QuotaBar-Setup-1.0.19.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS
```

如需从源码构建，在仓库根目录运行测试与构建脚本。脚本使用 Windows 自带的 .NET Framework 编译器。

```powershell
powershell.exe -NoProfile -File .\test.ps1
powershell.exe -NoProfile -File .\build.ps1
```

构建产物为 `bin\QuotaBar.exe` 和 `bin\QuotaBarLauncher.exe`。使用 Inno Setup 编译 `installer.iss` 可生成安装包。发布时同步更新版本号、构建产物和下载链接，向同一 GitHub Release 上传安装包与 `SHA256SUMS.txt`。

## 许可证和来源

QuotaBar 基于上游 Codex Usage Overlay 修改，按 GNU Affero General Public License v3.0 发布。重置雷达部分逻辑改编自 [Codex Runway](https://github.com/Licoy/codex-runway)。再分发时请保留 [LICENSE](LICENSE) 和 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
