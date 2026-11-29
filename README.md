# Dashboard

[简体中文](README.md) | [English](README.en.md)

**面向 Windows x64 的极简 mihomo / sing-box 桌面核心管家与代理管理面板**，内嵌裁剪适配的 [zashboard](https://github.com/Zephyruso/zashboard)（`v3.30.0`）。由本地 .NET 10 宿主管理核心进程、托盘与系统驻留，前端提供代理切换、实时连接与统计、规则与日志、独立设置页以及核心页网络诊断。

- **最新版本**：[Releases](https://github.com/kabuda2077/Dashboard/releases)
- **支持核心**：`mihomo`、启用 Clash API 的 `sing-box`
- **运行平台**：Windows x64

---

## 快速开始

### 运行环境

使用前请确保系统已安装：

- **Windows x64**
- **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)**

### 安装与配置

1. 从 [Releases](https://github.com/kabuda2077/Dashboard/releases) 下载压缩包，完整解压后运行 `Dashboard.exe`。
2. 自备 `mihomo` 或启用 Clash API 的 `sing-box` 可执行文件与配置文件（发布包不包含代理核心及用户配置）。
3. 在 **核心（Core）** 页面选择核心类型，浏览或填写可执行文件路径与配置文件路径并保存，然后点击 **启动内核**。

> **自动读取配置（单一真相源）**
> - **mihomo**：自动解析所选 YAML 配置文件中的 `external-controller` 与 `secret`。
> - **sing-box**：自动解析所选 JSON 配置文件中的 `experimental.clash_api.external_controller`、`secret` 及 `tun` 入站只读状态（支持 JSON 注释与尾随逗号）。
> - 无需在界面重复填写 API 地址或 Secret；如需修改，直接编辑配置文件即可。
> - 启动核心需要管理员权限时会请求 UAC；请使用**当前 Windows 账户**完成提权，跨账户提权会被拒绝并保留原窗口。

---

## 功能特性

### 核心管理与配置解析

- **双核心切换**：独立保存 `mihomo` 与 `sing-box` 的可执行文件和配置路径，支持启动、停止、重启与一键切换核心，并实时展示核心进程输出日志（自动对 Secret 脱敏）。
- **受管会话同步**：宿主通过递增会话代次（`runtimeEpoch`）与 `/version` 就绪探测驱动前端重连，切核或停止后自动失效旧状态。
- **进程安全绑定**：核心子进程通过 `ArgumentList` 传参（兼容盘符根目录配置路径），并绑定 Win32 Job Object，宿主异常退出时自动终止子进程，不留孤儿进程。

### 核心页网络诊断

Core 页面内置 Bento 布局网络诊断卡片，左侧可切换 **延迟** 与 **分流**，右侧显示 **国内 / 国际出口 IP**：

- **延迟检测**：覆盖 8 个国内外目标站点，最多 4 路并发、每站连续采样 5 次，以成功样本的中位数显示，并逐根绘制采样状态柱（遵循系统减少动态效果偏好）。
- **分流检测**：覆盖 8 个目标站点，由宿主通过当前核心已有的本地代理入站（mihomo 经 `/configs` 读取 `mixed-port` / `port` / `socks-port`；sing-box 读取配置文件本地 `mixed` / `http` / `socks` 入站）建立独立 HTTPS 连接，TLS 握手后按本地源端口匹配核心 `/connections` 记录，显示最终出口节点或直连。无可用本地入站或入站需要认证时会明确提示，绝不修改核心配置。
- **国内外出口 IP**：并行查询国内（固定 `ipip.net`）与国际（遵循设置页 **IP 信息 API** 选择）出口地址、位置、ASN 与 ISP，支持一键隐私遮挡（同步隐藏正文与悬停提示中的敏感信息）。
- **冷却与重置**：支持点击单站或顶部按钮手动重测；页面可见且核心就绪时按各自冷却策略自动触发，切核或重启导致会话代次变化时自动取消在途探测并重置结果。

> **诊断说明**：HTTP 请求耗时不等于 ICMP Ping；宿主分流探测的进程与入站规则可能与 WebView、TUN 或其他应用不同，结果仅反映本次观测连接，不代表所有应用或网站完整解锁。

### 桌面壳、托盘与系统驻留

- **无边框窗体与窗口记忆**：保留网页自绘最小化 / 最大化还原 / 关闭三按钮与 DWM 圆角；按当前显示器 DPI 计算默认和最小尺寸并钳位到工作区，退出或隐藏时记忆窗口位置、大小和最大化状态（副屏断开或离屏时自动回退到可见屏幕居中）。
- **原生托盘与轻量挂起**：支持左键唤醒、右键双语圆角托盘菜单（显示窗口 / 重启内核 / 停止内核 / 退出）；托盘图标与菜单随 Windows 深浅色模式自适应切换。开启“关闭到托盘”后，隐藏窗口会调用 `CoreWebView2.TrySuspendAsync()` 原生挂起页面，唤醒瞬显且保留页面现场。
- **单实例、UAC 提权与计划任务自启**：按当前用户 SID 隔离单实例互斥与窗口激活；提权重启采用命名管道校验同用户 SID 接力；开机自启通过 Windows 计划任务以最高权限登录启动（避免开机 UAC 弹窗），变更前校验任务归属（用户 SID、可执行文件与工作目录），归属不符时拒绝覆盖。

### 代理面板与独立设置页

- **日常代理管理**：内置 **概览**（流量/速率/连接/内存图表、机场流量、拓扑、连接历史、规则命中统计）、**代理**、**连接**、**规则**、**日志** 页面。
- **独立设置页**：完整保留分组导航与设置搜索，支持自定义主题、背景图片、字体（`MiSans` / `SystemUI`）、快捷键与外观项，并支持通过本地 JSON 文件导入/导出界面偏好设置。
- **双语支持**：界面、原生弹窗与托盘菜单统一支持简体中文（`zh-CN`）与英文（`en-US`），设置语言实时同步宿主与前端。

---

## 日常更新

1. 从系统托盘**完全退出** Dashboard。
2. 解压新版本覆盖应用目录，保留现有的 `settings.json`、核心程序、配置文件与 `resources/webview/` 目录即可。
3. 前端静态资源自带内容哈希，更新后 WebView2 会自动加载新版界面，无需清空浏览器数据目录。

---

## 注意事项与故障排查

- **虚拟主机托管（不占用本地端口）**：界面通过 WebView2 虚拟主机映射 `http://dashboard.app.invalid/` 加载，无需监听本地 UI HTTP 端口，也不存在端口冲突问题。
- **配置文件损坏保护**：`settings.json` 采用原子写入；若文件损坏或格式不兼容，程序会保留原文件并弹窗提示路径，不会静默覆盖。
- **sing-box TUN 限制**：sing-box 通过 Clash API 管理，Core 页面仅展示配置文件中的 TUN 入站只读状态，不在运行时通过桌面界面改写 sing-box 配置。
- **日志与调试参数**：
  - 宿主运行日志统一写入 `resources/logs/dashboard.log`（自动轮转，单条超过 8,192 字符时幂等截断并保留换行）；未处理异常同时写入 `resources/logs/crash.log`（UI 线程异常首次弹窗提示路径）。
  - 需要详细诊断日志时，使用 `Dashboard.exe --diagnostic-log` 启动。
  - 发布版默认关闭内置 DevTools 与浏览器快捷键，并精简右键菜单（仅保留剪切、复制、粘贴、删除、全选、撤销、重做）；如需调试界面，使用 `Dashboard.exe --enable-devtools` 启动（提权重启时自动透传，并同时在右键菜单中开放“检查元素”）。

---

## 开发与许可

- 开发约定、架构边界与验证入口见 [docs/development.md](docs/development.md)。
- 上游前端（`zashboard`）跟进与按提交借鉴流程见 [docs/upstream.md](docs/upstream.md)。
- 本项目采用 [MIT License](LICENSE)；上游前端版权保留于 [dashboard-src/LICENSE](dashboard-src/LICENSE)。
