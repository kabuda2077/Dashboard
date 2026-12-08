using System.Diagnostics;
using System.Text.Json;
using Dashboard.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard.Bridge;

internal sealed class WebViewController : IDisposable
{
    internal const string VirtualHostName = "dashboard.localhost";
    internal const string IconVirtualHostName = "icons.dashboard.localhost";
    internal const string AssetManifestFileName = "asset-manifest.json";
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

    private const int SuspendVisibilitySettleDelayMs = 150;
    private static readonly Lock LoaderPathLock = new();
    private static bool _loaderPathConfigured;

    private Color _surfaceColor = Color.FromArgb(245, 245, 247);
    private WebView2? _webView;
    private Task<bool>? _initializeTask;
    private bool _suspended;
    private int _suspendVersion;
    private int _lifecycleVersion;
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

    public bool IsInitializing => _initializeTask is not null && !_initializeTask.IsCompleted;

    internal bool IsSuspended => _suspended;

    internal bool AllowDevTools => ResolveDevToolsEnabled(_enableDevTools);

    internal static bool ResolveDevToolsEnabled(bool enableDevToolsFlag, bool isDebugBuild = DefaultDevToolsEnabled) =>
        isDebugBuild || enableDevToolsFlag;

#if DEBUG
    private const bool DefaultDevToolsEnabled = true;
#else
    private const bool DefaultDevToolsEnabled = false;
#endif

    public Task<bool> InitializeAsync(bool startHidden = false)
    {
        if (_disposed) return Task.FromResult(false);
        if (IsInitialized) return Task.FromResult(true);
        if (_initializeTask is not null) return _initializeTask;

        var task = InitializeCoreAsync(_lifecycleVersion, startHidden);
        _initializeTask = task;
        return AwaitAndClearInitializeTaskAsync(task);
    }

    private async Task<bool> AwaitAndClearInitializeTaskAsync(Task<bool> task)
    {
        try
        {
            return await task;
        }
        finally
        {
            if (ReferenceEquals(_initializeTask, task))
            {
                _initializeTask = null;
            }
        }
    }

