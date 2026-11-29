# 开发约定与验证

本文供修改相关模块或使用检查、打包工具时按需查阅。通用工作规则见 [AGENTS.md](../AGENTS.md)；上游比较与借鉴见 [upstream.md](upstream.md)；面向用户的功能和使用说明见 [README.md](../README.md)。

| 本次涉及 | 查阅位置 |
| --- | --- |
| 宿主 5 模块与架构边界 | [宿主架构与护栏](#host-architecture) |
| 前端 B+ 分工与桌面模块 | [前端目录分工](#frontend-architecture) |
| 配置、日志与安全策略 | [运行边界](#runtime-boundaries) |
| 精简测试与用例取舍 | [测试约定与用例取舍](#test-cases) |
| 检查与打包命令 | [检查与打包入口](#verification) |

<a id="host-architecture"></a>
## 宿主架构与护栏

宿主为 Windows x64 `.NET 10 + WinForms + WebView2` 单文件应用，代码集中在 `src/` 下的 5 个核心模块，使用 `[LibraryImport]`、`System.Threading.Lock` 和 `System.Text.Json` 源生成：

| 模块 | 文件 | 职责 |
| --- | --- | --- |
| 入口与双语 | `src/Program.cs`、`src/HostStrings.cs` | 启动参数、单实例与提权接力入口、异常捕获、简中/英文静态原生文案 |
| 核心管理 | `src/Core/CoreManager.cs`、`CoreConfigParser.cs`、`CoreProcessJob.cs` | 启停/重启/切核、`ArgumentList` 传参、Win32 Job Object、直接解析配置中的 `external-controller` / `secret` / sing-box TUN、`runtimeEpoch` 与 `/version` 就绪探测 |
| 极简配置 | `src/AppSettings.cs` | `settings.json`（`schemaVersion = 3`）模型与原子读写，损坏保留原件不静默覆盖 |
| 桌面壳与驻留 | `src/Shell/MainForm.cs`、`TrayController.cs`、`TrayMenuForm.cs`、`WindowLayoutHelper.cs`、`SingleInstance.cs`、`ElevationHandoff.cs`、`AutostartManager.cs` | 无边框窗体与 DWM 圆角、DPI 缩放与多屏位置记忆、深浅色自适应托盘与圆角菜单、按 SID 隔离的单实例与同账户 UAC 接力、带归属校验的计划任务开机自启 |
| 桥接与虚拟主机 | `src/Bridge/WebViewController.cs`、`WebBridge.cs` | WebView2 虚拟主机映射（`http://dashboard.app.invalid/`）、导航白名单、右键菜单过滤、DevTools 开关、`TrySuspendAsync()` 挂起、精简 JSON RPC 分发 |
| 诊断与日志 | `src/Diagnostics/RoutingProbe.cs`、`HostLogger.cs` | 宿主侧真实 HTTPS 分流探测（`testRouting` 单一 RPC）、单一轮转主日志 `resources/logs/dashboard.log` 与 `crash.log` |

### 架构护栏

- **配置唯一真相源**：API 地址与 `secret` 仅从所选 `config.yaml` / `config.json` 实时解析，不维护第二份表单或密文副本。
- **WebView2 虚拟主机托管**：UI 静态文件由 `SetVirtualHostNameToFolderMapping` 映射到 `http://dashboard.app.invalid/`，不建立本地 HTTP 服务器或端口监听。
- **保留 WebView 用户数据目录**：前端产物带内容哈希，升级不清空 `resources/webview/`，不在宿主侧同步前端 `localStorage`（界面偏好备份由设置页本地 JSON 导入/导出负责）。
- **原生挂起替代销毁重建**：关闭/最小化到托盘调用 `CoreWebView2.TrySuspendAsync()`，唤醒直接 `Resume()`，不在宿主内存缓存前端诊断快照。
- **仅在真实边界防御**：严格守住 Job Object、原子写入、计划任务归属、同 SID 提权、`ArgumentList` 传参、导航白名单、Release 默认关 DevTools 与精简右键菜单；不在宿主与自有前端之间堆砌冗余字段校验。
- **双语边界**：宿主与前端统一只维护 `zh-CN` 和 `en-US`。

<a id="frontend-architecture"></a>
## 前端目录分工

前端位于 `dashboard-src/`（Vue 3 + TypeScript + Tailwind / DaisyUI），基于 `zashboard v3.30.0`，采用 **B+ 分工（架构独立、组件同源）**：

- **`src/desktop/`（桌面自有模块）**：
  - `hostBridge.ts`：单一 WebView2 桥接通道与响应匹配。
  - `CorePage.vue`：核心启停/切换、路径选择、只读配置解析展示、桌面选项、实时核心日志，以及整合的 `diagnostics/NetworkDiagnostics.vue`。
  - `diagnostics/`：延迟 5 次采样与中位数（`store.ts`、`LatencyChart.vue`、`targets.ts`）、宿主 `testRouting` 调用、国内 `ipip.net` 与国际出口 IP 展示及隐私遮挡。
  - `WindowControls.vue`、`hostNotice.ts`、`i18n.ts`：无边框窗口三按钮、宿主错误码双语提示与桌面词条。
- **保留的上游页面**：`Overview`、`Proxies`、`Connections`、`Rules`、`Logs`、`SettingsPage.vue`（保留设置搜索与本地 JSON 偏好导入/导出）以及扁平 `src/assembly/` 数据层，尽量维持上游原版结构与视觉。
- **构建输出**：`vite build` 直接输出到 `resources/dashboard/`（已加入 `.gitignore`），并在编译/发布前由 [assert-dashboard-assets.ps1](../tools/internal/assert-dashboard-assets.ps1) 校验入口与静态引用。

<a id="runtime-boundaries"></a>
## 运行边界

- **会话代次（`runtimeEpoch`）**：核心启动、停止、意外退出或切换都会递增 `runtimeEpoch`；过期的 API 就绪探测与分流探测结果会被直接丢弃，不污染新会话。
- **WebView2 策略**：
  - 入口导航白名单仅允许 `http://dashboard.app.invalid/` 与 `/index.html`，外部 `http`/`https` 链接交由系统默认浏览器打开。
  - Release 构建默认禁用 DevTools 和浏览器快捷键，右键菜单仅保留文本编辑项（`cut`/`copy`/`paste`/`pasteAndMatchStyle`/`delete`/`selectAll`/`undo`/`redo`）；传入 `--enable-devtools`（或 Debug 构建）开启 DevTools 并开放 `inspectElement`。
- **日志边界**：主日志位于 `resources/logs/dashboard.log`（2 MB 轮转 3 份，单条 8,192 字符幂等截断并保留换行），崩溃日志位于 `resources/logs/crash.log`；传入 `--diagnostic-log` 开启诊断级日志。

<a id="test-cases"></a>
## 测试约定与用例取舍

保持测试少而精、运行快速、并行友好，聚焦核心系统边界、解析/探测算法和端到端冒烟，不堆砌碎片测试或脆性 DOM 断言：

- **宿主单测（`tests/Dashboard.Tests/`）**：
  - `AppSettingsTests.cs`：默认创建、原子持久化、损坏文件与不兼容 schema 保护。
  - `CoreConfigParserTests.cs`：controller 地址规范化、mihomo YAML 与 sing-box JSON 解析及 TUN 状态识别。
  - `ShellSystemTests.cs`：DPI 缩放与多屏位置恢复/断屏回退、计划任务 XML 与归属校验、同 SID 提权参数、单实例命名隔离、双语切换。
  - `RoutingProbeTests.cs`：mihomo/sing-box 入站发现、按源端口连接匹配、过期 epoch 拒绝、本地环回 TLS 端到端匹配、HTTP 407 / SOCKS5 认证分类。
  - `HostBoundaryTests.cs`：`CoreManager.CreateStartInfo` 盘符根目录 `ArgumentList`、`CoreProcessJob` 销毁即杀子进程、`HostLogger` 写入与 8,192 截断、`WebViewController` 白名单/右键/DevTools 策略、`WebBridge` 命令分发与错误码。
- **WebView2 端到端冒烟（`WebViewSmokeTests.cs`）**：标记 `[Trait("Category", "WebViewIntegration")]`，使用项目内临时目录启动隐藏 `MainForm`，验证虚拟主机加载、Core 页与诊断卡片及窗口三按钮渲染、桥接双向 RPC 与干净退出。
- **维护脚本测试（`tests/scripts/`）**：校验构建流水线、发布防泄漏、源码输入快照一致性、项目内临时路径规则、文档链接/版本一致性以及上游脚本。
- **用例取舍原则**：优先更新或扩展现有测试；新增用例须对应未覆盖的真实边界或可复现缺陷；替换实现后同步删除失效用例，不为追求数量保留重复覆盖。所有测试临时文件统一写入 `.tmp/tests/`，不污染系统临时目录或用户运行实例。

<a id="local-tooling"></a>
## 环境与工具

需要 PowerShell 7、.NET 10 SDK 和 pnpm。Node 版本由 `.node-version` 固定，前端依赖采用 `--frozen-lockfile` 与用户既有 pnpm store，不修改全局配置。项目只编译 `src/**/*.cs`，显式排除 `.tmp/`、`artifacts/` 与 `dashboard-src/node_modules/`。

<a id="verification"></a>
## 检查与打包入口

`tools/check.ps1` 支持 `-Scope Application`（默认）、`-Scope Maintenance` 和 `-Scope All`，支持 `-Configuration Debug|Release`（默认 `Release`）以及 `-IncludeWebViewIntegration`（默认关闭，按需开启）：

```powershell
# 默认应用检查（前端边界/格式/Lint/类型/构建 + 宿主格式/编译/单测）
pwsh -NoProfile -File .\tools\check.ps1

# 完整检查（含维护脚本测试与 WebView2 端到端冒烟）
pwsh -NoProfile -File .\tools\check.ps1 -Scope All -Configuration Release -IncludeWebViewIntegration

# 构建并校验 Release 单文件 ZIP 发布包
pwsh -NoProfile -File .\tools\create-release.ps1 -IncludeWebViewIntegration
```

`tools/create-release.ps1` 会在开始前记录源码快照，并在验证与归档前后重新比对，防止打包过程中源码变更导致产物不一致；同时拒绝任何运行时或用户文件（`settings.json`、`resources/webview/`、`*.log`、核心 `.exe`、用户配置等）混入发布目录，并逐项校验 ZIP 条目与 SHA256。

| 路径 | 用途 |
| --- | --- |
| `.tmp/tests/` | 隔离测试临时目录 |
| `.tmp/reports/` | 测试结果（`.trx`）与排查记录 |
| `artifacts/publish/` | `dotnet publish` 输出目录 |
| `artifacts/releases/`、`artifacts/verification/<包名>/` | 校验后的 Release ZIP、输入清单与验证摘要 |
