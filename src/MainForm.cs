using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard;

internal sealed class MainForm : Form
{
    internal event EventHandler? ExitRequested;
    private readonly DashboardHost _host;
    private AppSettings _settings => _host.Settings;
    private long _navigationGeneration;
    private TaskCompletionSource<bool>? _preferenceFlush;
    private string? _preferenceFlushId;
    private Task<bool>? _preferenceFlushTask;
    private readonly HostMessageRouter _hostMessageRouter;
    private readonly DashboardStatePublisher _statePublisher;
    private readonly Uri _dashboardUri;
    private readonly WebViewTrustPolicy _webViewTrust;
    private readonly WebViewContentUpdate _webViewContentUpdate;
    private readonly bool _enableDevTools;
    private readonly Icon _appIcon;
    private Panel _contentPanel = null!;
    private WebView2? _webView;
    private Rectangle _trayRestoreBounds;
    private FormWindowState _trayRestoreWindowState = FormWindowState.Normal;
    private bool _hiddenToTray;
    private bool _trayTransitionInProgress;
    private bool _showAfterTrayTransition;
    internal bool IsTrayTransitionInProgress => _trayTransitionInProgress;
    private bool _allowClose;
    private bool _initialized;
    private bool _pendingInitialMaximize;
    private bool _dashboardInitialized;
    private Task? _dashboardInitializationTask;
    private int _dashboardInitializationVersion;
    private ulong? _dashboardNavigationId;
    private long _dashboardNavigationStartedAt;
    private TaskCompletionSource<bool>? _dashboardNavigationCompletion;
    private Panel? _dashboardFailurePanel;
    private long _webViewInitializationSequence;
    private long _activeWebViewInitializationId;
    private long _activeWebViewInitializationStartedAt;
    private bool _webViewSuspended;
    private int _dashboardSuspendVersion;
    private readonly System.Windows.Forms.Timer _dashboardDisposeTimer = new() { Interval = DelayedDashboardDisposeMs };
    private readonly int _resizeBorderThickness;
    private readonly int _maximizedContentPadding;
    private const int DelayedDashboardDisposeMs = 60000;

    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCCALCSIZE = 0x0083;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCLIENT = 1;
    private const int HTCAPTION = 2;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;

