# Monitorian-OSD

Lightweight Windows desktop tool to adjust monitor brightness directly by scrolling over the system tray icon, with a native Windows 11-style floating OSD — an enhanced fork of [emoacht/Monitorian](https://github.com/emoacht/Monitorian).

<p>
  <img src="Images/Screenshot_osd_dark.png" alt="Win11 Brightness OSD (Dark)" width="270">&nbsp;&nbsp;
  <img src="Images/Screenshot_osd_light.png" alt="Win11 Brightness OSD (Light)" width="270">&nbsp;&nbsp;
  <img src="Images/Screenshot_osd_multi.png" alt="Win11 Brightness OSD (Multi-Monitor)" width="270">
</p>

## Why Monitorian-OSD?

| Feature | Official Monitorian | Twinkle Tray | **Monitorian-OSD** |
| :--- | :---: | :---: | :---: |
| Tray-icon hover mouse-wheel scroll | Hidden `/iconwheel` flag | Yes | **Enabled by default** |
| Native tray icon drag & reorder | Blocked under `/iconwheel` | Yes | **100% native** |
| Floating Brightness OSD on scroll | No | Popup flyout | **Win11 non-activating OSD** |
| Idle global mouse hook (`WH_MOUSE_LL`) | None | Always active | **None (auto-unhooks in 800 ms)** |
| Typical RAM footprint | ~55–100 MB (WPF) | ~400–500 MB (Electron) | **~55–100 MB (WPF)** |

## Enhancements over Upstream

- **Tray-icon scroll enabled by default**: Hover over the Monitorian tray icon and scroll your mouse wheel to adjust brightness immediately (±5% per notch). Pass `/noiconwheel` if you want to disable it.
- **On-demand wheel-only mouse hook (zero gaming impact)**: Replaces upstream's experimental transparent overlay window (which intercepts `WM_LBUTTONDOWN` and prevents dragging the tray icon) with a wheel-only `WH_MOUSE_LL` hook that attaches only when hovering over the Monitorian tray icon and automatically unhooks **800 ms** after the cursor leaves. Zero background hook overhead — safe and stutter-free even with 4000 Hz / 8000 Hz gaming mice.
- **Windows 11-style floating Brightness OSD**: Compact, DPI-aware floating card right above the tray icon with sun icon, accent-colored progress bar, and tabular percentage readout (`0`–`100`). Uses `WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW` so it never steals focus, never blocks clicks, never shows in Alt+Tab, follows system Dark/Light theme and accent color, and fades out smoothly 1.5 s after scrolling stops.
- **Refreshed Fluent Sun tray icon & Win11 UI polish**: Crisp multi-DPI (16–256 px) Windows 11 Fluent Sun tray icons for both Dark and Light taskbars, paired with `Segoe UI Variable` / `Microsoft YaHei UI` ClearType typography, rounded menu hover pills, and smooth rounded checkmarks.
- **Portable .NET 8 SDK build & automated GitHub Releases**: Converted projects to SDK-style `net48` so you can build locally with `dotnet build` (no Visual Studio required) and get automated portable ZIP builds via GitHub Actions.

## Download & Quick Start

1. Download the latest portable ZIP from [Releases](https://github.com/JohnZhangzz/Monitorian-OSD/releases/latest).
2. Extract and run `Monitorian.exe`.
3. Drag the Monitorian icon out of the Windows 11 overflow area (`^`) onto the taskbar, hover over it, and scroll to adjust brightness.
4. Right-click the tray icon and check **Start on sign in** if you want it to run automatically at login.

### Requirements
- Windows 10 / Windows 11 (.NET Framework 4.8, preinstalled on Windows 10/11)
- External monitors must have **DDC/CI** enabled in their OSD menu.

## Build from Source

Requires [.NET 8 SDK](https://dotnet.microsoft.com/download) on Windows (Visual Studio is not required):

```powershell
dotnet build Source/Monitorian/Monitorian.csproj -c Release
```

Output binaries are generated in `Source/Monitorian/bin/Release/net48/`.

## 中文简介

**Monitorian-OSD** 是基于开源原生 WPF 亮度调节工具 [emoacht/Monitorian](https://github.com/emoacht/Monitorian) 的轻量增强分支，适合想替代高内存占用（400–500 MB）Electron 工具（如 Twinkle Tray）的 Windows 10/11 用户：

- **默认开启托盘悬停滚轮调亮度**：鼠标移到右下角托盘图标上直接滚动即可调节显示器亮度（如需关闭可加启动参数 `/noiconwheel`）。
- **不挡图标拖动 & 空闲零钩子开销**：移除了原版实验开关中会拦截托盘拖动的透明置顶窗，改为**按需动态挂载的纯滚轮过滤 `WH_MOUSE_LL` 钩子**——仅在鼠标悬停图标时启用，离开图标 **800 ms** 后自动彻底卸载，平时办公或使用 4K/8K 高回报率游戏鼠标时 **0 Hook、0 额外 CPU 开销**。
- **Win11 风格无焦点亮度小浮窗**：滚轮调节时在托盘上方弹出高 DPI 适配的圆角进度条与数值浮窗，自动跟随系统深/浅色主题与强调色，不抢焦点、鼠标穿透、不进 Alt+Tab，停滚 1.5 秒自动平滑淡出。
- **Win11 Fluent 太阳托盘图标 & 菜单字体升级**：重绘全分辨率（16–256 px）深/浅色极简小太阳托盘图标，并将右键菜单与主面板全面升级为 `Segoe UI Variable` / `Microsoft YaHei UI` ClearType 清晰字体、圆角悬停高亮与更舒展的排版间距。
- **开箱即用**：前往 [Releases](https://github.com/JohnZhangzz/Monitorian-OSD/releases/latest) 下载便携版 `.zip`，解压运行 `Monitorian.exe` 即可（右键图标可勾选开机自启）。

## Upstream & License

All core monitor discovery, DDC/CI, WMI, and UI foundations are created by [@emoacht](https://github.com/emoacht) in [emoacht/Monitorian](https://github.com/emoacht/Monitorian). For full upstream documentation, DDC/CI troubleshooting, and Microsoft Store add-ons, please refer to the upstream repository.

Licensed under the [MIT License](LICENSE.txt) (`Copyright (c) 2017 emoacht`).
