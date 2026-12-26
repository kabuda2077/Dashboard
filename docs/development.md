# 开发约定与验证

本文面向开发者与代码修改任务，按需查阅。通用工作规则见 [AGENTS.md](../AGENTS.md)，上游借鉴流程见 [upstream.md](upstream.md)，用户说明见 [README.md](../README.md)。

| 本次涉及 | 查阅位置 |
| --- | --- |
| 宿主 5 模块与设计护栏 | [宿主架构与护栏](#host-architecture) |
| 前端分层与构建输出 | [前端架构与分层](#frontend-architecture) |
| 会话、WebView 与日志边界 | [运行边界](#runtime-boundaries) |
| 测试约定与取舍 | [测试约定与用例取舍](#test-cases) |
| 检查与打包入口 | [检查与打包入口](#verification) |

<a id="host-architecture"></a>
## 宿主架构与护栏

宿主为 Windows x64 `.NET 10 + WinForms + WebView2` 单文件应用，全面使用 `[LibraryImport]`、`[GeneratedRegex]`、`System.Threading.Lock` 与 `System.Text.Json` 源生成，按 5 个核心职责组织在 `src/` 下：

| 模块 | 目录 / 文件 | 职责 |
| --- | --- | --- |
| 入口与双语 | `src/Program.cs`、`src/HostStrings.cs` | 启动参数解析、单实例与提权接力入口、异常捕获、简中/英文原生文案 |
| 核心管理与更新 | `src/Core/` | 双核启停/重启/切核（`CoreManager.cs`）、`ArgumentList` 传参、Win32 Job Object、配置文件 `external-controller` / `secret` / TUN 实时解析、`runtimeEpoch` 与 `/version` 就绪探测；版本识别、GitHub 发布检测与官方 `mihomo` 自升级接管（`CoreManager.Updates.cs`、`CoreUpgradeSupport.cs`） |
| 极简配置 | `src/AppSettings.cs` | `settings.json`（`schemaVersion = 3`）模型与原子读写，损坏保留原件不静默覆盖 |
| 桌面壳与驻留 | `src/Shell/` | 无边框窗体与 DWM 圆角、DPI 缩放与多屏位置记忆、深浅色自适应托盘与主题同步圆角菜单（`TrayMenuForm.cs`）、按 SID 隔离的单实例与同账户按需 UAC 接力、带归属校验的计划任务开机自启 |
| 桥接与虚拟主机 | `src/Bridge/` | WebView2 虚拟主机映射（UI：`http://dashboard.localhost/`；本地代理图标缓存：`http://icons.dashboard.localhost/` 映射 `resources/icons/`，`IconCacheService.cs`）、导航白名单、右键菜单过滤、DevTools 开关、托盘超时释放、源生成 JSON RPC 分发（`WebBridge.cs`） |
| 诊断与日志 | `src/Diagnostics/` | 宿主侧真实 HTTPS 分流探测（`testRouting` 单一 RPC）、单一轮转主日志 `dashboard.log` 与 `crash.log` |

### 设计护栏

- **配置单一真相源**：API 地址与 `secret` 仅从所选 `config.yaml` / `config.json` 实时解析，不维护第二份表单或密文副本。
- **WebView2 虚拟主机托管**：UI 静态资源映射到 `http://dashboard.localhost/`，持久化代理图标缓存映射到只读静态资源域 `http://icons.dashboard.localhost/`（`resources/icons/`，均使用 RFC 6761 `.localhost` 保留本地域以避开非本地域 2s 导航预检超时，且 `http://` 避免连接本地 HTTP Clash API 触发混合内容拦截），不建立本地 HTTP 服务器或端口监听。
- **保留 WebView 用户数据目录**：前端产物自带内容哈希，升级不清空 `resources/webview/`，不在宿主侧双向同步前端 `localStorage`（界面偏好备份由设置页本地 JSON 导入/导出承担；代理图标映射表仅作前端本地读缓存并由宿主快照修正）。
- **最小化保活与托盘超时释放**：最小化到任务栏保留 WebView2 实例实现无白屏即时恢复；关闭到托盘驻留超过 60 秒后自动释放 WebView2 归还内存，再次打开时通过原生启动遮罩平滑重建；不在宿主内存缓存前端诊断结果。
- **仅在真实边界防御**：严格守住 Job Object、原子写入、计划任务归属、同 SID 提权、`ArgumentList` 传参、导航白名单、Release 默认关 DevTools 与精简右键菜单；不在宿主与自有前端之间堆砌冗余字段校验。
- **双语边界**：宿主与前端统一只维护 `zh-CN` 与 `en-US`。

<a id="frontend-architecture"></a>
## 前端架构与分层

前端位于 `dashboard-src/`（Vue 3 + TypeScript + Tailwind / DaisyUI），基于 `zashboard v3.30.0`，采用**桌面壳与宿主层独立演进、面板业务组件与上游保持同源**的分层结构：

- **桌面自有层（`src/desktop/`）**：独立维护宿主桥接、Core 页（核心管理、版本更新卡片、下载速度榜 + 延迟/分流/出口 IP 网络诊断）、首次引导向导（`OnboardingWizard.vue`）、本地图标缓存客户端（`proxyIconCache.ts`）、无边框窗口三按钮、宿主错误码翻译与桌面词条。
- **上游共享层**：保留 `Proxies`、`Overview`、`Connections`、`Logs`、`Rules`、独立 `SettingsPage.vue`（含设置搜索与本地 JSON 导入/导出）以及扁平 `src/assembly/` 数据层，尽量维持上游默认结构与视觉。
- **构建输出**：`vite build` 直接输出到 `resources/dashboard/`（不进 Git），并在检查/发布时由 [assert-dashboard-assets.ps1](../tools/internal/assert-dashboard-assets.ps1) 校验入口与静态引用。

### 定制与借鉴护栏

- **自有收口与语义样式**：桌面自有逻辑放 `dashboard-src/src/desktop/`，对上游布局/控件的集中样式覆写放 [desktop.css](../dashboard-src/src/assets/styles/desktop.css)，样式复用 DaisyUI / Tailwind 语义 Token，不零散改动上游样式表。
- **上游一入口原则**：上游适配文件仅做极薄接线（挂载点、路由或 CSS 变量安全区），业务逻辑封装在 `src/desktop/`；所有引入 `src/desktop/` 的上游文件须登记在 [ownership.json](upstream/ownership.json) 的 `adaptedPaths`（由 [DesktopSources.Tests.ps1](../tests/scripts/DesktopSources.Tests.ps1) 自动门禁校验）。
- **深度改造二选一**：若某上游页面决定彻底自研，直接整文件迁入 `src/desktop/` 并将原路径加入 `excludedPaths`，不保留深度魔改的中间态。
- **借鉴 `archive/v2` 纪律（重构阶段）**：先基于 V3 架构做最简设计，再对照 `archive/v2` 核查视觉规格与真实边界坑，不整文件搬回旧模块与旧兼容补丁。

<a id="runtime-boundaries"></a>
## 运行边界

- **会话代次（`runtimeEpoch`）**：核心启动、停止、意外退出或切换均递增 `runtimeEpoch`；前端会话与宿主探测以代次校验丢弃过期结果。
- **WebView2 策略**：顶层入口白名单仅信任 `http://dashboard.localhost/` 与 `/index.html`（`http://icons.dashboard.localhost/` 仅作图标静态资源加载域，不放行顶层导航与外链打开），外部 `http`/`https` 链接交由系统默认浏览器打开。Release 默认禁用 DevTools，所有模式均禁用浏览器快捷键，右键菜单仅保留文本编辑项；传入 `--enable-devtools`（或 Debug 构建）开启 DevTools 并开放 `inspectElement`。
- **日志边界**：主日志为 `resources/logs/dashboard.log`（2 MB 轮转 3 份，单条 8,192 字符幂等截断并保留换行），崩溃日志为 `resources/logs/crash.log`；传入 `--diagnostic-log` 开启诊断级日志。

<a id="test-cases"></a>
## 测试约定与用例取舍

测试保持少而精、并行友好，聚焦核心系统边界、解析/探测算法和端到端冒烟，不堆砌碎片用例或脆性 DOM 断言：

- **宿主单测（`tests/Dashboard.Tests/`）**：覆盖配置原子持久化与损坏保护、YAML/JSON 配置解析与 TUN 读取、DPI/多屏窗口位置恢复、计划任务归属与同 SID 提权、分流探测入站发现与源端口匹配、Job Object / `ArgumentList` / 日志截断 / WebView 白名单与桥接分发。
- **WebView2 端到端冒烟**：标记 `[Trait("Category", "WebViewIntegration")]`，使用项目内临时目录启动隐藏主窗体，验证虚拟主机加载、核心页面与窗口控件渲染、双向 RPC 与干净退出。
- **维护脚本测试（`tests/scripts/`）**：校验构建流水线、发布防泄漏、源码快照一致性、项目内临时路径规则、文档链接/版本一致性与上游列表脚本。
- **用例取舍**：优先扩展已有测试；新增须对应未覆盖的真实边界或可复现缺陷；替换实现后同步删除失效用例。所有测试临时目录统一写入 `.tmp/tests/`。

<a id="verification"></a>
## 检查与打包入口

环境要求：PowerShell 7、.NET 10 SDK 与 pnpm（Node 版本由 `.node-version` 固定，前端使用 `--frozen-lockfile`）。

`tools/check.ps1` 支持 `-Scope Application`（默认）、`-Scope Maintenance`、`-Scope All`，`-Configuration Debug|Release`（默认 `Release`）与 `-IncludeWebViewIntegration`（默认关闭）：

```powershell
# 默认应用检查（前端边界/格式/Lint/类型/构建 + 宿主格式/编译/单测）
pwsh -NoProfile -File .\tools\check.ps1

# 完整检查（含维护脚本测试与 WebView2 端到端冒烟）
pwsh -NoProfile -File .\tools\check.ps1 -Scope All -Configuration Release -IncludeWebViewIntegration

# 构建并校验 Release 单文件 ZIP 发布包
pwsh -NoProfile -File .\tools\create-release.ps1 -IncludeWebViewIntegration
```

`tools/create-release.ps1` 在验证与归档前后比对源码快照，拒绝运行时/用户文件混入发布目录，并逐项校验 ZIP 条目与 SHA256。

| 路径 | 用途 |
| --- | --- |
| `.tmp/tests/` | 隔离测试临时目录 |
| `.tmp/reports/` | 测试结果（`.trx`）与排查记录 |
| `artifacts/publish/` | `dotnet publish` 输出目录 |
| `artifacts/releases/`、`artifacts/verification/<包名>/` | 校验后的 Release ZIP、输入清单与验证摘要 |
