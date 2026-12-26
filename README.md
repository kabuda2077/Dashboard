# Dashboard

[简体中文](README.md) | [English](README.en.md) | [官网](https://kabuda2077.github.io/Dashboard/)

**面向 Windows 的 mihomo / sing-box 桌面管理面板**。沿用已有的核心程序和配置文件，在桌面窗口中启停和切换核心、诊断网络、选择节点并查看实时流量。

> Dashboard 是本地核心管理工具。发行包不包含代理核心、节点或配置文件，也不提供订阅和网络接入服务。请遵守所在国家或地区的法律法规。

- **最新版本**：[Releases](https://github.com/kabuda2077/Dashboard/releases)
- **支持核心**：`mihomo`、启用 Clash API 的 `sing-box`
- **运行平台**：Windows x64

---

## 快速开始

### 运行环境

- **Windows x64**
- **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)**

### 安装与使用

1. 从 [Releases](https://github.com/kabuda2077/Dashboard/releases) 下载压缩包，完整解压后运行 `Dashboard.exe`。
2. 自备 `mihomo` 或启用 Clash API 的 `sing-box` 可执行文件及配置文件（发布包不包含代理核心与用户配置）。
3. 首次启动且程序目录中未检测到现成核心与配置时，会弹出初始配置向导，选择核心类型、可执行文件与配置文件后点击 **保存并启动** 即可进入 **核心（Core）** 页面使用；后续也可随时在 **核心** 页面调整或切换核心。

> **配置读取说明**
> - 程序会直接从所选配置文件读取 API 地址与密钥（`mihomo` 读取 `external-controller` / `secret`，`sing-box` 读取 `experimental.clash_api.external_controller` / `secret`），无需在界面重复填写；如需修改，直接编辑配置文件即可。
> - 启动核心需要管理员权限时会弹出 UAC 确认；请使用**当前 Windows 账户**授权，跨账户授权会被拒绝并保留当前窗口。

---

## 主要功能

- **双核心管理**：独立保存 `mihomo` 与 `sing-box` 路径，支持启动、停止、重启、重载配置与防误触切换核心，内置主流内核版本更新检测与官方 `mihomo` 在线升级，并可查看当前下载速度前四的连接与实时核心输出日志（自动隐藏密钥）。
- **核心页网络诊断**：内置延迟测速（8 个国内外目标站点，多次采样取中位数）、分流检测（通过当前核心已有本地代理入站检测最终出口或直连，不修改配置文件）以及国内外出口 IP 与归属查询，支持一键隐私遮挡。
- **日常代理面板**：包含 **代理**、**概览**（流量/速率/内存图表、机场流量、连接拓扑、连接历史、规则命中统计）、**连接**、**日志** 和 **规则** 页面。
- **桌面驻留与自适应体验**：支持系统托盘图标与菜单深浅色自适应（菜单跟随界面主题并支持快捷启停内核）、关闭窗口缩至托盘并在空闲后自动释放界面资源以降低后台占用、开机自启（通过计划任务免开机 UAC 弹窗）、按屏幕缩放自适应尺寸并记忆窗口位置与最大化状态。
- **独立设置与双语界面**：提供带分类导航与搜索的设置页，支持自定义主题、背景图片、字体（`MiSans` / `SystemUI`）、快捷键与本地 JSON 偏好导入/导出；界面、原生提示窗与托盘菜单统一支持简体中文与英文。

> **诊断说明**：延迟测速反映的是 HTTP 请求耗时，不等同于 ICMP Ping；分流检测结果仅代表该次探测连接的实际走向，不代表全部应用或网站解锁状态。

---

## 更新方式

1. 从系统托盘**完全退出** Dashboard。
2. 解压新版本覆盖原目录即可，无需删除 `settings.json`、核心程序、配置文件或 `resources/webview/`；已保存的界面偏好与历史记录会自动保留。

---

## 注意事项与排查

- **不占用本地端口**：界面通过内置方式加载，不监听额外本地端口，不会与其他程序产生端口冲突。
- **设置文件保护**：若 `settings.json` 损坏或格式异常，程序会保留原文件并弹窗提示路径，不会自动覆盖。
- **sing-box TUN**：`sing-box` 的 TUN 状态在核心页仅作只读展示，不会在运行时改写你的配置文件。
- **日志与启动参数**：
  - 运行日志位于 `resources/logs/dashboard.log`，崩溃日志位于 `resources/logs/crash.log`。
  - 如需详细排查日志，可使用 `Dashboard.exe --diagnostic-log` 启动。
  - 正式版默认关闭内置开发者工具与浏览器快捷键；调试界面时可使用 `Dashboard.exe --enable-devtools` 临时开启。

---

## 开发与许可

- 开发约定、架构边界与构建入口见 [docs/development.md](docs/development.md)。
- 上游同步流程见 [docs/upstream.md](docs/upstream.md)。
- Dashboard 采用 [MIT 许可](LICENSE)。代理面板基于 [zashboard](https://github.com/Zephyruso/zashboard)（[MIT © 2024 Zephyruso](dashboard-src/LICENSE)）。从 v3.2.8 起，发行包在 `resources/dashboard/THIRD_PARTY_NOTICES.md` 中附有上游许可全文。
