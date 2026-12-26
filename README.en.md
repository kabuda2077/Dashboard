# Dashboard

[简体中文](README.md) | [English](README.en.md) | [Website](https://kabuda2077.github.io/Dashboard/)

**A Windows desktop manager for mihomo and sing-box.** Use your existing core executables and configuration files to start, stop, and switch cores, run network diagnostics, select proxies, and monitor live traffic.

> Dashboard is a local core management tool. Releases do not include proxy cores, nodes, or config files, and the project does not provide subscriptions or network access. Follow the laws that apply where you use it.

- **Latest release**: [Releases](https://github.com/kabuda2077/Dashboard/releases)
- **Supported cores**: `mihomo`, `sing-box` (with Clash API enabled)
- **Platform**: Windows x64

---

## Quick Start

### Requirements

- **Windows x64**
- **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)**

### Installation & Setup

1. Download the archive from [Releases](https://github.com/kabuda2077/Dashboard/releases), extract all files, and run `Dashboard.exe`.
2. Prepare your own `mihomo` or Clash-API-enabled `sing-box` executable and config file (proxy cores and user configs are not bundled).
3. On first launch (when no core and config are already present in the app folder), an initial setup wizard will appear—select your core type, executable, and config file, then click **Save & Start** to launch directly into the **Core** page. You can adjust paths or switch cores anytime on the **Core** page.

> **Configuration Notes**
> - Dashboard reads the API address and secret directly from your selected config file (`external-controller` / `secret` for `mihomo`, `experimental.clash_api.external_controller` / `secret` for `sing-box`). Edit your config file directly whenever you need to change them.
> - When administrator privileges are required to start a core, UAC will prompt for approval. Please elevate with the **current Windows account**; cross-account elevation is rejected and keeps the existing window open.

---

## Features

- **Dual Core Management**: Independently store paths for `mihomo` and `sing-box`, start, stop, restart, reload configs, and switch cores safely with confirmation, check for core updates across mainstream distributions with in-place updates for official `mihomo`, view the top 4 active download connections, and inspect live core logs (secrets are automatically masked).
- **Core-Page Network Diagnostics**: Built-in latency checks (8 domestic and international targets, multi-sample median), routing checks (inspects actual outbound/direct routes via your core's existing local proxy inbound without modifying configs), and domestic/international exit IP lookups with one-click privacy masking.
- **Daily Proxy Dashboard**: Includes **Proxies**, **Overview** (traffic/speed/memory charts, provider traffic, connection topology, connection history, rule hit statistics), **Connections**, **Logs**, and **Rules**.
- **Desktop Residency & Adaptive Layout**: System tray with automatic taskbar icon adaptation and a theme-synced context menu for quick core control, close-to-tray background suspension with automatic idle UI release to keep idle resource usage minimal, sign-in autostart (via Scheduled Task without boot-time UAC prompts), DPI-aware sizing, and window position/maximized-state memory.
- **Dedicated Settings & Bilingual UI**: Categorized Settings page with search for themes, custom backgrounds, fonts (`MiSans` / `SystemUI`), keyboard shortcuts, and local JSON preference import/export. Simplified Chinese and English are synchronized across the UI, native dialogs, and tray menu.

> **Diagnostic Notes**: Latency checks measure HTTP request time rather than ICMP Ping. Routing checks reflect only the probe connection itself and do not represent all applications or guarantee site unblocking.

---

## Updating

1. **Fully exit** Dashboard from the system tray.
2. Extract the new release over your existing folder while keeping `settings.json`, your core executables, config files, and `resources/webview/`. Saved UI preferences and history are preserved across updates.

---

## Notes & Troubleshooting

- **No Local UI Port Required**: The interface is hosted internally without binding a local HTTP port, avoiding port conflicts with other applications.
- **Settings File Protection**: If `settings.json` is corrupted or incompatible, Dashboard preserves the original file and displays its path instead of overwriting it.
- **sing-box TUN**: On `sing-box`, TUN status is displayed as read-only on the Core page; Dashboard does not rewrite your sing-box config at runtime.
- **Logs & Launch Options**:
  - Runtime logs are written to `resources/logs/dashboard.log`, and crash logs to `resources/logs/crash.log`.
  - Pass `Dashboard.exe --diagnostic-log` to enable verbose diagnostic logging.
  - Release builds disable developer tools and browser shortcuts by default; pass `Dashboard.exe --enable-devtools` when inspecting the UI.

---

## Development & License

- See [docs/development.md](docs/development.md) for architecture boundaries, development conventions, and build commands (in Chinese).
- See [docs/upstream.md](docs/upstream.md) for the upstream sync process (in Chinese).
- Dashboard uses the [MIT License](LICENSE). The proxy panel is based on [zashboard](https://github.com/Zephyruso/zashboard) ([MIT © 2024 Zephyruso](dashboard-src/LICENSE)). Starting with v3.2.8, release archives include the full upstream license in `resources/dashboard/THIRD_PARTY_NOTICES.md`.
