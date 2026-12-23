# QuotaBar 显示与交互检查

## 预览基准

使用 100% 缩放、8.5 pt 字号，检查 720 × 30 逻辑像素的收起状态。预览使用固定示例值，不依赖登录账户。窗口宽度受限或显示器缩放变化时，还需在 Codex 窗口中检查实际布局。

| 主题 | 收起状态 | 设置面板 |
| --- | --- | --- |
| 荧光蓝 | [额度条](docs/images/themes/neon-blue-collapsed.png) | [面板](docs/images/themes/neon-blue-expanded.png) |
| 磨砂 | [额度条](docs/images/themes/frosted-glass-collapsed.png) | [面板](docs/images/themes/frosted-glass-expanded.png) |
| 渐变橙 | [额度条](docs/images/themes/orange-gradient-collapsed.png) | [面板](docs/images/themes/orange-gradient-expanded.png) |
| 渐变粉 | [额度条](docs/images/themes/pink-gradient-collapsed.png) | [面板](docs/images/themes/pink-gradient-expanded.png) |
| 彩字 | [额度条](docs/images/themes/rainbow-text-collapsed.png) | [面板](docs/images/themes/rainbow-text-expanded.png) |

在仓库根目录构建后，用以下命令导出预览。

```powershell
Start-Process -FilePath .\bin\QuotaBar.exe -ArgumentList '--export-theme-previews=docs\images\themes' -WorkingDirectory (Get-Location).Path -WindowStyle Hidden -Wait
```

## 布局与套餐切换

- Plus 的信息顺序为 5 小时额度、周额度、重置券、累计 Token、雷达状态、设置齿轮。两组额度各自显示对应的重置时间。
- Pro 和 Pro Lite 的第一项为周额度。5 小时标签、百分比、时间和相邻分隔线应同时消失。其余内容重新居中，并保留轻微向右的视觉校正。
- 在周额度保持相同的情况下切换套餐，确认仍会重新绘制。切回 Plus 后，旧账户的短周期数字和重置时间不应重现。
- 标签使用常规字重，关键数值加粗。各组共用一条基线，分隔线粗细和间距一致，外层背景透明。
- 设置齿轮在鼠标离开后保持可见。切换套餐、调整字号、跨显示器移动窗口后，检查齿轮、雷达和主额度区域的点击位置是否跟随内容移动。
- 右键点击主额度区域只退出 QuotaBar。点击雷达状态可重新打开当前有效的[提醒卡片](docs/images/themes/reset-radar-banner.png)，关闭时检查[关闭按钮状态](docs/images/themes/reset-radar-banner-close.png)。

## 主题回归记录

早期纯文本布局为各项数据单独指定颜色，导致“外观”和自定义颜色无法控制整行。后续修复让标题栏统一使用主题的 `textColor` 和 `CreateDisplayTextBrush`，同时从主题颜色派生分隔线和交互高亮。

此前的五种预设对比确认了单色主题整行换色，彩字主题从橙、粉、紫连续过渡到蓝色。复查时需另外选择自定义颜色，覆盖普通文字、加粗数值、雷达圆点、分隔线和交互高亮。可用 `test.ps1` 检查渲染、点击行为、套餐切换与旧缓存清理。
