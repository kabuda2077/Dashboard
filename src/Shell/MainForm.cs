using System.Diagnostics;
using System.Runtime.InteropServices;
using Dashboard.Bridge;
using Dashboard.Core;
using Dashboard.Diagnostics;

namespace Dashboard.Shell;

internal sealed partial class MainForm : Form
{
    private const int WmNcCalcSize = 0x0083;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtClient = 1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private const int CsDropShadow = 0x00020000;
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsSysMenu = 0x00080000;
    private const int WsMinimizeBox = 0x00020000;
    private const int WsMaximizeBox = 0x00010000;

    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmncrpEnabled = 2;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;

    internal static readonly TimeSpan DefaultTrayWebViewReleaseDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SplashRevealTimeout = TimeSpan.FromMilliseconds(2500);
    private static readonly Color LightSurfaceColor = Color.FromArgb(245, 245, 247);
    private static readonly Color DarkSurfaceColor = Color.FromArgb(24, 24, 27);

    private readonly SettingsStore _settings;
    private readonly CoreManager _core;
    private readonly RoutingProbe _routingProbe;
    private readonly IconCacheService _iconCache;
    private readonly LaunchOptions _launchOptions;
    private readonly Panel _contentPanel;
    private readonly Panel _webViewHostPanel;
    private readonly StartupSplashOverlay _splashOverlay;
    private readonly WebBridge _bridge;
    private readonly WebViewController _webView;
    private readonly TrayController _tray;
    private readonly Icon _appIcon;
    private readonly SemaphoreSlim _autostartGate = new(1, 1);
    private readonly System.Windows.Forms.Timer _trayReleaseTimer;

    private int _resizeBorderThickness;
    private int _maximizedContentPadding;
    private Rectangle _trayRestoreBounds;
    private FormWindowState _restoreWindowState = FormWindowState.Normal;
    private bool _pendingInitialMaximize;
    private bool _startHidden;
    private bool _allowClose;
    private bool _exiting;
    private bool _hiddenToTray;
    private bool _initialized;
    private bool _autostartUpdating;
    private bool _windowUiReady;
    private int _windowUiReadyLifecycleVersion = -1;
    private bool _needsStateResyncAfterTray;
    private bool _splashInitInFlight;
    private TaskCompletionSource? _windowReadyTcs;
    private Panel? _failurePanel;
    private Label? _failureLabel;

    internal event EventHandler? WebViewReadyForTest;
    internal WebViewController WebViewControllerForTest => _webView;
    internal bool IsSplashVisibleForTest => _splashOverlay.Visible;
    internal bool IsWebViewUiReadyForTest => IsWebViewUiReadyForCurrentLifecycle;
    internal void RequestExitForTest() => RequestExit();

    public MainForm(
        SettingsStore settings,
        CoreManager core,
        LaunchOptions launchOptions,
        string? webViewUserDataDirectory = null,
        string? dashboardDirectory = null,
        string? iconCacheDirectory = null,
        TimeSpan? trayWebViewReleaseDelay = null)
    {
        _settings = settings;
        _core = core;
        _launchOptions = launchOptions;

        Text = "Dashboard";
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(244, 244, 245);

        var primaryWorkArea = (Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position)).WorkingArea;
        var allWorkAreas = Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
        var placement = WindowLayoutHelper.ResolveInitialWindowPlacement(
            _settings.Current.WindowPlacement,
            DeviceDpi,
            primaryWorkArea,
            allWorkAreas);

        UpdateDpiMetrics(DeviceDpi);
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
        _restoreWindowState = placement.IsMaximized ? FormWindowState.Maximized : FormWindowState.Normal;

        var shouldStartCore = _settings.Current.StartCoreOnLaunch || launchOptions.StartCore;
        var willRelaunchElevated = shouldStartCore
            && _core.RequiresElevationToStart()
            && !ElevationHandoff.IsRunningAsAdministrator();
        _startHidden = launchOptions.StartMinimized || willRelaunchElevated;

