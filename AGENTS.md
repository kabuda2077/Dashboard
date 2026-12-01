# Dashboard 工作规则

按需查阅 [development](docs/development.md)（架构边界、测试约定与构建入口），仅上游借鉴任务阅读 [upstream](docs/upstream.md)。先看改动相关代码，不默认通读全仓文档。

- **边界与授权**：讨论阶段只读，明确请求直接实施；超出目标的功能、交互、权限或持久化变更先确认。保留未提交改动，不静默覆盖或 `stash`/`reset`；提交、推送、合并、发布须经明确授权。
- **架构与精简**：遵守 [宿主架构与护栏](docs/development.md#host-architecture) 与 [前端架构与分层](docs/development.md#frontend-architecture)（桌面自有代码集中于 `dashboard-src/src/desktop/`，面板业务组件与上游保持同源；上游适配文件登记于 [ownership.json](docs/upstream/ownership.json) 并受脚本自动校验）。替换实现后直接删除旧代码，不堆砌过度防御、兼容层或重复流水线。
- **验证与测试**：按改动范围跑对应检查与单测，测试保持少而精（见 [测试约定与用例取舍](docs/development.md#test-cases)），不写碎片用例或脆性 DOM 断言。提权、自启归属、配置持久化与 `runtimeEpoch` 会话隔离的改动完成后单独复核一次；报告如实说明通过、未验证与未完成项。
- **打包与版本**：普通打包跑默认检查，WebView 端到端冒烟（`-IncludeWebViewIntegration`）按需开启。用户要求打包时默认版本号末位加 1（如 `3.0.0` → `3.0.1`），同步 `Dashboard.csproj`（`Version` / `InformationalVersion`）与 `dashboard-src/package.json`；当次打包内因失败重试沿用该版本号，用户另有指定除外。
- **运行隔离**：测试与调试仅使用项目内隔离目录（`.tmp/tests/`），不接管、不强杀用户正在运行的 Dashboard 或核心实例，只清理自己创建的资源。
- **文档卫生**：`README.md` 与 `README.en.md` 仅面向最终用户（不写内部实现细节，仅维护简中 / 英文），用户可见变化同步更新并检查链接有效。不为单次任务新建长期文档，跨会话临时计划与排查产物统一放 `.tmp/`。
