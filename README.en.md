# Dashboard

[简体中文](README.md) | [English](README.en.md)

**A lightweight Windows x64 core manager and proxy dashboard for mihomo and sing-box**, embedding a trimmed [zashboard](https://github.com/Zephyruso/zashboard) (`v3.30.0`) UI. A minimal .NET 10 WinForms host manages local core processes, system tray residency, and Windows integration, while the frontend provides proxy controls, live connections and metrics, rules, logs, a dedicated Settings page, and Core-page network diagnostics.

- **Latest release**: [Releases](https://github.com/kabuda2077/Dashboard/releases)
- **Supported cores**: `mihomo`, `sing-box` (with Clash API enabled)
- **Platform**: Windows x64

---

## Quick Start

### Requirements

Make sure the following are installed before running Dashboard:

- **Windows x64**
- **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)**

### Installation & Setup

1. Download the release archive from [Releases](https://github.com/kabuda2077/Dashboard/releases), extract all files, and run `Dashboard.exe`.
2. Prepare your own `mihomo` or Clash-API-enabled `sing-box` executable and configuration file (the release package does not bundle proxy cores or user configs).
3. On the **Core** page, choose the core type, browse or enter the executable and config file paths, save them, and click **Start Core**.

> **Config File as Single Source of Truth**
> - **mihomo**: automatically reads `external-controller` and `secret` from the selected YAML config file.
> - **sing-box**: automatically reads `experimental.clash_api.external_controller`, `secret`, and read-only `tun` inbound status from the selected JSON config file (comments and trailing commas supported).
> - There is no separate API URL or Secret form to duplicate; edit your config file directly to change them.
> - Starting a core requests UAC when administrator privileges are required. Elevate with the **current Windows account**; cross-account elevation is rejected and keeps the existing window open.

---

## Features

### Core Management & Config Parsing

- **Dual core profiles**: independently store executable and config paths for `mihomo` and `sing-box`, with start, stop, restart, one-click core switching, and live core stdout/stderr logs (secrets automatically redacted).
- **Managed session sync**: the host drives frontend reconnection with an incrementing `runtimeEpoch` and `/version` readiness probing so switching or stopping a core invalidates stale state.
- **Process isolation**: core processes are launched via `ProcessStartInfo.ArgumentList` (handling drive-root config paths safely) and bound to a Win32 Job Object so child processes always terminate if the host exits unexpectedly.

### Core-Page Network Diagnostics

The Core page includes a Bento network diagnostics card with **Latency** and **Routing** tabs on the left and **Domestic / International exit IP** cards on the right:

- **Latency checks**: tests 8 domestic and international targets with up to 4 concurrent targets and 5 sequential samples each, displaying the median of successful samples alongside per-sample status bars (respecting reduced-motion preferences).
- **Routing probes**: tests 8 targets by opening independent host HTTPS connections through an existing local proxy inbound of the active core (`mixed-port` / `port` / `socks-port` from mihomo `/configs`, or local `mixed` / `http` / `socks` inbounds from the sing-box config), matching the active connection in `/connections` by local source port after TLS handshake to report the final outbound or direct route. Missing or auth-protected inbounds are reported clearly without modifying core configs.
- **Domestic & international exit IP**: queries domestic (`ipip.net`) and international (the provider chosen under **IP info API** in Settings) exit IP, location, ASN, and ISP in parallel, with one-click privacy masking across both visible text and hover tooltips.
- **Cooldown & epoch reset**: click any target tile or the top action button to retest manually; automatic checks run when the card is visible and the core API is ready according to per-panel cooldowns, and in-flight probes cancel and reset automatically whenever `runtimeEpoch` changes.

> **Diagnostic notes**: HTTP request time is not ICMP Ping. Host routing probes may match different process or inbound rules than WebView, TUN, or other applications; results reflect only the observed probe connection and do not guarantee site unblocking.

### Desktop Shell, Tray & System Residency

- **Frameless window & placement memory**: web-drawn minimize / maximize-restore / close buttons with DWM rounded corners; DPI-aware initial and minimum window sizing clamped to the working area, persisting bounds and maximized state on hide/exit (falling back centered on the primary screen if a monitor is disconnected).
- **Native tray & lightweight suspend**: left-click restores the window and right-click opens a bilingual rounded tray menu (Show Window / Restart Core / Stop Core / Exit), with icons and menu theme adapting automatically to Windows light/dark mode. When **Close window to system tray** is enabled, hiding calls `CoreWebView2.TrySuspendAsync()` to cut idle CPU while keeping page state for instant resume.
- **Single-instance, UAC handoff & Task Scheduler autostart**: per-user-SID mutex and named-pipe activation; elevated relaunch verifies same-user SID handoff over a secured named pipe; sign-in autostart creates an elevated Windows Scheduled Task (avoiding boot-time UAC prompts) and validates task ownership (user SID, executable path, and working directory) before modifying or removing it.

### Proxy Dashboard & Dedicated Settings

- **Daily proxy workflow**: includes **Overview** (traffic/speed/connections/memory charts, provider traffic, topology, connection history, rule hit counts), **Proxies**, **Connections**, **Rules**, and **Logs**.
- **Dedicated Settings page**: retains categorized navigation and settings search for themes, custom backgrounds, fonts (`MiSans` / `SystemUI`), keyboard shortcuts, appearance options, and local JSON import/export of UI preferences.
- **Bilingual UI**: Simplified Chinese (`zh-CN`) and English (`en-US`) stay synchronized across the web UI, native dialogs, and tray menu.

---

## Updating

1. **Fully exit** Dashboard from the system tray.
2. Extract the new release over your existing installation directory while keeping `settings.json`, your core executables, config files, and `resources/webview/`.
3. Frontend assets are content-hashed, so WebView2 automatically loads the updated UI without clearing the browser data directory.

---

## Notes & Troubleshooting

- **Virtual host serving (no local UI port)**: the UI is served through WebView2 virtual host mapping at `http://dashboard.app.invalid/`, so Dashboard does not open or conflict on any local HTTP port.
- **Corrupted settings protection**: `settings.json` is written atomically. If the file is corrupted or has an unsupported schema, Dashboard preserves the original file, displays the file path, and refuses to overwrite it.
- **sing-box TUN behavior**: sing-box is managed via the Clash API; the Core page shows read-only TUN inbound status parsed from the config file and does not mutate sing-box config files at runtime.
- **Logs & command-line switches**:
  - Host logs are written to a single rotating file at `resources/logs/dashboard.log` (entries over 8,192 characters are idempotently truncated while preserving trailing newlines). Unhandled crashes are written to `resources/logs/crash.log` (first UI-thread crash shows a dialog with the log path).
  - Pass `Dashboard.exe --diagnostic-log` for verbose diagnostic logs.
  - Release builds disable DevTools and browser accelerator keys by default and trim the context menu to text editing actions (`cut`, `copy`, `paste`, `delete`, `selectAll`, `undo`, `redo`). Pass `Dashboard.exe --enable-devtools` to temporarily enable DevTools (forwarded across elevated relaunch and enabling **Inspect** in the context menu).

---

## Development & License

- See [docs/development.md](docs/development.md) for architecture boundaries, development conventions, and verification commands (in Chinese).
- See [docs/upstream.md](docs/upstream.md) for tracking and cherry-picking upstream `zashboard` changes (in Chinese).
- Released under the [MIT License](LICENSE); upstream frontend copyright is retained in [dashboard-src/LICENSE](dashboard-src/LICENSE).