    private const int CS_DROPSHADOW = 0x00020000;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int SW_SHOWMAXIMIZED = 3;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const int TrayHideAnimationDelayMs = 220;
    private const int WebViewInitializationAttempts = 3;
    private const int EAbortHResult = unchecked((int)0x80004004);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            cp.Style |= WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
            return cp;
        }
    }

    internal MainForm(DashboardHost host, WebViewContentUpdate webViewContentUpdate, bool enableDevTools = false)
    {
        _host = host;
        _dashboardUri = host.DashboardUri;
        _webViewContentUpdate = webViewContentUpdate;
        _enableDevTools = enableDevTools;
        _webViewTrust = new WebViewTrustPolicy(_dashboardUri);
        _statePublisher = new DashboardStatePublisher(
            () => _host.BuildState(WindowState == FormWindowState.Maximized),
            () => _host.BuildRuntimeState(WindowState == FormWindowState.Maximized),
            _host.GetIconCacheMap,
            HasDashboardWebView,
            ShouldHoldDashboardUpdates,
            PostDashboardMessage);

        Text = "Dashboard";
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(244, 244, 245);
        var primaryWorkingArea = (Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position)).WorkingArea;
        var allWorkingAreas = Screen.AllScreens.Select(screen => screen.WorkingArea).ToArray();
        var placement = WindowLayoutHelper.ResolveInitialWindowPlacement(
            _settings.WindowPlacement,
            DeviceDpi,
            primaryWorkingArea,
            allWorkingAreas);
        _resizeBorderThickness = WindowLayoutHelper.ScalePixels(WindowLayoutHelper.BaseResizeBorderThickness, DeviceDpi);
        _maximizedContentPadding = WindowLayoutHelper.ScalePixels(WindowLayoutHelper.BaseMaximizedContentPadding, DeviceDpi);
        MinimumSize = placement.MinimumSize;
        if (placement.RestoredFromSaved)
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = placement.NormalBounds;
            _pendingInitialMaximize = placement.IsMaximized;
        }
        else
        {
            Size = placement.NormalBounds.Size;
            StartPosition = FormStartPosition.CenterScreen;
        }
        _trayRestoreBounds = placement.NormalBounds;
        _trayRestoreWindowState = placement.IsMaximized ? FormWindowState.Maximized : FormWindowState.Normal;
        _appIcon = DesktopUiHelper.LoadAppIcon();
        Icon = _appIcon;

        BuildLayout();
        _hostMessageRouter = new(new HostMessageHandlers
        {
            ExecuteAsync = _host.ExecuteAsync,
            RequestElevation = _host.RequestElevation,
            PreferencesFlushed = (id, success) => { if (id == _preferenceFlushId) _preferenceFlush?.TrySetResult(success); },
            BuildState = () => _host.BuildState(WindowState == FormWindowState.Maximized),
            Preferences = () => _host.Preferences,
            ChooseFile = ChooseCoreFile,
            OpenLocation = (kind, config) => OpenPathLocation(
                config ? _settings.Profile(kind).ConfigPath : _settings.Profile(kind).ExePath,
                config),
            WindowCommand = (type, edge) =>
            {
                switch (type)
                {
                    case HostCommandType.WindowDrag: BeginWindowDrag(); break;
                    case HostCommandType.WindowResize: BeginWindowResize(edge!); break;
                    case HostCommandType.WindowToggleMaximize: ToggleMaximize(); SendWindowChromeState(); break;
                    case HostCommandType.WindowMinimize: MinimizeToTaskbar(); break;
                    case HostCommandType.WindowClose: Close(); break;
                    case HostCommandType.RequestWindowState: SendWindowChromeState(); break;
                }
            },
            CheckAppUpdateAsync = () => _host.CheckForAppUpdateAsync(manual: true),
            OpenAppRelease = _host.OpenAppReleasePage,
            OpenCoreRepository = _host.OpenCoreRepositoryPage,
            OpenCoreRelease = _host.OpenCoreReleasePage
        });
        BindEvents();
    }

    protected override async void OnShown(EventArgs e)
    {
        var shownStartedAt = Stopwatch.GetTimestamp();
        base.OnShown(e);

        if (_initialized)
        {
            return;
        }

        _initialized = true;
        if (_pendingInitialMaximize)
        {
            _pendingInitialMaximize = false;
            UpdateMaximizedBounds();
            WindowState = FormWindowState.Maximized;
        }
        else if (WindowState == FormWindowState.Normal)
        {
            RememberTrayRestoreState();
        }
        RefreshStatus();
        await EnsureDashboardInitializedAsync("window-shown");

        HostOperationLogger.Diagnostic("performance", $"host:onShown durationMs={Stopwatch.GetElapsedTime(shownStartedAt).TotalMilliseconds:0}");
    }

    private void BuildLayout()
    {
        _contentPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        Controls.Add(_contentPanel);
    }

    private void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            WindowState = FormWindowState.Normal;
            return;
        }

        UpdateMaximizedBounds();
        WindowState = FormWindowState.Maximized;
    }

    private void BeginWindowDrag()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        ReleaseCapture();
        _ = SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
    }

    private void BeginWindowResize(string edge)
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Maximized)
        {
            return;
        }

        var hitTest = GetResizeHitTest(edge);
        if (hitTest == HTCLIENT)
        {
            return;
        }

        BeginWindowResize(hitTest);
    }

    private void BeginWindowResize(int hitTest)
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Maximized || hitTest == HTCLIENT)
        {
            return;
        }

        ReleaseCapture();
        _ = SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(hitTest), IntPtr.Zero);
    }

    private static int GetResizeHitTest(string edge)
    {
        return edge switch
        {
            "left" => HTLEFT,
            "right" => HTRIGHT,
            "top" => HTTOP,
            "bottom" => HTBOTTOM,
            "topLeft" => HTTOPLEFT,
            "topRight" => HTTOPRIGHT,
            "bottomLeft" => HTBOTTOMLEFT,
            "bottomRight" => HTBOTTOMRIGHT,
            _ => HTCLIENT
        };
    }

    private void UpdateMaximizedBounds()
    {
        var screen = Screen.FromHandle(Handle);
        MaximizedBounds = screen.WorkingArea;
    }

    private Task EnsureDashboardInitializedAsync(string trigger)
    {
        if (_dashboardInitialized && HasDashboardWebView())
        {
            return Task.CompletedTask;
        }

        if (_dashboardInitializationTask is { IsCompleted: false })
        {
            return _dashboardInitializationTask;
        }

        _dashboardInitializationTask = InitializeDashboardAsync(trigger);
        return _dashboardInitializationTask;
    }

    private async Task InitializeDashboardAsync(string trigger)
    {
        var version = ++_dashboardInitializationVersion;
        HideDashboardFailure();
        if (!HasDashboardWebView() && !await InitializeWebViewAsync(trigger))
        {
            if (version == _dashboardInitializationVersion && !IsDisposed && !Disposing)
            {
                if (_webView is { } failedView) ResetFailedWebView(failedView);
                ShowDashboardFailure();
            }
            return;
        }
        if (version != _dashboardInitializationVersion || IsDisposed || Disposing) return;

        if (await LoadDashboardAsync() && version == _dashboardInitializationVersion) RefreshStatus();
    }

    private void ShowDashboardFailure()
    {
        _dashboardInitialized = false;
        if (_dashboardFailurePanel is null)
        {
            _dashboardFailurePanel = new Panel { Dock = DockStyle.Fill, Name = "dashboardLoadFailure" };
            var retry = new Button { Text = "重试加载 Dashboard", Name = "retryDashboard", AutoSize = true, Dock = DockStyle.Top };
            retry.Click += async (_, _) => await EnsureDashboardInitializedAsync("visible-retry");
            _dashboardFailurePanel.Controls.Add(retry);
            _dashboardFailurePanel.Controls.Add(new Label
            {
                Text = "Dashboard 加载失败。请重试，或从托盘重新打开窗口。",
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(16)
            });
            _contentPanel.Controls.Add(_dashboardFailurePanel);
        }
        _dashboardFailurePanel.Show();
        _dashboardFailurePanel.BringToFront();
    }

    private void HideDashboardFailure() => _dashboardFailurePanel?.Hide();

    private void BindEvents()
    {
        _host.StateChanged += OnHostStateChanged;
        _host.RuntimeStateChanged += OnHostRuntimeStateChanged;
        _host.LogReceived += OnHostLogReceived;
        _host.IconCacheChanged += OnHostIconCacheChanged;
        _host.NoticeRequested += OnHostNoticeRequested;
        _host.AppUpdateResultRequested += OnAppUpdateResultRequested;
        _dashboardDisposeTimer.Tick += async (_, _) =>
        {
            _dashboardDisposeTimer.Stop();
            var version = _dashboardSuspendVersion;
            var view = _webView;
            if (_settings.DesktopOptions.LightweightMode && _hiddenToTray && !Visible && !_trayTransitionInProgress
                && await FlushPreferencesAsync()
                && version == _dashboardSuspendVersion && ReferenceEquals(view, _webView)
                && _settings.DesktopOptions.LightweightMode && _hiddenToTray && !Visible && !_trayTransitionInProgress)
                DisposeDashboardView();
        };
    }

    private void OnHostStateChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(SendStateToDashboard);
    }

    private void OnHostRuntimeStateChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(RefreshStatus);
    }

    private void OnHostLogReceived(object? sender, string entry)
    {
        RunOnUiThread(() => _statePublisher.QueueLogAppend(entry));
    }

    private void OnHostIconCacheChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(_statePublisher.SendIconCacheUpdated);
    }

    private void OnHostNoticeRequested(object? sender, HostNotice notice)
    {
        RunOnUiThread(() => ShowDashboardNotice(notice));
    }

    private void OnAppUpdateResultRequested(object? sender, object message)
    {
        RunOnUiThread(() => PostDashboardMessage(message));
    }

    private void MinimizeToTaskbar()
    {
        if (_trayTransitionInProgress)
        {
            return;
        }

        _hiddenToTray = false;
        ShowInTaskbar = true;
        MinimizeWindowWithAnimation();
    }

    private void MinimizeWindowWithAnimation()
    {
        if (!IsHandleCreated)
        {
            WindowState = FormWindowState.Minimized;
            return;
        }

        _ = ShowWindowAsync(Handle, SW_MINIMIZE);
    }

    private void RestoreWindowWithAnimation()
    {
        if (!IsHandleCreated)
        {
            WindowState = _trayRestoreWindowState == FormWindowState.Maximized
                ? FormWindowState.Maximized
                : FormWindowState.Normal;
            return;
        }

        var command = _trayRestoreWindowState == FormWindowState.Maximized
            ? SW_SHOWMAXIMIZED
            : SW_RESTORE;
        _ = ShowWindowAsync(Handle, command);
    }

    private void EnsureWebViewCreated()
    {
        CancelDelayedDashboardDispose();
        if (_webView is not null && !_webView.IsDisposed)
        {
            return;
        }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty
        };
        _contentPanel.Controls.Add(_webView);
        _webView.BringToFront();
    }

    private bool HasDashboardWebView()
    {
        return _webView?.CoreWebView2 is not null;
    }

    private async Task<bool> InitializeWebViewAsync(string trigger)
    {
        var initializationId = Interlocked.Increment(ref _webViewInitializationSequence);
        HostOperationLogger.Diagnostic(
            "performance",
            $"webview:initializationStarted id={initializationId} trigger={trigger}");
        var startedAt = Stopwatch.GetTimestamp();
        _activeWebViewInitializationId = initializationId;
        _activeWebViewInitializationStartedAt = startedAt;
        for (var attempt = 1; attempt <= WebViewInitializationAttempts; attempt++)
        {
            var stage = "control";
            var stageStartedAt = Stopwatch.GetTimestamp();
            EnsureWebViewCreated();
            var controlMs = Stopwatch.GetElapsedTime(stageStartedAt).TotalMilliseconds;
            var webView = _webView;
            if (webView is null)
            {
                return false;
            }

            try
            {
                stage = "profile";
                stageStartedAt = Stopwatch.GetTimestamp();
                _webViewContentUpdate.PrepareUserDataDirectory();
                var profileMs = Stopwatch.GetElapsedTime(stageStartedAt).TotalMilliseconds;

                stage = "environment";
                stageStartedAt = Stopwatch.GetTimestamp();
                var environment = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: _webViewContentUpdate.UserDataFolder);
                var environmentMs = Stopwatch.GetElapsedTime(stageStartedAt).TotalMilliseconds;

                stage = "controller";
                stageStartedAt = Stopwatch.GetTimestamp();
                await webView.EnsureCoreWebView2Async(environment);
                var controllerMs = Stopwatch.GetElapsedTime(stageStartedAt).TotalMilliseconds;
                if (!ReferenceEquals(webView, _webView) || webView.CoreWebView2 is null)
                {
                    return false;
                }

                stage = "settings";
                stageStartedAt = Stopwatch.GetTimestamp();
                webView.CoreWebView2.Settings.AreDevToolsEnabled = ShouldEnableDevTools(_enableDevTools);
                webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                webView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
                var settingsMs = Stopwatch.GetElapsedTime(stageStartedAt).TotalMilliseconds;

                webView.CoreWebView2.ContextMenuRequested += OnDashboardContextMenuRequested;
                webView.CoreWebView2.NavigationStarting += OnDashboardNavigationStarting;
                webView.CoreWebView2.NavigationCompleted += OnDashboardNavigationCompleted;
                webView.CoreWebView2.NewWindowRequested += OnDashboardNewWindowRequested;
                webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
                HostOperationLogger.Info(
                    "performance",
                    $"webview:initialized id={initializationId} trigger={trigger} attempt={attempt} "
                        + $"controlMs={controlMs:0.0} profileMs={profileMs:0.0} "
                        + $"environmentMs={environmentMs:0.0} controllerMs={controllerMs:0.0} "
                        + $"settingsMs={settingsMs:0.0} "
                        + $"totalMs={Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0.0} "
                        + $"runtime={environment.BrowserVersionString}");
                return true;
            }
            catch (Exception ex) when (IsWebViewInitializationAborted(ex))
            {
                var message = $"WebView2 initialization was canceled; id={initializationId} trigger={trigger} "
                    + $"attempt={attempt}/{WebViewInitializationAttempts} stage={stage} "
                    + $"totalMs={Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0.0}; rebuilding control.";
                if (attempt == WebViewInitializationAttempts)
                {
                    HostOperationLogger.Error("webview", message, ex);
                }
                else
                {
                    HostOperationLogger.Diagnostic("webview", message);
                }
                ResetFailedWebView(webView);
                if (attempt == WebViewInitializationAttempts || IsDisposed || Disposing)
                {
                    return false;
                }

                await Task.Delay(150 * attempt);
            }
            catch (WebView2RuntimeNotFoundException ex)
            {
                ShowWebViewRuntimeMissingMessage(ex);
                HostOperationLogger.Error("webview", "WebView2 Runtime was not found.", ex);
                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    "WebView2 初始化失败，Dashboard 暂时无法显示界面。\n\n"
                        + $"详细错误：{ex.Message}",
                    "WebView2 初始化失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                HostOperationLogger.Error("webview", "Failed to initialize WebView2.", ex);
                return false;
            }
        }

        return false;
    }

    private static readonly HashSet<string> BlockedContextMenuItemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "back",
        "forward",
        "reload",
        "saveAs",
        "print",
        "cast",
        "share",
        "webCapture",
        "webSelect",
        "createQrCode",
        "viewSource",
        "inspectElement",
        "openLinkInNewWindow",
        "openLinkInNewTab",
        "openLinkInNewTabGroup",
        "openLinkInPrivateWindow",
        "saveLinkAs",
        "saveImageAs",
        "copyImage",
        "copyImageLocation",
        "openImageInNewTab",
        "searchWeb",
        "searchTheWeb",
        "translate",
        "readAloud",
        "other",
        "moreTools",
        "addToCollections",
        "sendToMyDevices"
    };

    private static bool IsDebugBuild
    {
        get
        {
#if DEBUG
            return true;
#else
            return false;
#endif
        }
    }

    internal static bool ShouldEnableDevTools(bool cliEnabled, bool isDebugBuild) => cliEnabled || isDebugBuild;

    internal static bool ShouldEnableDevTools(bool cliEnabled) => ShouldEnableDevTools(cliEnabled, IsDebugBuild);

    internal static bool ShouldRemoveContextMenuItem(string? name, bool allowDevTools)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (allowDevTools && string.Equals(name, "inspectElement", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return BlockedContextMenuItemNames.Contains(name);
    }

    internal static List<int> FindContextMenuIndicesToRemove(
        IReadOnlyList<(string Name, bool IsSeparator)> items,
        bool allowDevTools)
    {
        var kept = new bool[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            kept[i] = items[i].IsSeparator || !ShouldRemoveContextMenuItem(items[i].Name, allowDevTools);
        }

        // Remove leading, trailing, and consecutive separators left over after filtering.
        var lastKeptWasSeparator = true;
        for (var i = 0; i < items.Count; i++)
        {
            if (!kept[i])
            {
                continue;
            }

            if (items[i].IsSeparator)
            {
                if (lastKeptWasSeparator)
                {
                    kept[i] = false;
                }
                else
                {
                    lastKeptWasSeparator = true;
                }
            }
            else
            {
                lastKeptWasSeparator = false;
            }
        }

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (!kept[i])
            {
                continue;
            }

            if (items[i].IsSeparator)
            {
                kept[i] = false;
                continue;
            }

            break;
        }

        var removeIndices = new List<int>();
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (!kept[i])
            {
                removeIndices.Add(i);
            }
        }

        return removeIndices;
    }

    private void OnDashboardContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var allowDevTools = ShouldEnableDevTools(_enableDevTools);
        var items = e.MenuItems;
        var snapshot = new (string Name, bool IsSeparator)[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            snapshot[i] = (item.Name, item.Kind == CoreWebView2ContextMenuItemKind.Separator);
        }

        foreach (var index in FindContextMenuIndicesToRemove(snapshot, allowDevTools))
        {
            items.RemoveAt(index);
        }

        if (items.Count == 0)
        {
            e.Handled = true;
        }
    }

    internal static bool IsWebViewInitializationAborted(Exception exception)
    {
        return exception is COMException { HResult: EAbortHResult }
            || exception.GetBaseException() is COMException { HResult: EAbortHResult };
    }

    private void ResetFailedWebView(WebView2 webView)
    {
        if (ReferenceEquals(webView, _webView))
        {
            _contentPanel.Controls.Remove(webView);
            _webView = null;
        }

        webView.Dispose();
    }

    private void ShowWebViewRuntimeMissingMessage(Exception exception)
    {
        MessageBox.Show(
            this,
            "Dashboard 需要 Microsoft Edge WebView2 Runtime 才能显示界面。\n\n"
                + "请安装 WebView2 Runtime 后重新打开 Dashboard：\n"
                + "https://developer.microsoft.com/microsoft-edge/webview2/\n\n"
                + $"详细错误：{exception.Message}",
            "缺少 WebView2 Runtime",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    private Task<bool> LoadDashboardAsync()
    {
        var coreWebView = _webView?.CoreWebView2;
        if (coreWebView is null) return Task.FromResult(false);

        _dashboardInitialized = false;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dashboardNavigationCompletion = completion;
        try
        {
            // An error document can retain the dashboard URL. Navigating to that
            // same URL/fragment may only change its hash, so force a real reload.
            if (_webViewTrust.IsTrustedDocument(coreWebView.Source)) coreWebView.Reload();
            else coreWebView.Navigate(new Uri(_dashboardUri, "#/core").ToString());
        }
        catch (Exception error)
        {
            HostOperationLogger.Error("webview", "Failed to navigate to Dashboard.", error);
            ShowDashboardFailure();
            completion.TrySetResult(false);
        }
        return completion.Task;
    }

    private void OnDashboardNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        var current = _webView?.CoreWebView2;
        if (current is null || !ReferenceEquals(sender, current) || args.NavigationId != _dashboardNavigationId) return;

        HostOperationLogger.Info(
            "performance",
            $"webview:navigationCompleted id={_activeWebViewInitializationId} success={args.IsSuccess} "
                + $"status={args.WebErrorStatus} navigationMs={Stopwatch.GetElapsedTime(_dashboardNavigationStartedAt).TotalMilliseconds:0.0} "
                + $"totalMs={Stopwatch.GetElapsedTime(_activeWebViewInitializationStartedAt).TotalMilliseconds:0.0}");
        _dashboardInitialized = args.IsSuccess && _webViewTrust.IsTrustedDocument(current.Source);
        _dashboardNavigationCompletion?.TrySetResult(_dashboardInitialized);
        if (_dashboardInitialized)
        {
            HideDashboardFailure();
            SendStateToDashboard();
        }
        else ShowDashboardFailure();
    }

    private void OnDashboardNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var current = _webView?.CoreWebView2;
        if (!ReferenceEquals(sender, current) || current is null)
        {
            e.Cancel = true;
            return;
        }

        var target = _webViewTrust.ClassifyNavigation(e.Uri);
        if (target == DashboardNavigationTarget.Dashboard)
        {
            _dashboardNavigationId = e.NavigationId;
            _dashboardNavigationStartedAt = Stopwatch.GetTimestamp();
            _dashboardInitialized = false;
            HideDashboardFailure();
            Interlocked.Increment(ref _navigationGeneration);
            _dashboardSuspendVersion++;
            _preferenceFlush?.TrySetResult(false);
            return;
        }

        e.Cancel = true;
        // Redirects and programmatic navigation cannot launch arbitrary applications.
        if (target == DashboardNavigationTarget.ExternalWeb && e.IsUserInitiated && !e.IsRedirected
            && _webViewTrust.IsTrustedDocument(current.Source))
        {
            OpenExternalWebLink(e.Uri);
        }
    }

    private void OnDashboardNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        var current = _webView?.CoreWebView2;
        if (current is null || !ReferenceEquals(sender, current) || !e.IsUserInitiated
            || !_webViewTrust.IsTrustedDocument(current.Source)) return;

        switch (_webViewTrust.ClassifyNavigation(e.Uri))
        {
            case DashboardNavigationTarget.Dashboard:
                current.Navigate(e.Uri);
                break;
            case DashboardNavigationTarget.ExternalWeb:
                OpenExternalWebLink(e.Uri);
                break;
        }
    }

    private void OpenExternalWebLink(string address)
    {
        if (_webViewTrust.ClassifyNavigation(address) != DashboardNavigationTarget.ExternalWeb) return;
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            HostOperationLogger.Error("webview", "Failed to open external web link.", ex);
            ShowDashboardNotice(new HostNotice(HostResultCode.ExternalLinkOpenFailed, ex.Message, "error"));
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var current = _webView?.CoreWebView2;
        if (!_webViewTrust.CanReceiveMessage(sender, current, e.Source, current?.Source))
        {
            // Do not log untrusted payloads or URLs, which may contain credentials.
            HostOperationLogger.Info("host-bridge", "Rejected message from an untrusted or obsolete document.");
            return;
        }

        try
        {
            var generation = Interlocked.Read(ref _navigationGeneration);
            await _hostMessageRouter.RouteAsync(e.WebMessageAsJson, message =>
            {
                if (generation == Interlocked.Read(ref _navigationGeneration) && ReferenceEquals(current, _webView?.CoreWebView2))
                    PostDashboardMessage(message);
            });
        }
        catch (Exception ex)
        {
            HostOperationLogger.Error("host-bridge", "Failed to process dashboard message.", ex);
            ShowDashboardNotice(new HostNotice(HostResultCode.OperationFailed, ex.Message, "error"));
        }
    }

    private void RunOnUiThread(Action action) => DesktopUiHelper.RunOnUiThread(this, action, requireHandle: true);

    private void RefreshStatus()
    {
        _statePublisher.SendRuntimeState();
    }

    private void SendStateToDashboard()
    {
        _statePublisher.SendState();
    }

    private void ShowDashboardNotice(HostNotice notice)
    {
        _statePublisher.ShowNotice(notice);
    }

    private void SendWindowChromeState()
    {
        _statePublisher.SendWindowChromeState(WindowState == FormWindowState.Maximized);
    }

    private bool ShouldHoldDashboardUpdates()
    {
        return _webViewSuspended
            || _hiddenToTray
            || !Visible
            || WindowState == FormWindowState.Minimized;
    }

    internal Task<bool> FlushPreferencesAsync()
    {
        if (_webView?.CoreWebView2 is null || _webViewSuspended) return Task.FromResult(true);
        if (_preferenceFlushTask is { IsCompleted: false }) return _preferenceFlushTask;
        return _preferenceFlushTask = FlushPreferencesOwnedAsync();
    }

    private async Task<bool> FlushPreferencesOwnedAsync()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _preferenceFlush = pending;
        _preferenceFlushId = "flush-" + Guid.NewGuid().ToString("N");
        try
        {
            PostDashboardMessage(HostOutboundMessage.FlushPreferences(_preferenceFlushId));
            var saved = await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!saved) _host.ShowNotice(HostResultCode.PreferencesFlushPending, severity: "warning");
            return saved;
        }
        catch (Exception error)
        {
            HostOperationLogger.Error("settings", "Preferences did not flush before view suspension.", error);
            return false;
        }
        finally
        {
            if (ReferenceEquals(_preferenceFlush, pending)) { _preferenceFlush = null; _preferenceFlushId = null; }
        }
    }

    private async void SuspendDashboard()
    {
        var coreWebView = _webView?.CoreWebView2;
        if (_webViewSuspended || coreWebView is null)
        {
            return;
        }

        var suspendVersion = ++_dashboardSuspendVersion;
        _statePublisher.MarkDirty();

        try
        {
            if (!await FlushPreferencesAsync() || suspendVersion != _dashboardSuspendVersion
                || !ReferenceEquals(coreWebView, _webView?.CoreWebView2) || !ShouldHoldDashboardUpdates()) return;
            var suspended = await coreWebView.TrySuspendAsync();
            if (suspendVersion != _dashboardSuspendVersion || !ShouldHoldDashboardUpdates())
            {
                if (suspended)
                {
                    coreWebView.Resume();
                }

                return;
            }

            _webViewSuspended = suspended;
        }
        catch
        {
            _webViewSuspended = false;
        }
    }

    private void ResumeDashboard()
    {
        var coreWebView = _webView?.CoreWebView2;
        if (coreWebView is null)
        {
            return;
        }

        _dashboardSuspendVersion++;

        try
        {
            if (_webViewSuspended)
            {
                coreWebView.Resume();
                _webViewSuspended = false;
            }
        }
        catch
        {
            _webViewSuspended = false;
        }

        FlushDashboardUpdates();
    }

    private void DisposeDashboardView()
    {
        CancelDelayedDashboardDispose();
        _dashboardSuspendVersion++;
        _preferenceFlush?.TrySetResult(false);
        _statePublisher.MarkDirty();
        _webViewSuspended = false;
        _dashboardInitialized = false;
        _dashboardInitializationVersion++;
        _dashboardInitializationTask = null;
        _dashboardNavigationId = null;
        _dashboardNavigationCompletion?.TrySetResult(false);
        _dashboardNavigationCompletion = null;
        HideDashboardFailure();

        var webView = _webView;
        if (webView is null)
        {
            return;
        }

        _contentPanel.Controls.Remove(webView);
        _webView = null;
        webView.Dispose();
        HostOperationLogger.Diagnostic(
            "performance",
            $"webview:disposed id={_activeWebViewInitializationId} reason=lightweight-timeout");
    }

    private void ScheduleDashboardViewDispose()
    {
        _dashboardDisposeTimer.Stop();
        _dashboardDisposeTimer.Interval = DelayedDashboardDisposeMs;
        _dashboardDisposeTimer.Start();
    }

    private void CancelDelayedDashboardDispose()
    {
        if (_dashboardDisposeTimer.Enabled)
        {
            _dashboardDisposeTimer.Stop();
        }
    }

    private void FlushDashboardUpdates()
    {
        _statePublisher.Flush();
    }

    private void PostDashboardMessage(object message)
    {
        var coreWebView = _webView?.CoreWebView2;
        if (coreWebView is null || !_webViewTrust.IsTrustedDocument(coreWebView.Source))
        {
            return;
        }

        coreWebView.PostWebMessageAsJson(HostBridgeJson.Serialize(message));
    }

    private string? ChooseCoreFile(CoreKind kind, bool config)
    {
        using var dialog = new OpenFileDialog
        {
            Title = config ? "选择配置文件" : $"选择 {AppSettings.WireKind(kind)} 内核",
            Filter = config
                ? kind == CoreKind.SingBox ? "JSON config|*.json|All files|*.*" : "YAML config|*.yaml;*.yml|All files|*.*"
                : "Executable|*.exe|All files|*.*"
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private void OpenPathLocation(string path, bool isConfig)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            ShowDashboardNotice(new HostNotice(
                isConfig ? HostResultCode.ConfigPathMissing : HostResultCode.CorePathMissing,
                Severity: "warning"));
            return;
        }

        var fullPath = Path.GetFullPath(path);
        if (File.Exists(fullPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"")
            {
                UseShellExecute = true
            });
            return;
        }

        var directory = Directory.Exists(fullPath)
            ? fullPath
            : Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"")
            {
                UseShellExecute = true
            });
            ShowDashboardNotice(new HostNotice(
                isConfig ? HostResultCode.ConfigFileMissingOpenedFolder : HostResultCode.CoreFileMissingOpenedFolder,
                Severity: "info"));
            return;
        }

        ShowDashboardNotice(new HostNotice(
            isConfig ? HostResultCode.ConfigLocationNotFound : HostResultCode.CoreLocationNotFound,
            Severity: "warning"));
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        UpdateMaximizedBounds();
        if (WindowState == FormWindowState.Normal)
        {
            RememberTrayRestoreState();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ApplyWindowChrome();

        if (WindowState != FormWindowState.Minimized)
        {
            ResumeDashboard();
            RememberTrayRestoreState();
            SendWindowChromeState();
        }
        else
        {
            SuspendDashboard();
        }

    }

    private void RememberTrayRestoreState()
    {
        if (!Visible || WindowState == FormWindowState.Minimized)
        {
            return;
        }

        _trayRestoreWindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Maximized
            : FormWindowState.Normal;
        if (WindowState == FormWindowState.Normal)
        {
            _trayRestoreBounds = Bounds;
        }
        else if (!RestoreBounds.IsEmpty && RestoreBounds.Width > 0 && RestoreBounds.Height > 0)
        {
            _trayRestoreBounds = RestoreBounds;
        }
    }

    internal WindowPlacement? CaptureCurrentWindowPlacement()
    {
        var allWorkingAreas = Screen.AllScreens.Select(screen => screen.WorkingArea).ToArray();
        return WindowLayoutHelper.CaptureWindowPlacement(
            WindowState,
            Visible,
            Bounds,
            RestoreBounds,
            _trayRestoreBounds,
            _trayRestoreWindowState,
            allWorkingAreas);
    }

    internal Task PersistWindowPlacementAsync(CancellationToken token = default)
    {
        var placement = CaptureCurrentWindowPlacement();
        return placement is null
            ? Task.CompletedTask
            : _host.SaveWindowPlacementAsync(placement, token);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        HostOperationLogger.Diagnostic(
            "window-lifecycle",
            $"formClosing reason={e.CloseReason} allowClose={_allowClose} minimizeToTray={_settings.DesktopOptions.MinimizeToTray} visible={Visible} windowState={WindowState}");
        if (!_allowClose && _settings.DesktopOptions.MinimizeToTray && ShouldHideToTrayOnClose(e.CloseReason))
        {
            e.Cancel = true;
            HostOperationLogger.Diagnostic("window-lifecycle", "formClosing cancelled; hiding to tray.");
            HideToTray();
            return;
        }

        if (!_allowClose && ShouldHideToTrayOnClose(e.CloseReason))
        {
            e.Cancel = true;
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (!_allowClose)
        {
            // OS shutdown / Task Manager close path bypasses DashboardApplicationContext.FinishExitAsync;
            // track best-effort save under host shutdown tracker so disposal waits for completion.
            _ = _host.SaveWindowPlacementTrackedAsync(CaptureCurrentWindowPlacement());
        }
        base.OnFormClosing(e);
    }

    private static bool ShouldHideToTrayOnClose(CloseReason closeReason)
    {
        return closeReason is CloseReason.UserClosing or CloseReason.None;
    }

    private async void HideToTray(bool animate = true)
    {
        if (_hiddenToTray || _trayTransitionInProgress)
        {
            return;
        }

        RememberTrayRestoreState();
        _ = _host.SaveWindowPlacementTrackedAsync(CaptureCurrentWindowPlacement());
        _trayTransitionInProgress = true;
        try
        {
            _hiddenToTray = true;
            if (animate && Visible && WindowState != FormWindowState.Minimized)
            {
                MinimizeWindowWithAnimation();
                await Task.Delay(TrayHideAnimationDelayMs);
            }
            else if (WindowState != FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Minimized;
            }

            if (IsDisposed || _showAfterTrayTransition)
            {
                return;
            }

            Hide();
            if (_settings.DesktopOptions.LightweightMode)
            {
                ScheduleDashboardViewDispose();
            }
        }
        finally
        {
            CompleteTrayTransition();
        }
    }

    private void CompleteTrayTransition()
    {
        _trayTransitionInProgress = false;
        var show = _showAfterTrayTransition;
        _showAfterTrayTransition = false;
        if (show && !IsDisposed && !Disposing && !_allowClose) ShowFromTray();
    }

    public void ShowFromTray()
    {
        var requestedAt = Stopwatch.GetTimestamp();
        var dashboardReady = HasDashboardWebView();
        HostOperationLogger.Diagnostic(
            "performance",
            $"tray:showRequested dashboardReady={dashboardReady} visible={Visible} windowState={WindowState}");
        CancelDelayedDashboardDispose();
        if (_trayTransitionInProgress)
        {
            _showAfterTrayTransition = true;
            return;
        }

        _hiddenToTray = false;
        if (Visible && WindowState != FormWindowState.Minimized)
        {
            ResumeDashboard();
            Activate();
            BringToFront();
            _ = EnsureDashboardInitializedAsync("tray-visible");
            HostOperationLogger.Diagnostic(
                "performance",
                $"tray:showDispatched dashboardReady={dashboardReady} durationMs={Stopwatch.GetElapsedTime(requestedAt).TotalMilliseconds:0.0}");
            return;
        }

        ShowPreparedDashboardFromTray(requestedAt, dashboardReady);
    }

    private void ShowPreparedDashboardFromTray(long requestedAt, bool dashboardReady)
    {
        ResumeDashboard();
        _trayTransitionInProgress = true;
        try
        {
            _hiddenToTray = false;
            Opacity = 1;

            if (_trayRestoreWindowState != FormWindowState.Maximized && !_trayRestoreBounds.IsEmpty)
            {
                Bounds = _trayRestoreBounds;
            }

            if (!Visible)
            {
                WindowState = FormWindowState.Minimized;
                Show();
            }

            RestoreWindowWithAnimation();
            ResumeDashboard();
            Activate();
            BringToFront();
            _ = EnsureDashboardInitializedAsync("tray-restore");
            HostOperationLogger.Diagnostic(
                "performance",
                $"tray:showDispatched dashboardReady={dashboardReady} durationMs={Stopwatch.GetElapsedTime(requestedAt).TotalMilliseconds:0.0}");
        }
        finally
        {
            CompleteTrayTransition();
        }
    }

    internal void CloseForApplicationExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        HostOperationLogger.Diagnostic("window-lifecycle", $"formClosed reason={e.CloseReason}");
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _host.StateChanged -= OnHostStateChanged;
            _host.RuntimeStateChanged -= OnHostRuntimeStateChanged;
            _host.LogReceived -= OnHostLogReceived;
            _host.IconCacheChanged -= OnHostIconCacheChanged;
            _host.NoticeRequested -= OnHostNoticeRequested;
            _host.AppUpdateResultRequested -= OnAppUpdateResultRequested;
            DisposeDashboardView();
            _statePublisher.Dispose();
            _dashboardDisposeTimer.Dispose();
            _appIcon.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateMaximizedBounds();
        ApplyWindowChrome();
    }

    private void ApplyWindowChrome()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        var renderingPolicy = DesktopUiHelper.DwmncrpEnabled;
        _ = DesktopUiHelper.DwmSetWindowAttribute(Handle, DesktopUiHelper.DwmwaNcRenderingPolicy, ref renderingPolicy, sizeof(int));

        var cornerPreference = WindowState == FormWindowState.Maximized
            ? DesktopUiHelper.DwmwcpDoNotRound
            : DesktopUiHelper.DwmwcpRound;
        _ = DesktopUiHelper.DwmSetWindowAttribute(Handle, DesktopUiHelper.DwmwaWindowCornerPreference, ref cornerPreference, sizeof(int));

        var margins = WindowState == FormWindowState.Maximized
            ? DesktopUiHelper.DwmMargins.Empty
            : new DesktopUiHelper.DwmMargins(1);
        _ = DesktopUiHelper.DwmExtendFrameIntoClientArea(Handle, ref margins);

        _contentPanel.Padding = WindowState == FormWindowState.Maximized
            ? new Padding(_maximizedContentPadding)
            : Padding.Empty;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == WM_NCHITTEST)
        {
            var clientPoint = PointToClient(GetScreenPointFromLParam(m.LParam));
            m.Result = HitTestClientPoint(clientPoint);
            return;
        }

        base.WndProc(ref m);
    }

    private IntPtr HitTestClientPoint(Point point)
    {
        if (WindowState != FormWindowState.Maximized)
        {
            var left = point.X >= 0 && point.X < _resizeBorderThickness;
            var right = point.X <= ClientSize.Width && point.X >= ClientSize.Width - _resizeBorderThickness;
            var top = point.Y >= 0 && point.Y < _resizeBorderThickness;
            var bottom = point.Y <= ClientSize.Height && point.Y >= ClientSize.Height - _resizeBorderThickness;

            if (top && left) return HTTOPLEFT;
            if (top && right) return HTTOPRIGHT;
            if (bottom && left) return HTBOTTOMLEFT;
            if (bottom && right) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
        }

        return HTCLIENT;
    }

    private static Point GetScreenPointFromLParam(IntPtr lParam)
    {
        var value = lParam.ToInt64();
        return new Point(unchecked((short)(value & 0xffff)), unchecked((short)((value >> 16) & 0xffff)));
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
