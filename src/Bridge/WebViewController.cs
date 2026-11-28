using System.Diagnostics;
using Dashboard.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard.Bridge;

internal sealed class WebViewController : IDisposable
{
    internal const string VirtualHostName = "dashboard.app.invalid";
    internal static readonly Uri EntryUri = new($"http://{VirtualHostName}/index.html");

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
        Action<string> onFatalFailure)
    {
        _hostContainer = hostContainer;
        _enableDevTools = enableDevTools;
        _onWebMessage = onWebMessage;
        _onReady = onReady;
        _onFatalFailure = onFatalFailure;
    }

    public bool IsInitialized => _webView?.CoreWebView2 is not null;

    private bool AllowDevTools
    {
        get
        {
#if DEBUG
            return true;
#else
            return _enableDevTools;
#endif
        }
    }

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

            Directory.CreateDirectory(AppSettings.WebViewDataDirectory);
            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: AppSettings.WebViewDataDirectory);

            await _webView.EnsureCoreWebView2Async(environment);
            if (_disposed || _webView?.CoreWebView2 is null) return false;

            var core = _webView.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                AppSettings.DashboardDirectory,
                CoreWebView2HostResourceAccessKind.DenyCors);

            core.Settings.AreDevToolsEnabled = AllowDevTools;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = AllowDevTools;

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
        var core = _webView?.CoreWebView2;
        if (_suspended || core is null) return;

        var version = ++_suspendVersion;
        try
        {
            var suspended = await core.TrySuspendAsync();
            if (version != _suspendVersion || _disposed)
            {
                if (suspended) core.Resume();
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
        var core = _webView?.CoreWebView2;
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

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var core = _webView?.CoreWebView2;
        if (core is null || !ReferenceEquals(sender, core)
            || !IsTrustedEntryUrl(e.Source)
            || !IsTrustedEntryUrl(core.Source))
        {
            return;
        }

        await _onWebMessage(e.WebMessageAsJson);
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

            var keep = AllowedContextMenuItems.Contains(item.Name)
                || (allowDevTools && string.Equals(item.Name, "inspectElement", StringComparison.OrdinalIgnoreCase));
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

    internal static bool IsTrustedEntryUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.IdnHost, VirtualHostName, StringComparison.OrdinalIgnoreCase)
            && uri.Port == 80
            && uri.AbsolutePath is "/" or "/index.html";
    }

    private static bool TryGetExternalHttpUri(string? url, out Uri? uri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out uri)
            && uri.Scheme is "http" or "https"
            && string.IsNullOrEmpty(uri.UserInfo)
            && !string.Equals(uri.IdnHost, VirtualHostName, StringComparison.OrdinalIgnoreCase))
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
