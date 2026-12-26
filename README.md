# Dashboard

[English](README.en.md) · [官网与界面预览](https://kabuda2077.github.io/Dashboard/) · [下载最新版](https://github.com/kabuda2077/Dashboard/releases/latest) · [反馈问题](https://github.com/kabuda2077/Dashboard/issues)

Dashboard 是 Windows 上的 mihomo 和 sing-box 管理工具。你可以直接使用已有的核心程序和配置文件，在桌面窗口中启停核心、切换节点、查看流量和排查连接问题。

**使用前请准备好核心程序和本地配置文件。** 发布包不包含这两项。Dashboard 不支持导入或转换订阅链接。

## 快速开始

运行环境为 Windows x64，需安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) 和 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。

1. 从 [GitHub Releases](https://github.com/kabuda2077/Dashboard/releases/latest) 下载 Windows x64 压缩包，完整解压。保持 `Dashboard.exe` 和 `resources/` 在同一目录。
2. 运行 `Dashboard.exe`。在「初始配置」中选择核心类型、可执行文件和配置文件，点击「保存并启动」。如果没有弹出向导，可在「核心」页检查路径并启动核心。
3. 若 Windows 提示需要管理员权限，请使用当前登录账户授权。启动后，在「核心」页确认运行状态。

## 配置与重载

Dashboard 直接用所选配置文件启动核心，不会用界面默认值覆写原文件。面板从文件中读取 API 地址和密钥，无需重复填写。使用 sing-box 时需启用 Clash API。

| 核心 | API 地址和密钥 | 修改配置并保存后 |
| --- | --- | --- |
| mihomo | `external-controller` 和 `secret` | 核心运行且 API 就绪时，点击「重载」 |
| sing-box | `experimental.clash_api` 下的 `external_controller` 和 `secret` | 点击「重启」 |

在面板中切换节点或代理模式只改变核心的运行状态，不会写回配置文件。sing-box 的 TUN 状态在「核心」页仅供查看。

## 日常使用

- **管理核心**　分别保存 mihomo 和 sing-box 的程序及配置路径。确认切换后，Dashboard 会先停止当前核心，再启动另一个。官方版 mihomo 支持在线升级。
- **查看连接**　在「代理」中切换节点，在「概览」中查看实时流量和连接拓扑。在「连接」中按域名或进程筛选，查看命中的规则和代理链。
- **诊断网络**　在「核心」页查看实时日志、HTTP 请求耗时、分流结果和出口 IP。耗时取多次测量的中位数，分流结果只代表本次请求。分享截图时可遮挡 IP 和归属信息。
- **后台运行**　可设置登录时自启、启动时自动运行核心，以及关闭窗口时缩至托盘。缩至托盘并空闲 60 秒后，Dashboard 会释放界面资源，核心继续运行。
- **界面与偏好**　在「设置」中切换中英文、调整主题和快捷键，或通过 JSON 文件导入、导出偏好设置。

## 更新 Dashboard

从系统托盘**完全退出** Dashboard，再将新版压缩包解压到原目录并覆盖。无需删除核心程序和配置文件。请保留 `settings.json` 和 `resources/webview/`，以免丢失设置和历史记录。

## 故障排查

- **面板无法连接核心**　先在「核心」页查看启动日志，再核对所选配置文件中的 API 地址和密钥。面板本身无需额外的本地 HTTP 端口。
- **设置文件异常**　Dashboard 会保留原始 `settings.json` 并提示文件路径。修复前建议先备份该文件。
- **启动失败或崩溃**　查看 `resources/logs/dashboard.log` 和 `resources/logs/crash.log`。需要详细日志时，用 `Dashboard.exe --diagnostic-log` 启动。调试界面时，可用 `Dashboard.exe --enable-devtools` 临时启用开发者工具和浏览器快捷键。

## 许可与使用说明

Dashboard 采用 [MIT 许可](LICENSE)。代理面板基于 [zashboard](https://github.com/Zephyruso/zashboard)（[MIT © 2024 Zephyruso](dashboard-src/LICENSE)）。自 v3.2.8 起，发行包在 `resources/dashboard/THIRD_PARTY_NOTICES.md` 中附有上游许可全文。

Dashboard 不提供代理服务器、节点、订阅或网络接入服务。请遵守所在国家或地区的法律法规。
