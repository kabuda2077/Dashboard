# Dashboard

[简体中文](README.md) · [Website and screenshots](https://kabuda2077.github.io/Dashboard/) · [Latest release](https://github.com/kabuda2077/Dashboard/releases/latest) · [Report an issue](https://github.com/kabuda2077/Dashboard/issues)

Dashboard manages mihomo and sing-box on Windows. Use your existing executable and config file to start or stop a core, switch proxies, monitor traffic, and troubleshoot connections from a desktop window.

**You need a core executable and a local config file.** The release archive includes neither. Dashboard cannot import or convert subscription URLs.

## Quick start

Dashboard requires Windows x64, the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), and the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

1. Download the Windows x64 ZIP from [GitHub Releases](https://github.com/kabuda2077/Dashboard/releases/latest). Extract the entire archive, keeping `Dashboard.exe` and `resources/` in the same folder.
2. Run `Dashboard.exe`. In **Initial Setup**, select the core type, executable, and config file, then click **Save & Start**. If the wizard does not appear, check the paths and start the core on the **Core** page.
3. If Windows asks for administrator privileges, approve the request with your current Windows account. Once the core starts, check its status on the **Core** page.

## Configuration and reloads

Dashboard starts the core with the selected config file and leaves it untouched. It reads the API address and secret directly from the file. For sing-box, enable the Clash API.

| Core | API address and secret | After saving changes |
| --- | --- | --- |
| mihomo | `external-controller` and `secret` | Click **Reload** when the core is running and the API is ready. |
| sing-box | `external_controller` and `secret` under `experimental.clash_api` | Click **Restart**. |

Switching proxies or modes in the panel only affects the running core. Dashboard does not write these changes to your config file. The **Core** page displays sing-box TUN status as read-only.

## Everyday use

- **Manage cores.** Save separate executable and config paths for each core. When you confirm a switch, Dashboard stops the current core before starting the other. You can update official mihomo builds in the app.
- **Inspect connections.** Switch proxies in **Proxies** and monitor live traffic and connection topology in **Overview**. In **Connections**, filter by domain or process to see the matched rule and proxy chain.
- **Run diagnostics.** Open **Core** for live logs, median HTTP request times, routing results, and exit IP details. Each routing result applies only to that request. You can mask IP and location details before sharing screenshots.
- **Run in the background.** Choose whether to launch Dashboard at sign-in, start the core on launch, or minimize to the tray when you close the window. After 60 idle seconds in the tray, Dashboard releases UI resources while the core keeps running.
- **Set preferences.** Open **Settings** to switch between English and Simplified Chinese, adjust themes and shortcuts, or import and export preferences as JSON.

## Updating Dashboard

**Exit Dashboard from the system tray** and extract the new ZIP over the existing folder. Keep your core executables, config files, `settings.json`, and `resources/webview/` to preserve your settings and history.

## Troubleshooting

- **The panel cannot connect to the core.** Check the startup logs on the **Core** page, then verify the API address and secret in the selected config file. The panel itself needs no additional local HTTP port.
- **Dashboard cannot read the settings file.** Dashboard preserves the original `settings.json` and shows its path. Back it up before making repairs.
- **Dashboard fails to start or crashes.** Check `resources/logs/dashboard.log` and `resources/logs/crash.log`. Run `Dashboard.exe --diagnostic-log` for detailed logs or `Dashboard.exe --enable-devtools` to temporarily enable developer tools and browser shortcuts.

## License and use

Dashboard uses the [MIT License](LICENSE). The proxy panel is based on [zashboard](https://github.com/Zephyruso/zashboard) ([MIT © 2024 Zephyruso](dashboard-src/LICENSE)). Since v3.2.8, releases include the full upstream license in `resources/dashboard/THIRD_PARTY_NOTICES.md`.

Dashboard does not provide proxy servers, nodes, subscriptions, or network access. Follow the laws that apply where you use it.

## Community

[LINUX DO](https://linux.do)
