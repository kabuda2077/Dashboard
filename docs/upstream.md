# 上游跟进

仅供比较、按提交借鉴和登记上游（`Zephyruso/zashboard`）变化时使用。通用工作规则见 [AGENTS.md](../AGENTS.md)，架构边界与检查入口见 [development.md](development.md)；日常开发无需阅读本文。

上游基线（tag 与精确 SHA）、适配路径（`adaptedPaths`）、排除路径（`excludedPaths`）与已跳过提交（`skippedCommits`）统一维护在 [ownership.json](upstream/ownership.json) 中，不在本文重复列举。

## 三层维护边界

前端遵循**桌面自有层独立演进、面板业务组件与上游保持同源**的原则，跟进上游时按三层划分归属：

- **桌面自有层（不向上游对齐）**：`dashboard-src/src/desktop/`、宿主 `src/`、本地图标与构建发布脚本。
- **适配层（按需手工移植）**：统一登记在 `ownership.json` 的 `adaptedPaths` 中，仅做极薄接线；[DesktopSources.Tests.ps1](../tests/scripts/DesktopSources.Tests.ps1) 会自动拦截未登记的上游文件反向引入 `@/desktop/`。
- **上游共享层（优先直接借鉴）**：`Proxies`、`Connections`、`Rules`、`Logs`、概览图表卡片、通用组件、Tailwind/DaisyUI 主题 token 与视觉动效。

排除范围涵盖非 Clash 协议后端、多后端与浏览器部署、移动端专属与非桌面构建、已移除的概览/工具模块以及非简中/英文语言包，具体路径规则以 `ownership.json` 的 `excludedPaths` 为准。

## 按提交借鉴流程

收到上游跟进请求时，默认仅审查最新正式 Release（排除 draft/prerelease）：

1. **列出新增提交**：对本地上游克隆运行 [review-upstream.ps1](../tools/review-upstream.ps1)，自动对照 `ownership.json` 标记 `[REVIEW]`、`[ADAPTED]`、`[MIXED]`、`[EXCLUDED]` 与 `[SKIPPED]`：

   ```powershell
   pwsh -NoProfile -File .\tools\review-upstream.ps1 -UpstreamRoot <上游克隆路径> -TargetRef <目标tag>
   ```

   需要机器可读输出时加 `-AsJson`；默认隐藏 release 提交，需要查看时加 `-IncludeReleaseCommits`。

2. **分组确认**：阅读相关 diff 后向用户列出三组清单：
   - **建议采用**：通用缺陷修复、依赖安全补丁、共享层页面与视觉/动效改进。
   - **建议跳过**：命中排除范围或移动端专属提交，附简短原因。
   - **需要决定**：影响交互、设置项或产品边界的改动，确认后再实施。

3. **移植与验证**：仅移植确认采纳的提交，按 [检查与打包入口](development.md#verification) 运行验证。

4. **推进基线**：将确认跳过的提交记入 `ownership.json` 的 `skippedCommits`，并将 `upstream.tag` 与 `upstream.revision` 推进到本次审查的 Release。