    private async Task<bool> InitializeCoreAsync(int lifecycleVersion, bool startHidden)
    {
        try
        {
            EnsureLoaderDllFolderConfigured();

            var webView = _webView;
            if (webView is null || webView.IsDisposed)
            {
                webView = new WebView2
                {
                    Dock = DockStyle.Fill,
                    Margin = Padding.Empty,
                    DefaultBackgroundColor = _surfaceColor,
                    Visible = !startHidden
                };
                _webView = webView;
                _hostContainer.Controls.Add(webView);
                if (!startHidden)
                {
                    webView.BringToFront();
                }

                // Force native handle creation even while hidden so WebView2 loads beneath the splash overlay.
                _ = webView.Handle;
            }

            Directory.CreateDirectory(_userDataDirectory);
            var options = new CoreWebView2EnvironmentOptions(
                additionalBrowserArguments: "--disable-features=AsyncDns");
            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _userDataDirectory,
                options: options);

            if (!IsActiveLifecycle(lifecycleVersion, webView)) return false;

            await webView.EnsureCoreWebView2Async(environment);
            if (!IsActiveLifecycle(lifecycleVersion, webView) || webView.CoreWebView2 is null) return false;

            var core = webView.CoreWebView2;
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
            if (_disposed || lifecycleVersion != _lifecycleVersion)
            {
                return false;
            }

            HostLogger.Error("webview", "Failed to initialize WebView2.", ex);
            _onFatalFailure(HostStrings.WebViewInitFailedBody(ex.Message));
            return false;
        }
    }

    internal static string? ResolveLoaderDllFolder(string resourcesDirectory)
    {
        var fullDirectory = Path.GetFullPath(resourcesDirectory);
        return File.Exists(Path.Combine(fullDirectory, "WebView2Loader.dll"))
            ? fullDirectory
            : null;
    }

    private static void EnsureLoaderDllFolderConfigured()
    {
        lock (LoaderPathLock)
        {
            if (_loaderPathConfigured) return;
            _loaderPathConfigured = true;

            var loaderFolder = ResolveLoaderDllFolder(AppSettings.ResourcesDirectory);
            if (loaderFolder is not null)
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(loaderFolder);
            }
        }
    }

    private bool IsActiveLifecycle(int lifecycleVersion, WebView2 webView) =>
        !_disposed
        && lifecycleVersion == _lifecycleVersion
        && ReferenceEquals(_webView, webView)
        && !webView.IsDisposed;

    public void SetSurfaceColor(Color color)
    {
        _surfaceColor = color;
        var webView = _webView;
        if (webView is not null && !webView.IsDisposed)
        {
            webView.DefaultBackgroundColor = color;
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
        if (_disposed || webView is null || webView.IsDisposed || core is null) return;

        // Always set Visible = false unconditionally before the parent form hides so
        // WebView2 propagates CoreWebView2Controller.IsVisible = false and document.hidden = true.
        webView.Visible = false;
        if (_suspended) return;

        var version = ++_suspendVersion;
        var lifecycleVersion = _lifecycleVersion;

        try
        {
            await Task.Delay(SuspendVisibilitySettleDelayMs);
            if (!IsActiveLifecycle(lifecycleVersion, webView) || version != _suspendVersion)
            {
                return;
            }

            var suspended = await core.TrySuspendAsync();
            if (!IsActiveLifecycle(lifecycleVersion, webView))
            {
                return;
            }

            if (version != _suspendVersion)
            {
                if (suspended) core.Resume();
                webView.Visible = true;
                return;
            }

            _suspended = suspended;
            HostLogger.Diagnostic("webview", $"WebView2 TrySuspendAsync result={suspended}.");
        }
        catch (Exception ex)
        {
            if (IsActiveLifecycle(lifecycleVersion, webView) && version == _suspendVersion)
            {
                _suspended = false;
            }

            HostLogger.Diagnostic("webview", $"WebView2 TrySuspendAsync failed: {ex.Message}");
        }
    }

    public void PrepareVisibleForReveal()
    {
        _suspendVersion++;
        var webView = _webView;
        if (webView is null || webView.IsDisposed) return;

        if (!webView.Visible)
        {
            webView.Visible = true;
        }
    }

    public void Resume()
    {
        _suspendVersion++;
        var webView = _webView;
        if (webView is null || webView.IsDisposed) return;

        webView.Visible = true;
        webView.BringToFront();

        var core = webView.CoreWebView2;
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

    public void Release(string? reason = null)
    {
        if (_disposed) return;
        ReleaseCore(reason);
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

    public void ScheduleStaleAssetCleanup()
    {
        if (_disposed) return;
        var directory = _dashboardDirectory;
        _ = Task.Run(() => PruneStaleDashboardAssets(directory));
    }

    internal static int PruneStaleDashboardAssets(string dashboardDirectory)
    {
        if (string.IsNullOrWhiteSpace(dashboardDirectory)) return 0;

        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(dashboardDirectory);
            if (!Directory.Exists(fullRoot)) return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }

        var manifestPath = Path.Combine(fullRoot, AssetManifestFileName);
        if (!File.Exists(manifestPath)) return 0;

        var rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        var indexPath = Path.GetFullPath(Path.Combine(fullRoot, "index.html"));
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var stream = File.OpenRead(manifestPath);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("files", out var filesElement)
                || filesElement.ValueKind != JsonValueKind.Array)
            {
                return 0;
            }

            foreach (var item in filesElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var rel = item.GetString();
                if (string.IsNullOrWhiteSpace(rel)) continue;

                var candidate = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    keep.Add(candidate);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            HostLogger.Diagnostic("webview", $"Skipping stale dashboard asset cleanup: {ex.Message}");
            return 0;
        }

        // Refuse to prune unless the manifest explicitly retains index.html.
        if (!keep.Contains(indexPath)) return 0;
        keep.Add(Path.GetFullPath(manifestPath));

        var deleted = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
            {
                var fullFile = Path.GetFullPath(file);
                if (keep.Contains(fullFile)) continue;

                try
                {
                    File.Delete(fullFile);
                    deleted++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            var subdirs = Directory.EnumerateDirectories(fullRoot, "*", SearchOption.AllDirectories)
                .OrderByDescending(static dir => dir.Length);
            foreach (var dir in subdirs)
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        Directory.Delete(dir);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (deleted > 0)
        {
            HostLogger.Info("webview", $"Pruned {deleted} stale dashboard asset(s).");
        }

        return deleted;
    }

    private void ReleaseCore(string? reason)
    {
        _lifecycleVersion++;
        _suspendVersion++;
        _suspended = false;

        var webView = _webView;
        _webView = null;
        if (webView is null) return;

        try
        {
            var core = webView.IsDisposed ? null : webView.CoreWebView2;
            if (core is not null)
            {
                core.ContextMenuRequested -= OnContextMenuRequested;
                core.NavigationStarting -= OnNavigationStarting;
                core.NavigationCompleted -= OnNavigationCompleted;
                core.NewWindowRequested -= OnNewWindowRequested;
                core.WebMessageReceived -= OnWebMessageReceived;
            }
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("webview", $"Detaching WebView2 handlers during release skipped: {ex.Message}");
        }

        if (!_hostContainer.IsDisposed)
        {
            _hostContainer.Controls.Remove(webView);
        }

        webView.Dispose();

        if (!string.IsNullOrWhiteSpace(reason))
        {
            HostLogger.Info("webview", $"Released WebView2 instance ({reason}).");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseCore(reason: null);
    }
}
