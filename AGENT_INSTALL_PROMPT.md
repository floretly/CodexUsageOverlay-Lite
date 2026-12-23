# 安装或升级 QuotaBar

请在当前用户的 Windows 10 或 11 系统上安装 [QuotaBar](https://github.com/floretly/QuotaBar)，并验证它能读取 Codex 的额度状态。

1. 从 [GitHub 最新正式版](https://github.com/floretly/QuotaBar/releases/latest) 通过 HTTPS 下载 `QuotaBar-Setup-<版本号>.exe` 和同一版本的 `SHA256SUMS.txt`。按完整文件名匹配校验记录，用 `Get-FileHash -Algorithm SHA256` 核对下载文件。记录缺失或不一致时停止安装。
2. 运行已验证的安装程序。若已安装 Codex Usage Overlay Lite v1.0.18 或更早版本，请用 QuotaBar 安装包覆盖升级一次。旧版无法通过原地址识别新仓库的更新。保留用户设置，允许安装器关闭旧额度条，保持 Codex 运行。
3. 通过 QuotaBar 控制面板的“打开目录”确认实际路径。v1.0.20 起，安装器会将已登记的默认程序目录从 `%LOCALAPPDATA%\Programs\Codex Usage Overlay Lite` 迁入 `%LOCALAPPDATA%\Programs\QuotaBar`，保留自定义路径。如果出现目标目录冲突，保留两处文件并报告。确认桌面和登录自启快捷方式指向实际目录。若额度条尚未运行，请启动该目录中的 `QuotaBar.exe`，打开并聚焦 Codex 窗口。
4. 在该目录运行 `.\QuotaBar.exe --snapshot`，等诊断完成后读取 `%LOCALAPPDATA%\QuotaBar\snapshot.txt`。诊断结果只报告 `CodexWindow`、`DataSource` 和 `Error`。若使用缓存，请说明实时连接尚未验证。

无需更改 Windows 安全策略或修改 Codex 主程序。不要直接读取或修改 `~/.codex/auth.json`，不要上传会话、对话正文、邮箱、令牌或其他账户数据。若 Codex CLI 未登录，请用户本人在 Codex 中登录或运行 `codex login --device-auth` 完成授权。不要索取或代填密码、令牌、设备码或验证码。
