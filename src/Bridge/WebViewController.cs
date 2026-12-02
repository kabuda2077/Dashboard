using System.Diagnostics;
using Dashboard.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard.Bridge;

internal sealed class WebViewController : IDisposable
{
    internal const string VirtualHostName = "dashboard.app.invalid";
    internal const string IconVirtualHostName = "icons.dashboard.app.invalid";
    internal static readonly Uri EntryUri = new($"http://{VirtualHostName}/index.html");
    internal static readonly string IconBaseUrl = $"http://{IconVirtualHostName}/";

    private static readonly HashSet<string> AllowedContextMenuItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "cut",
        "copy",
        "paste",
        "pasteAndMatchStyle",
        "delete",
        "selectAll",
        "undo",
        "redo"
    };

    private readonly Control _hostContainer;
    private readonly bool _enableDevTools;
    private readonly string _userDataDirectory;
    private readonly string _dashboardDirectory;
    private readonly string _iconCacheDirectory;
    private readonly Func<string, Task> _onWebMessage;
    private readonly Action _onReady;
    private readonly Action<string> _onFatalFailure;

    private WebView2? _webView;
    private bool _suspended;
    private int _suspendVersion;
    private bool _disposed;

    public WebViewController(
        Control hostContainer,
        bool enableDevTools,
        Func<string, Task> onWebMessage,
        Action onReady,
        Action<string> onFatalFailure,
        string? userDataDirectory = null,
        string? dashboardDirectory = null,
        string? iconCacheDirectory = null)
    {
        _hostContainer = hostContainer;
        _enableDevTools = enableDevTools;
        _userDataDirectory = string.IsNullOrWhiteSpace(userDataDirectory)
            ? AppSettings.WebViewDataDirectory
            : Path.GetFullPath(userDataDirectory);
        _dashboardDirectory = string.IsNullOrWhiteSpace(dashboardDirectory)
            ? AppSettings.DashboardDirectory
            : Path.GetFullPath(dashboardDirectory);
        _iconCacheDirectory = string.IsNullOrWhiteSpace(iconCacheDirectory)
            ? AppSettings.IconCacheDirectory
            : Path.GetFullPath(iconCacheDirectory);
        _onWebMessage = onWebMessage;
        _onReady = onReady;
        _onFatalFailure = onFatalFailure;
    }

    public bool IsInitialized => _webView?.CoreWebView2 is not null;

    internal bool AllowDevTools => ResolveDevToolsEnabled(_enableDevTools);

    internal static bool ResolveDevToolsEnabled(bool enableDevToolsFlag, bool isDebugBuild = DefaultDevToolsEnabled) =>
        isDebugBuild || enableDevToolsFlag;

#if DEBUG
    private const bool DefaultDevToolsEnabled = true;
#else
    private const bool DefaultDevToolsEnabled = false;
