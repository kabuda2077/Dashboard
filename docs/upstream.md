# 上游跟进

仅供比较、按提交借鉴和登记上游（`Zephyruso/zashboard`）变化时使用。基础工作规则见 [AGENTS.md](../AGENTS.md)，架构边界与检查入口见 [development.md](development.md)；日常开发无需阅读本文。

当前上游基线（tag 与精确 SHA）、排除路径与已跳过提交统一维护在 [ownership.json](upstream/ownership.json) 中，不在本文重复版本号流水。

## 三区边界

前端采用 **B+ 分工（架构独立、组件同源）**，跟进上游时按三区判断归属：

- **红区（桌面自有，不向上游对齐）**：`dashboard-src/src/desktop/`（`hostBridge.ts`、`CorePage.vue`、`diagnostics/`、`WindowControls.vue`、`hostNotice.ts`、`i18n.ts`）、宿主 `src/`、本地图标与发布脚本。
- **黄区（局部适配点，手工合并）**：`App.vue`、`router/index.ts`、`views/HomePage.vue`、`views/OverviewPage.vue`、`views/SettingsPage.vue`、`store/setup.ts`、`assembly/` 会话接入及裁剪项。
- **绿区（同源共享，优先直接借鉴）**：`Proxies`、`Connections`、`Rules`、`Logs`、概览图表卡片、通用组件、Tailwind/DaisyUI 主题 token 与视觉动效。

### 明确排除的上游范围

`dae` 全部代码、多后端管理（`SetupPage` / `BackendSwitch` / `BackendManager` / `BackendForm`）、同源自动连接、URL 导入与云同步、网页核心/配置升级弹窗、`EarthGlobe` / `HonkStats` / 原版 `NetworkCard`、`Tools` / `Terminal` / `DnsQuery` / `Tailscale` / `OpenVPN` / `UsbIp`、PWA 与 iOS/Android 移动端专属适配、繁中与俄语语言包、上游 `test/` 与 `bench/`。上述排除路径登记在 `ownership.json` 的 `excludedPaths` 中。

## 按提交借鉴流程

收到上游跟进请求时，默认只审查最新正式 Release（排除 draft/prerelease）：

1. **列出新增提交**：对本地上游克隆运行 [review-upstream.ps1](../tools/review-upstream.ps1)，自动对照 `ownership.json` 标记 `[REVIEW]`、`[MIXED]`、`[EXCLUDED]` 和 `[SKIPPED]`：

   ```powershell
   pwsh -NoProfile -File .\tools\review-upstream.ps1 -UpstreamRoot <上游克隆路径> -TargetRef <目标tag>
   ```

   需要机器可读输出时加 `-AsJson`；默认隐藏 `chore(main): release ...` 提交，需要查看时加 `-IncludeReleaseCommits`。

2. **分组确认**：人工阅读相关 diff，向用户列出三组清单：
   - **建议采用**：通用缺陷修复、依赖安全补丁、绿区页面与视觉/动效改进。
   - **建议跳过**：命中排除范围或移动端专属提交，逐条附简短原因。
   - **需要决定**：影响交互、设置项或边界范围的改动，待确认后再实施。

3. **按需移植与验证**：仅移植确认采纳的提交，按 [检查与打包入口](development.md#verification) 运行验证。

4. **推进基线**：将确认跳过的提交记录到 `docs/upstream/ownership.json` 的 `skippedCommits`，并将 `upstream.tag` 与 `upstream.revision` 更新到本次审查的 Release。
