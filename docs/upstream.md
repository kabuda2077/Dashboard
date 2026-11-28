# 上游跟进

仅供比较、摘取和登记上游（zashboard）变化时使用。基础工作规则见 [AGENTS.md](../AGENTS.md)，架构边界与检查入口见 [development.md](development.md)；普通开发无需阅读本文。

基线（已审到的上游版本与 SHA）、排除范围和已跳过提交列表以 [ownership.json](upstream/ownership.json) 为准，不在本文重复版本流水。

<a id="excluded-product-scope"></a>
## 采用边界与本地差异

- 独立 Settings、多后端桌面管理、dae、sing-box native API/protobuf、Tools、Terminal、Tailscale、USB/IP、OpenVPN、DNS Query 页面、Earth/HonkStats 和上游 UI 自升级不在当前范围；改变范围需新的产品决定。排除模块中的通用修复可单独采用。
- iOS 状态栏/Safari 专用适配、Android/KernelSU 入口、手机浏览器安装和系统手势联动等移动平台专属逻辑不引入，也不维护移动平台验收。混合改动拆出桌面适用部分；无桌面影响的简单兼容样式可随共享实现保留，不构成移动支持承诺。桌面适应性按 development 的布局约定判断，不因 `Mobile` 命名或来源排除通用改进。
- 上游发布说明、部署样例、文档和图标工具不替换本地发布、品牌及图标链，也不随桌面分发；测试脚本仅按本地验证需要选择。旧 TUN 睡眠唤醒自动重启已撤下，替代方案需另行验证。
- 采用上游组件时检查宿主权限、会话、持久化及既定视觉选择是否受影响，相关边界见 [development.md](development.md) 对应章节；确认行为和外观等价后移除重复适配。无需重审无关模块或复制完整功能规格。

<a id="upstream-following"></a>
## 按提交摘取流程

收到上游跟进请求时按以下顺序进行。**默认只跟进最新正式 Release**（排除 draft/prerelease），核对 tag 与准确 SHA；未发布 `main` 不进入范围，除非用户明确指定。

1. **列出新提交**：对本地上游克隆运行 [review-upstream.ps1](../tools/review-upstream.ps1)，按提交列出基线（`ownership.json` 中的 `upstream.revision`）到目标 tag 之间的全部提交及涉及文件。脚本会自动标出全部/部分落在 `excludedPaths` 中的提交，以及已在 `skippedCommits` 中登记的提交。

   ```powershell
   pwsh -NoProfile -File .\tools\review-upstream.ps1 -UpstreamRoot <上游克隆路径> -TargetRef <目标tag>
   ```

   需要机器可读结果时加 `-AsJson`；默认隐藏 `chore(main): release ...` 提交，需要查看时加 `-IncludeReleaseCommits`。

2. **分组展示清单**：人工阅读新提交的 diff，向用户展示分成三组的提交清单，不能只写在本地文件：
   - **建议采用**：通用功能修复、依赖安全补丁、以及**配色和视觉微调**（已定默认采用）。简述改动、本地适配点与计划验证方式。
   - **建议跳过**：移动端专属（iOS/Android）、dae 等排除模块、纯目录/重命名/删注释重构。每个提交各记一行跳过原因。
   - **需要用户定**：新增用户操作、改变现有交互、影响持久化/权限或涉及产品范围边界的改动。说明当前与上游行为、影响和选项，未回答不等于同意。

3. **逐项摘取与验证**：按用户确认的范围手工移植（受本地目录结构和宿主适配影响时直接改写，不强求上游目录对齐）。完成后按 [验证选择](development.md#validation) 与 [检查与打包入口](development.md#verification) 运行对应检查。

4. **更新登记**：将本次跳过的上游提交（`sha`、`subject`、`reason`）追加到 `docs/upstream/ownership.json` 的 `skippedCommits`，并将 `upstream.tag` 与 `upstream.revision` 推进到本次审查的目标版本。

## 瘦身后的校验范围与代价

`ownership.json` 只记录三项信息：上游基线（`upstream`）、排除路径（`excludedPaths`）与已跳过的上游提交及原因（`skippedCommits`）。原四阶段审计流程、路径归属分类表与测试引用清单已移除。

相应代价需明确知晓：

- **不再校验原 3 个镜像文件的逐字节哈希来源**：`dashboard-src/src/components/common/SelectInput.vue`、`dashboard-src/src/assets/styles/base/elements.css`、`dashboard-src/src/assets/styles/components/tooltip.css` 不再由自动化脚本对照上游 blob 校验是否被本地修改。
- **不再校验原 30 个保留旧版本文件的上游来源映射**（原 `adaptations` 中的 `assembly/*` 等历史来源指针）：检查脚本不再验证这些文件对应的上游旧提交路径是否存在或仍一致，修改或摘取时由开发者结合当前代码自行判断。