#endif

    public async Task<bool> InitializeAsync()
    {
        if (_disposed) return false;
        if (IsInitialized) return true;

        try
        {
            if (_webView is null || _webView.IsDisposed)
            {
                _webView = new WebView2
                {
                    Dock = DockStyle.Fill,
                    Margin = Padding.Empty
                };
                _hostContainer.Controls.Add(_webView);
                _webView.BringToFront();
            }

            Directory.CreateDirectory(_userDataDirectory);
            var options = new CoreWebView2EnvironmentOptions(
                additionalBrowserArguments: "--disable-features=AsyncDns");
            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _userDataDirectory,
                options: options);

            await _webView.EnsureCoreWebView2Async(environment);
            if (_disposed || _webView?.CoreWebView2 is null) return false;

            var core = _webView.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                _dashboardDirectory,
                CoreWebView2HostResourceAccessKind.DenyCors);

            Directory.CreateDirectory(_iconCacheDirectory);
            core.SetVirtualHostNameToFolderMapping(
                IconVirtualHostName,
                _iconCacheDirectory,
                CoreWebView2HostResourceAccessKind.Allow);

            core.Settings.AreDevToolsEnabled = AllowDevTools;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;

            core.ContextMenuRequested += OnContextMenuRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            core.NewWindowRequested += OnNewWindowRequested;
            core.WebMessageReceived += OnWebMessageReceived;

            HostLogger.Info("webview", $"Initialized WebView2 runtime {environment.BrowserVersionString} (virtual host: {VirtualHostName}).");
            core.Navigate(EntryUri.AbsoluteUri);
            return true;
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            HostLogger.Error("webview", "WebView2 Runtime not found.", ex);
            _onFatalFailure(HostStrings.WebViewRuntimeMissingBody);
            return false;
        }
        catch (Exception ex)
        {
            HostLogger.Error("webview", "Failed to initialize WebView2.", ex);
            _onFatalFailure(HostStrings.WebViewInitFailedBody(ex.Message));
            return false;
        }
    }

    public void PostJson(string json)
    {
        var core = _webView?.CoreWebView2;
        if (core is null || !IsTrustedEntryUrl(core.Source)) return;
        try
        {
            core.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("webview", $"PostWebMessageAsJson skipped: {ex.Message}");
        }
    }

    public async Task SuspendAsync()
    {
        var webView = _webView;
        var core = webView?.CoreWebView2;
        if (_suspended || webView is null || webView.IsDisposed || core is null) return;

        var version = ++_suspendVersion;
        if (webView.Visible)
        {
            webView.Visible = false;
        }

        try
        {
            var suspended = await core.TrySuspendAsync();
            if (version != _suspendVersion || _disposed)
            {
                if (suspended) core.Resume();
                if (!_disposed && !webView.IsDisposed && !webView.Visible)
                {
                    webView.Visible = true;
                }
                return;
            }

            _suspended = suspended;
            HostLogger.Diagnostic("webview", $"WebView2 TrySuspendAsync result={suspended}.");
        }
        catch (Exception ex)
        {
            _suspended = false;
            HostLogger.Diagnostic("webview", $"WebView2 TrySuspendAsync failed: {ex.Message}");
        }
    }

    public void Resume()
    {
        _suspendVersion++;
        var webView = _webView;
        if (webView is not null && !webView.IsDisposed && !webView.Visible)
        {
            webView.Visible = true;
        }

        var core = webView?.CoreWebView2;
        if (core is null || !_suspended) return;

        try
        {
            core.Resume();
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("webview", $"WebView2 Resume failed: {ex.Message}");
        }
        finally
        {
            _suspended = false;
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsTrustedEntryUrl(e.Uri)) return;

        e.Cancel = true;
        if (TryGetExternalHttpUri(e.Uri, out var externalUri))
        {
            OpenExternalBrowser(externalUri!);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (TryGetExternalHttpUri(e.Uri, out var externalUri))
        {
            OpenExternalBrowser(externalUri!);
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            HostLogger.Warn("webview", $"Navigation failed: {e.WebErrorStatus}");
            return;
        }

        if (IsTrustedEntryUrl(_webView?.CoreWebView2?.Source))
        {
            _onReady();
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var core = _webView?.CoreWebView2;
        if (core is null || !ReferenceEquals(sender, core)
            || !IsTrustedEntryUrl(e.Source)
            || !IsTrustedEntryUrl(core.Source))
        {
            return;
        }

        var rawJson = e.WebMessageAsJson;
        if (_disposed || _hostContainer.IsDisposed || !_hostContainer.IsHandleCreated) return;

        try
        {
            // Exit the COM WebMessageReceived callback before executing host UI/window actions.
            _hostContainer.BeginInvoke(() => _ = DispatchWebMessageAsync(rawJson));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task DispatchWebMessageAsync(string rawJson)
    {
        if (_disposed) return;

        try
        {
            await _onWebMessage(rawJson);
        }
        catch (Exception ex)
        {
            HostLogger.Error("webview", "Unhandled error while handling web message.", ex);
        }
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var items = e.MenuItems;
        var allowDevTools = AllowDevTools;

        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (item.Kind == CoreWebView2ContextMenuItemKind.Separator)
            {
                items.RemoveAt(i);
                continue;
            }

            var keep = ShouldKeepContextMenuItem(item.Name, allowDevTools);
            if (!keep)
            {
                items.RemoveAt(i);
            }
        }

        if (items.Count == 0)
        {
            e.Handled = true;
        }
    }

    internal Task<string> ExecuteScriptAsync(string script)
    {
        var core = _webView?.CoreWebView2
            ?? throw new InvalidOperationException("WebView2 is not initialized.");
        return core.ExecuteScriptAsync(script);
    }

    internal static bool ShouldKeepContextMenuItem(string? name, bool allowDevTools)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return AllowedContextMenuItems.Contains(name)
            || (allowDevTools && string.Equals(name, "inspectElement", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsTrustedEntryUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.IdnHost, VirtualHostName, StringComparison.OrdinalIgnoreCase)
            && uri.Port == 80
            && uri.AbsolutePath is "/" or "/index.html";
    }

    internal static bool TryGetExternalHttpUri(string? url, out Uri? uri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out uri)
            && uri.Scheme is "http" or "https"
            && string.IsNullOrEmpty(uri.UserInfo)
            && !string.Equals(uri.IdnHost, VirtualHostName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.IdnHost, IconVirtualHostName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        uri = null;
        return false;
    }

    private static void OpenExternalBrowser(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            HostLogger.Warn("webview", $"Failed to open external URL: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _suspendVersion++;

        var webView = _webView;
        _webView = null;
        if (webView is not null)
        {
            _hostContainer.Controls.Remove(webView);
            webView.Dispose();
        }
    }
}