        _appIcon = LoadAppIcon();
        Icon = _appIcon;

        _contentPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        Controls.Add(_contentPanel);

        _webViewHostPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _contentPanel.Controls.Add(_webViewHostPanel);

        _routingProbe = new RoutingProbe(_settings, _core);

        var resolvedIconCacheDir = !string.IsNullOrWhiteSpace(iconCacheDirectory)
            ? Path.GetFullPath(iconCacheDirectory)
            : (!string.IsNullOrWhiteSpace(webViewUserDataDirectory)
                ? Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(webViewUserDataDirectory))
                        ?? Path.GetFullPath(webViewUserDataDirectory),
                    "icons")
                : AppSettings.IconCacheDirectory);

        _iconCache = new IconCacheService(
            resolvedIconCacheDir,
            WebViewController.IconBaseUrl,
            (icons, failed) => RunOnUi(() => _bridge?.PushIconCacheUpdate(icons, failed)));

        _bridge = new WebBridge(
            _settings,
            _core,
            _routingProbe,
            new WebBridgeHostCallbacks
            {
                IsWindowMaximized = () => WindowState == FormWindowState.Maximized,
                IsAutoStartUpdating = () => Volatile.Read(ref _autostartUpdating),
                PostJson = json => RunOnUi(() => _webView?.PostJson(json)),
                ChooseFile = ChooseCoreFile,
                OpenLocation = OpenPathLocation,
                OpenExternalUrl = OpenExternalUrl,
                WindowCommand = HandleWindowCommand,
                LanguageChanged = _ => RunOnUi(() => _tray?.RefreshText()),
                ThemeChanged = isDark => RunOnUi(() =>
                {
                    _tray?.SetAppTheme(isDark);
                    ApplyThemeSurface(isDark);
                }),
                SetAutoStart = SetAutoStartAsync,
                RelaunchElevated = (startCore, targetCore) => RelaunchElevatedAsync(
                    startCore,
                    startMinimized: IsHiddenOrMinimized(),
                    targetCore: targetCore)
            },
            _iconCache);

        _webView = new WebViewController(
            _webViewHostPanel,
            launchOptions.EnableDevTools,
            _bridge.HandleMessageAsync,
            () => RunOnUi(() =>
            {
                HideFailurePanel();
                _bridge.PushIconCacheSnapshot();
                WebViewReadyForTest?.Invoke(this, EventArgs.Empty);
            }),
            message => RunOnUi(() =>
            {
                ResetWindowUiReadiness();
                ShowFailurePanel(message);
                _windowReadyTcs?.TrySetResult();
            }),
            webViewUserDataDirectory,
            dashboardDirectory,
            resolvedIconCacheDir,
            () => RunOnUi(ResetWindowUiReadiness));

        _tray = new TrayController(
            ShowFromTray,
            StartCoreFromTrayAsync,
            RestartCoreFromTrayAsync,
            StopCoreFromTrayAsync,
            RequestExit,
            RunOnUi);

        var initialDark = _tray.ResolveMenuDarkTheme();
        _splashOverlay = new StartupSplashOverlay(initialDark)
        {
            Visible = !_startHidden
        };
        _contentPanel.Controls.Add(_splashOverlay);
        _contentPanel.Controls.SetChildIndex(_splashOverlay, 0);
        if (_splashOverlay.Visible)
        {
            _splashOverlay.ShowOverlay();
        }

        var releaseDelay = trayWebViewReleaseDelay ?? DefaultTrayWebViewReleaseDelay;
        var releaseIntervalMs = Math.Clamp((int)Math.Ceiling(releaseDelay.TotalMilliseconds), 1, int.MaxValue);
        _trayReleaseTimer = new System.Windows.Forms.Timer { Interval = releaseIntervalMs };
        _trayReleaseTimer.Tick += OnTrayReleaseTimerTick;

        ApplyThemeSurface(initialDark);

        _core.StateChanged += OnCoreStateChanged;
        _core.LogAppended += OnCoreLogAppended;
        _tray.UpdateCoreState(_core.IsRunning);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CsDropShadow;
            cp.Style |= WsCaption | WsThickFrame | WsSysMenu | WsMinimizeBox | WsMaximizeBox;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateDpiMetrics(DeviceDpi);
        UpdateMaximizedBounds();
        ApplyWindowChrome();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateDpiMetrics(e.DeviceDpiNew);
        var workArea = Screen.FromHandle(Handle).WorkingArea;
        MinimumSize = WindowLayoutHelper.CalculateMainWindowSizing(e.DeviceDpiNew, workArea.Size).MinimumSize;
        UpdateMaximizedBounds();
        ApplyWindowChrome();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && value)
        {
            if (!IsHandleCreated) CreateHandle();
            _hiddenToTray = true;
            base.SetVisibleCore(false);
            BeginStartupOnce();
            return;
        }

        base.SetVisibleCore(value);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ApplyPendingMaximize();
        BeginStartupOnce();
    }

    private void BeginStartupOnce()
    {
        if (_initialized) return;
        _initialized = true;

        if (IsHandleCreated)
        {
            BeginInvoke(() => _ = RunStartupAsync());
        }
        else
        {
            _ = RunStartupAsync();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_webView is null || _bridge is null) return;
        if (_hiddenToTray || !Visible) return;
        if (WindowState == FormWindowState.Minimized) return;

        ApplyWindowChrome();
        _trayReleaseTimer.Stop();
        RememberRestoreState();
        _bridge.PushWindowState(WindowState == FormWindowState.Maximized);
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (IsHandleCreated) UpdateMaximizedBounds();
        if (WindowState == FormWindowState.Normal)
        {
            RememberRestoreState();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose
            && _settings.Current.CloseToTray
            && e.CloseReason is CloseReason.UserClosing or CloseReason.None)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        if (!_exiting && e.CloseReason is CloseReason.UserClosing or CloseReason.None)
        {
            _exiting = true;
        }

        _trayReleaseTimer.Stop();
        PersistWindowPlacement();
        _tray.Hide();
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcCalcSize && m.WParam != IntPtr.Zero)
        {
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == WmNcHitTest)
        {
            var point = PointToClient(ScreenPointFromLParam(m.LParam));
            m.Result = HitTestClientPoint(point);
            return;
        }

        base.WndProc(ref m);
    }

    private bool IsWebViewUiReadyForCurrentLifecycle =>
        _webView.IsInitialized
        && _windowUiReady
        && _windowUiReadyLifecycleVersion == _webView.LifecycleVersion;

    public void ShowFromTray()
    {
        RunOnUi(async () =>
        {
            if (_exiting || IsDisposed || Disposing) return;
            _trayReleaseTimer.Stop();
            _hiddenToTray = false;
            _startHidden = false;

            if (IsWebViewUiReadyForCurrentLifecycle && !_splashInitInFlight)
            {
                _splashOverlay.HideOverlay();
                _webView.SetTabStop(true);
                RevealWindow();
                Activate();
                BringToFront();
                _needsStateResyncAfterTray = false;
                _bridge.PushState(includeLogs: true);
                return;
            }

            // Show the window immediately with the native splash overlay so tray clicks feel instantaneous.
            _splashOverlay.ShowOverlay();
            RevealWindow();
            _splashOverlay.Update();
            Activate();
            BringToFront();

            // Let the window open and paint its splash frame before starting synchronous WebView2 handle setup.
            await Task.Yield();
            await InitializeWebViewWithSplashAsync();
        });
    }

    private async Task InitializeWebViewWithSplashAsync()
    {
        if (_exiting || IsDisposed || Disposing || _hiddenToTray) return;
        if (IsWebViewUiReadyForCurrentLifecycle)
        {
            _webView.SetTabStop(true);
            _splashOverlay.HideOverlay();
            return;
        }

        if (_splashInitInFlight) return;
        _splashInitInFlight = true;

        try
        {
            HideFailurePanel();
            _splashOverlay.ShowOverlay();

            var readyTcs = _windowReadyTcs;
            if (readyTcs is null || readyTcs.Task.IsCompleted)
            {
                ResetWindowUiReadiness();
                readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _windowReadyTcs = readyTcs;
            }

            var initialized = await _webView.InitializeAsync();
            if (_hiddenToTray || _exiting || IsDisposed || Disposing)
            {
                _splashOverlay.HideOverlay();
                if (_hiddenToTray && !_exiting && _webView.IsInitialized)
                {
                    ScheduleTrayWebViewRelease();
                }

                return;
            }

            if (!initialized)
            {
                _splashOverlay.HideOverlay();
                return;
            }

            if (!IsWebViewUiReadyForCurrentLifecycle)
            {
                using var timeoutCts = new CancellationTokenSource(SplashRevealTimeout);
                try
                {
                    await readyTcs.Task.WaitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException) { }
            }

            if (_hiddenToTray || _exiting || IsDisposed || Disposing)
            {
                _splashOverlay.HideOverlay();
                if (_hiddenToTray && !_exiting && _webView.IsInitialized)
                {
                    ScheduleTrayWebViewRelease();
                }

                return;
            }

            if (_failurePanel is not { Visible: true })
            {
                _webView.SetTabStop(true);
                if (_needsStateResyncAfterTray)
                {
                    _needsStateResyncAfterTray = false;
                    _bridge.PushState(includeLogs: true);
                }
            }

            _splashOverlay.HideOverlay();
        }
        finally
        {
            _splashInitInFlight = false;
        }
    }

    private async Task RetryWebViewAsync()
    {
        if (_exiting || IsDisposed || Disposing || _splashInitInFlight) return;
        ResetWindowUiReadiness();
        _needsStateResyncAfterTray = false;
        _windowReadyTcs = null;
        _webView.Release("retry after failure");
        await InitializeWebViewWithSplashAsync();
    }

    private void ResetWindowUiReadiness()
    {
        _windowUiReady = false;
        _windowUiReadyLifecycleVersion = -1;
    }

    private void RevealWindow()
    {
        if (IsHandleCreated) ApplyWindowChrome();
        if (!Visible) Show();
        ApplyPendingMaximize();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = _restoreWindowState == FormWindowState.Maximized
                ? FormWindowState.Maximized
                : FormWindowState.Normal;
        }
    }

    private void SignalWindowReady()
    {
        if (!_webView.IsInitialized) return;
        _windowUiReady = true;
        _windowUiReadyLifecycleVersion = _webView.LifecycleVersion;
        _windowReadyTcs?.TrySetResult();
    }

    private void ApplyThemeSurface(bool isDark)
    {
        var surface = isDark ? DarkSurfaceColor : LightSurfaceColor;
        BackColor = surface;
        _contentPanel.BackColor = surface;
        _webViewHostPanel.BackColor = surface;
        _splashOverlay?.SetDarkTheme(isDark);
        _webView?.SetSurfaceColor(surface);
    }

    private async Task RunStartupAsync()
    {
        _core.ScheduleMetadataRefresh();
        _core.ScheduleAppUpdateCheck();
        var shouldStartCore = _settings.Current.StartCoreOnLaunch || _launchOptions.StartCore;
        if (shouldStartCore && _core.RequiresElevationToStart() && !ElevationHandoff.IsRunningAsAdministrator())
        {
            var elevated = await RelaunchElevatedAsync(startCore: true, startMinimized: _launchOptions.StartMinimized);
            if (elevated.Ok) return;

            if (!_launchOptions.StartMinimized)
            {
                ShowFromTray();
            }

            if (!string.Equals(elevated.ErrorCode, "elevation_cancelled", StringComparison.Ordinal))
            {
                ShowElevationError(elevated.ErrorCode);
            }
        }
        else
        {
            _webView.ScheduleStaleAssetCleanup();
            var webViewInitTask = !_hiddenToTray
                ? InitializeWebViewWithSplashAsync()
                : Task.CompletedTask;

            if (shouldStartCore)
            {
                var (ok, _, _) = await _core.StartAsync();
                if (!ok && _hiddenToTray)
                {
                    _tray.ShowBalloon(HostStrings.TrayCoreStartFailed, ToolTipIcon.Warning);
                }
            }

            await webViewInitTask;
        }

        await ReconcileAutoStartAsync();
    }

    private async Task ReconcileAutoStartAsync()
    {
        if (!_settings.Current.AutoStart || _exiting) return;

        var status = await Task.Run(AutostartManager.QueryStatus);
        if (status.IsValid || _exiting) return;

        HostLogger.Info("autostart", $"Reconciling autostart task: {status.Message}");
        var (ok, code, _) = await SetAutoStartAsync(true);
        if (!ok && !string.Equals(code, "autostart_elevation_cancelled", StringComparison.Ordinal))
        {
            _tray.ShowBalloon(HostStrings.TrayAutostartReconcileFailed, ToolTipIcon.Warning);
        }
    }

    private async Task<(bool Ok, string? ErrorCode, string? Detail)> SetAutoStartAsync(bool enabled)
    {
        if (!await _autostartGate.WaitAsync(0))
        {
            return (false, "busy", null);
        }

        var previous = _settings.Current.AutoStart;
        Volatile.Write(ref _autostartUpdating, true);
        _bridge.PushState();

        try
        {
            var result = await AutostartManager.SetEnabledAsync(enabled);
            if (!result.Success)
            {
                return (false, result.ErrorCode, result.Detail);
            }

            try
            {
                _settings.Update(s => s with { AutoStart = enabled });
                return (true, null, null);
            }
            catch (Exception ex)
            {
                HostLogger.Error("autostart", "Failed to save AutoStart setting; rolling back task.", ex);
                var rollback = await AutostartManager.SetEnabledAsync(previous);
                return rollback.Success
                    ? (false, "autostart_not_saved", ex.Message)
                    : (false, "autostart_rollback_failed", ex.Message);
            }
        }
        finally
        {
            Volatile.Write(ref _autostartUpdating, false);
            _autostartGate.Release();
            _bridge.PushState();
        }
    }

    private async Task<(bool Ok, string? ErrorCode, string? Detail)> RelaunchElevatedAsync(
        bool startCore,
        bool startMinimized,
        CoreKind? targetCore = null)
    {
        if (_exiting) return (false, "closing", null);

        await _autostartGate.WaitAsync();
        try
        {
            if (_exiting) return (false, "closing", null);
            var result = await ElevationHandoff.RelaunchElevatedAsync(
                startCore,
                startMinimized,
                _launchOptions.DiagnosticLog,
                _launchOptions.EnableDevTools,
                targetCore is { } kind ? AppSettings.WireCoreKind(kind) : null);

            if (!result.Ok)
            {
                HostLogger.Warn("elevation", $"Elevated relaunch did not complete ({result.ErrorCode}): {result.Detail}");
                return result;
            }

            HostLogger.Info("elevation", "Elevated replacement confirmed same-user handoff; exiting current instance.");
            _exiting = true;
            RequestExit();
            return (true, null, null);
        }
        finally
        {
            _autostartGate.Release();
        }
    }

    private async Task StartCoreFromTrayAsync()
    {
        var (ok, code, _) = await _core.StartAsync();
        if (!ok && string.Equals(code, "elevation_required", StringComparison.Ordinal))
        {
            var elevated = await RelaunchElevatedAsync(startCore: true, startMinimized: IsHiddenOrMinimized());
            if (!elevated.Ok && !string.Equals(elevated.ErrorCode, "elevation_cancelled", StringComparison.Ordinal))
            {
                ShowElevationError(elevated.ErrorCode);
            }

            return;
        }

        _tray.ShowBalloon(
            ok ? HostStrings.TrayCoreStarted : HostStrings.TrayCoreActionFailed,
            ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    private async Task RestartCoreFromTrayAsync()
    {
        var (ok, code, _) = await _core.RestartAsync();
        if (!ok && string.Equals(code, "elevation_required", StringComparison.Ordinal))
        {
            var elevated = await RelaunchElevatedAsync(startCore: true, startMinimized: IsHiddenOrMinimized());
            if (!elevated.Ok && !string.Equals(elevated.ErrorCode, "elevation_cancelled", StringComparison.Ordinal))
            {
                ShowElevationError(elevated.ErrorCode);
            }

            return;
        }

        _tray.ShowBalloon(
            ok ? HostStrings.TrayCoreRestarted : HostStrings.TrayCoreActionFailed,
            ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    private async Task StopCoreFromTrayAsync()
    {
        var (ok, _, _) = await _core.StopAsync();
        _tray.ShowBalloon(
            ok ? HostStrings.TrayCoreStopped : HostStrings.TrayCoreActionFailed,
            ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    private void ShowElevationError(string? errorCode)
    {
        var body = string.Equals(errorCode, "elevation_account_mismatch", StringComparison.Ordinal)
            ? HostStrings.ElevationAccountMismatchBody
            : HostStrings.ElevationFailedBody;

        RunOnUi(() =>
        {
            if (_hiddenToTray || !Visible)
            {
                _tray.ShowBalloon(body, ToolTipIcon.Warning);
            }
            else
            {
                MessageBox.Show(this, body, HostStrings.ElevationFailedTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        });
    }

    private void HideToTray()
    {
        if (_exiting || IsDisposed || Disposing || (_hiddenToTray && !Visible)) return;
        RememberRestoreState();
        PersistWindowPlacement();
        _hiddenToTray = true;
        if (_webView.IsInitialized || _webView.IsInitializing)
        {
            _needsStateResyncAfterTray = true;
        }

        _splashOverlay.HideOverlay();
        if (Visible) Hide();
        ScheduleTrayWebViewRelease();
    }

    private void ScheduleTrayWebViewRelease()
    {
        _trayReleaseTimer.Stop();
        if (_exiting || IsDisposed || Disposing || !_hiddenToTray) return;
        if (!_webView.IsInitialized && !_webView.IsInitializing) return;
        _trayReleaseTimer.Start();
    }

    private void OnTrayReleaseTimerTick(object? sender, EventArgs e)
    {
        _trayReleaseTimer.Stop();
        if (!_hiddenToTray || _exiting || IsDisposed || Disposing) return;
        ResetWindowUiReadiness();
        _needsStateResyncAfterTray = false;
        _windowReadyTcs = null;
        _webView.Release("tray idle timeout");
    }

    private void RequestExit()
    {
        RunOnUi(() =>
        {
            _exiting = true;
            _allowClose = true;
            Close();
        });
    }

    private void ApplyPendingMaximize()
    {
        if (!_pendingInitialMaximize)
        {
            if (WindowState == FormWindowState.Normal) RememberRestoreState();
            return;
        }

        _pendingInitialMaximize = false;
        UpdateMaximizedBounds();
        WindowState = FormWindowState.Maximized;
    }

    private void RememberRestoreState()
    {
        if (!Visible || WindowState == FormWindowState.Minimized) return;

        _restoreWindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Maximized
            : FormWindowState.Normal;

        if (WindowState == FormWindowState.Normal && Bounds is { Width: > 0, Height: > 0 })
        {
            _trayRestoreBounds = Bounds;
        }
        else if (RestoreBounds is { Width: > 0, Height: > 0 })
        {
            _trayRestoreBounds = RestoreBounds;
        }
    }

    private void PersistWindowPlacement()
    {
        try
        {
            var allWorkAreas = Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
            var placement = WindowLayoutHelper.CaptureWindowPlacement(
                WindowState,
                Visible && !_hiddenToTray,
                Bounds,
                RestoreBounds,
                _trayRestoreBounds,
                _restoreWindowState,
                allWorkAreas);

            if (placement is null || placement == _settings.Current.WindowPlacement) return;
            _settings.Update(s => s with { WindowPlacement = placement });
        }
        catch (Exception ex)
        {
            HostLogger.Warn("shell", $"Failed to persist window placement: {ex.Message}");
        }
    }

    private bool IsHiddenOrMinimized() => _hiddenToTray || !Visible || WindowState == FormWindowState.Minimized;

    private void UpdateDpiMetrics(int deviceDpi)
    {
        _resizeBorderThickness = WindowLayoutHelper.ScalePixels(WindowLayoutHelper.BaseResizeBorderThickness, deviceDpi);
        _maximizedContentPadding = WindowLayoutHelper.ScalePixels(WindowLayoutHelper.BaseMaximizedContentPadding, deviceDpi);
    }

    private void HandleWindowCommand(string command, string? edge)
    {
        RunOnUi(() =>
        {
            switch (command)
            {
                case "windowDrag":
                    if (IsHandleCreated)
                    {
                        ReleaseCapture();
                        _ = SendMessageW(Handle, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
                    }
                    break;
                case "windowResize":
                    BeginResize(edge);
                    break;
                case "windowMinimize":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "windowToggleMaximize":
                    if (WindowState == FormWindowState.Maximized)
                    {
                        WindowState = FormWindowState.Normal;
                    }
                    else
                    {
                        UpdateMaximizedBounds();
                        WindowState = FormWindowState.Maximized;
                    }
                    break;
                case "windowClose":
                    Close();
                    break;
                case "windowReady":
                    SignalWindowReady();
                    break;
            }
        });
    }

    private void BeginResize(string? edge)
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Maximized) return;
        var hit = edge switch
        {
            "left" => HtLeft,
            "right" => HtRight,
            "top" => HtTop,
            "bottom" => HtBottom,
            "topLeft" => HtTopLeft,
            "topRight" => HtTopRight,
            "bottomLeft" => HtBottomLeft,
            "bottomRight" => HtBottomRight,
            _ => HtClient
        };

        if (hit == HtClient) return;
        ReleaseCapture();
        _ = SendMessageW(Handle, WmNcLButtonDown, new IntPtr(hit), IntPtr.Zero);
    }

    private string? ChooseCoreFile(CoreKind kind, bool isConfig)
    {
        using var dialog = new OpenFileDialog
        {
            Title = isConfig
                ? HostStrings.ChooseConfigTitle
                : HostStrings.ChooseCoreTitle(AppSettings.WireCoreKind(kind)),
            Filter = isConfig
                ? (kind == CoreKind.SingBox ? HostStrings.JsonFilter : HostStrings.YamlFilter)
                : HostStrings.ExeFilter
        };

        var current = _settings.Current.GetProfile(kind);
        var existing = isConfig ? current.ConfigPath : current.ExePath;
        if (!string.IsNullOrWhiteSpace(existing))
        {
            var dir = Path.GetDirectoryName(existing);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                dialog.InitialDirectory = dir;
            }
        }

        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private void OpenPathLocation(CoreKind kind, bool isConfig)
    {
        var profile = _settings.Current.GetProfile(kind);
        var path = isConfig ? profile.ConfigPath : profile.ExePath;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
                return;
            }

            var dir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            HostLogger.Warn("shell", $"Failed to open path location: {ex.Message}");
        }
    }

    private static void OpenExternalUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            HostLogger.Warn("shell", $"Failed to open external URL: {ex.Message}");
        }
    }

    private void OnCoreStateChanged(object? sender, EventArgs e)
    {
        RunOnUi(() =>
        {
            _tray.UpdateCoreState(_core.IsRunning);
            if (!_hiddenToTray)
            {
                _bridge.PushState();
            }
        });
    }

    private void OnCoreLogAppended(object? sender, string chunk)
    {
        RunOnUi(() =>
        {
            if (!_hiddenToTray)
            {
                _bridge.PushLogAppend(chunk);
            }
        });
    }

    private void ShowFailurePanel(string detail)
    {
        _splashOverlay.HideOverlay();
        var body = $"{HostStrings.DashboardLoadFailedText}\n\n{detail}";
        if (_failurePanel is null)
        {
            _failurePanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24) };
            var retry = new Button { Text = HostStrings.RetryButtonText, AutoSize = true, Dock = DockStyle.Top };
            retry.Click += async (_, _) => await RetryWebViewAsync();
            _failureLabel = new Label
            {
                Text = body,
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 0, 0, 12)
            };
            _failurePanel.Controls.Add(retry);
            _failurePanel.Controls.Add(_failureLabel);
            _contentPanel.Controls.Add(_failurePanel);
        }
        else if (_failureLabel is not null)
        {
            _failureLabel.Text = body;
        }

        _failurePanel.Show();
        _failurePanel.BringToFront();
    }

    private void HideFailurePanel() => _failurePanel?.Hide();

    private void UpdateMaximizedBounds()
    {
        MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
    }

    private unsafe void ApplyWindowChrome()
    {
        if (!IsHandleCreated) return;

        var rendering = DwmncrpEnabled;
        _ = DwmSetWindowAttribute(Handle, DwmwaNcRenderingPolicy, &rendering, sizeof(int));

        var corner = WindowState == FormWindowState.Maximized ? DwmwcpDoNotRound : DwmwcpRound;
        _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, &corner, sizeof(int));

        var margins = WindowState == FormWindowState.Maximized
            ? default(DwmMargins)
            : new DwmMargins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
        _ = DwmExtendFrameIntoClientArea(Handle, &margins);

        _contentPanel.Padding = WindowState == FormWindowState.Maximized
            ? new Padding(_maximizedContentPadding)
            : Padding.Empty;
    }

    private IntPtr HitTestClientPoint(Point point)
    {
        if (WindowState != FormWindowState.Maximized)
        {
            var left = point.X >= 0 && point.X < _resizeBorderThickness;
            var right = point.X <= ClientSize.Width && point.X >= ClientSize.Width - _resizeBorderThickness;
            var top = point.Y >= 0 && point.Y < _resizeBorderThickness;
            var bottom = point.Y <= ClientSize.Height && point.Y >= ClientSize.Height - _resizeBorderThickness;

            if (top && left) return HtTopLeft;
            if (top && right) return HtTopRight;
            if (bottom && left) return HtBottomLeft;
            if (bottom && right) return HtBottomRight;
            if (left) return HtLeft;
            if (right) return HtRight;
            if (top) return HtTop;
            if (bottom) return HtBottom;
        }

        return HtClient;
    }

    private static Point ScreenPointFromLParam(IntPtr lParam)
    {
        var value = lParam.ToInt64();
        return new Point(unchecked((short)(value & 0xffff)), unchecked((short)((value >> 16) & 0xffff)));
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed || Disposing) return;
        if (!InvokeRequired)
        {
            action();
            return;
        }

        try
        {
            if (IsHandleCreated) BeginInvoke(action);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private static Icon LoadAppIcon()
    {
        var path = Path.Combine(AppSettings.ResourcesDirectory, "app.ico");
        return File.Exists(path) ? new Icon(path) : SystemIcons.Application;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _trayReleaseTimer.Stop();
            _trayReleaseTimer.Tick -= OnTrayReleaseTimerTick;
            _trayReleaseTimer.Dispose();
            _core.StateChanged -= OnCoreStateChanged;
            _core.LogAppended -= OnCoreLogAppended;
            _iconCache.Dispose();
            _routingProbe.Dispose();
            _webView.Dispose();
            _splashOverlay.Dispose();
            _tray.Dispose();
            _appIcon.Dispose();
            _autostartGate.Dispose();
        }

        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll")]
    private static partial IntPtr SendMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, int* pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmExtendFrameIntoClientArea(IntPtr hwnd, DwmMargins* pMarInset);
}
