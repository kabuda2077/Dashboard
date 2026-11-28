using System.Diagnostics;

namespace Dashboard;

internal sealed class DashboardApplicationContext : ApplicationContext
{
    private readonly DashboardHost _host;
    private readonly Control _dispatcher = new();
    private readonly Icon _appIcon;
    private readonly NotifyIcon _trayIcon;
    private readonly TrayIconTheme _trayIconTheme;
    private readonly bool _startMinimized;
    private readonly bool _enableDevTools;
    private readonly WebViewContentUpdate _webViewContentUpdate;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private MainForm? _mainForm;
    private TrayMenuForm? _trayMenu;
    private DateTime _lastTrayIconToggleAt = DateTime.MinValue;
    private bool _exiting;
    private bool _disposed;

    public DashboardApplicationContext(
        bool startMinimized,
        bool startCoreAfterLaunch,
        WebViewContentUpdate webViewContentUpdate,
        bool enableDevTools = false)
    {
        _startMinimized = startMinimized;
        _enableDevTools = enableDevTools;
        _webViewContentUpdate = webViewContentUpdate;
        _ = _dispatcher.Handle;
        _host = new DashboardHost();
        _host.StateChanged += OnHostStateChanged;
        _host.RuntimeStateChanged += OnHostStateChanged;
        _host.NoticeRequested += OnNoticeRequested;
        _host.TrayNotificationRequested += OnTrayNotificationRequested;
        _host.MessageRequested += OnMessageRequested;
        _host.RelaunchRequested += OnRelaunchRequested;

        _appIcon = DesktopUiHelper.LoadAppIcon();
        _trayIcon = CreateTrayIcon();
        _trayIconTheme = new TrayIconTheme(
            _trayIcon, RunOnUiThread, Path.Combine(AppSettings.AppDirectory, "resources"));
        _trayIcon.Visible = true;
        UpdateTrayStatus();
        var shouldStartCore = _host.Settings.DesktopOptions.StartCoreOnLaunch || startCoreAfterLaunch;
        var isAdministrator = WindowsIdentityHelper.IsRunningAsAdministrator();
        // Avoid a window flash before elevation; an earlier launch failure restores visible recovery.
        var willRelaunchElevated = WillRelaunchElevated(shouldStartCore, isAdministrator);
        var resumeSetup = startCoreAfterLaunch && !_host.Settings.SetupCompleted && !willRelaunchElevated;
        if (resumeSetup)
            _ = ResumeSetupAsync();
        else
            _ = RunStartupOperationsAsync(shouldStartCore);

        if (!startMinimized && !willRelaunchElevated && !resumeSetup)
        {
            ShowMainWindow();
        }

        _ = RunAutomaticUpdateCheckAsync(_lifetimeCancellation.Token);
    }

    private async Task ResumeSetupAsync()
    {
        try
        {
            var result = await ResumeSetupCoreAsync(
                () => _host.StartCoreAsync(), () => _host.IsRunning,
                () => _host.BuildRuntimeState(false).ApiStatus,
                () => _host.ExecuteAsync(new() { ProtocolVersion = HostBridgeJson.ProtocolVersion, Type = HostCommandType.CompleteSetup }),
                _lifetimeCancellation.Token);
            if (!_exiting)
            {
                ShowMainWindow();
                if (result.Status != HostCommandStatus.Completed)
                    MessageBox.Show(_mainForm, DescribeCommandFailure(result), "首次启动未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            await _host.ReconcileAutostartAsync();
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            HostOperationLogger.Error("host", "Failed to resume first-time setup.", error);
            if (!_exiting)
            {
                ShowMainWindow();
                MessageBox.Show(_mainForm, error.Message, "首次启动未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    internal static async Task<CommandResult> ResumeSetupCoreAsync(
        Func<Task<CommandResult>> start, Func<bool> isRunning, Func<string> apiStatus,
        Func<Task<CommandResult>> complete, CancellationToken token, TimeSpan? timeout = null)
    {
        token.ThrowIfCancellationRequested();
        var result = await start();
        if (result.Status != HostCommandStatus.Completed) return result;
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (isRunning() && apiStatus() != HostApiStatus.Ready && DateTime.UtcNow < deadline)
            await Task.Delay(100, token);
        token.ThrowIfCancellationRequested();
        if (!isRunning() || apiStatus() != HostApiStatus.Ready)
            return CommandResult.Failed(HostResultCode.ApiNotReady);
        return await complete();
    }

    private Task RunStartupOperationsAsync(bool shouldStartCore) =>
        RunStartupOperationsAsync(shouldStartCore, () => _host.StartCoreAsync(), _host.ReconcileAutostartAsync,
            result =>
            {
                if (_exiting) return;
                if (!_startMinimized || !_host.Settings.SetupCompleted) ShowMainWindow();
                OnMessageRequested(this, new("内核启动失败", DescribeCommandFailure(result), MessageBoxIcon.Warning));
            });

    internal static string DescribeCommandFailure(CommandResult result) =>
        string.IsNullOrWhiteSpace(result.Message)
            ? result.Code switch
            {
                HostResultCode.ApiNotReady => "内核 API 尚未就绪，请检查 API 地址和 Secret。",
                _ => result.Code
            }
            : result.Message;

    internal static async Task RunStartupOperationsAsync(
        bool shouldStartCore,
        Func<Task<CommandResult>> startCore,
        Func<Task> reconcileAutostartAsync,
        Action<CommandResult> reportStartFailure)
    {
        if (shouldStartCore)
        {
            var result = await startCore();
            if (result.Status == HostCommandStatus.ElevationRequired) return;
            if (result.Status != HostCommandStatus.Completed) reportStartFailure(result);
        }
        await reconcileAutostartAsync();
    }

    internal static bool WillRelaunchElevated(bool shouldStartCore, bool isAdministrator)
    {
        return shouldStartCore && !isAdministrator;
    }

    private async Task RunAutomaticUpdateCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.WhenAll(
                    _host.CheckForAppUpdateAsync(manual: false, cancellationToken),
                    _host.CheckForCoreUpdateAsync(cancellationToken));
                await Task.Delay(TimeSpan.FromHours(24), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    internal void ActivateMainWindow()
    {
        RunOnUiThread(ShowMainWindow);
    }

    internal void ShowMainWindow()
    {
        if (_exiting)
        {
            return;
        }

        if (_mainForm is null || _mainForm.IsDisposed)
        {
            var form = new MainForm(_host, _webViewContentUpdate, _enableDevTools);
            form.FormClosed += OnMainFormClosed;
            form.ExitRequested += OnWindowExitRequested;
            _mainForm = form;
            form.Show();
            HostOperationLogger.Diagnostic("performance", "host:mainFormCreatedOnDemand");
            return;
        }

        _mainForm.ShowFromTray();
    }

    private NotifyIcon CreateTrayIcon()
    {
        var icon = new NotifyIcon
        {
            Text = "Dashboard"
        };
        icon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenTrayWindow();
            }
            else if (e.Button == MouseButtons.Right)
            {
                ShowTrayMenu(Cursor.Position);
            }
        };
        return icon;
    }

    private void OpenTrayWindow()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastTrayIconToggleAt).TotalMilliseconds < 250)
        {
            return;
        }

        _lastTrayIconToggleAt = now;
        ShowMainWindow();
    }

    private void ShowTrayMenu(Point location)
    {
        if (_disposed || _exiting) return;
        _trayMenu?.Close();
        _trayMenu = new TrayMenuForm(new[]
        {
            new TrayMenuItem("显示窗口", ShowMainWindow),
            new TrayMenuItem(
                "重启内核",
                () => _ = _host.RestartCoreAsync(showTrayNotification: true),
                Enabled: _host.IsRunning && !_host.IsUpgradeInProgress),
            new TrayMenuItem(
                "停止内核",
                () => _ = _host.StopCoreAsync(showTrayNotification: true),
                Enabled: _host.IsRunning && !_host.IsUpgradeInProgress),
            TrayMenuItem.Separator(),
            new TrayMenuItem("退出", ExitApplication)
        });
        _trayMenu.FormClosed += (sender, _) =>
        {
            if (ReferenceEquals(sender, _trayMenu))
            {
                _trayMenu.Dispose();
                _trayMenu = null;
            }
        };
        _trayMenu.ShowNear(location);
    }

    private void OnWindowExitRequested(object? sender, EventArgs e) => ExitApplication();

    private void OnMainFormClosed(object? sender, FormClosedEventArgs e)
    {
        HostOperationLogger.Diagnostic("window-lifecycle", $"context observed formClosed reason={e.CloseReason} exiting={_exiting}");
        if (sender is MainForm form)
        {
            form.FormClosed -= OnMainFormClosed;
            form.ExitRequested -= OnWindowExitRequested;
        }

        _mainForm = null;
        if (!_exiting)
        {
            ExitApplication();
        }
    }

    private void OnHostStateChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(UpdateTrayStatus);
    }

    private void OnTrayNotificationRequested(object? sender, string message)
    {
        RunOnUiThread(() => _trayIcon.ShowBalloonTip(1800, "Dashboard", message, ToolTipIcon.Info));
    }

    private void OnNoticeRequested(object? sender, HostNotice notice)
    {
        RunOnUiThread(() =>
        {
            if (_mainForm is null || _mainForm.IsDisposed || !_mainForm.Visible)
            {
                var text = string.IsNullOrWhiteSpace(notice.Message) ? notice.Code : notice.Message;
                _trayIcon.ShowBalloonTip(1800, "Dashboard", text, ToolTipIcon.Info);
            }
        });
    }

    private void OnMessageRequested(object? sender, HostMessageRequest request)
    {
        RunOnUiThread(() =>
        {
            if (_mainForm is null || _mainForm.IsDisposed || !_mainForm.Visible)
            {
                _trayIcon.ShowBalloonTip(2500, request.Title, request.Message, ToToolTipIcon(request.Icon));
                return;
            }

            MessageBox.Show(
                _mainForm,
                request.Message,
                request.Title,
                MessageBoxButtons.OK,
                request.Icon);
        });
    }

    private void OnRelaunchRequested(object? sender, HostRelaunchRequest request)
    {
        RunOnUiThread(() => RelaunchAsAdministrator(request with { StartMinimized = ShouldKeepMinimizedForRelaunch() }));
    }

    private void UpdateTrayStatus()
    {
        _trayIcon.Text = _host.IsRunning ? "Dashboard - 运行中" : "Dashboard - 未运行";
    }

    private bool ShouldKeepMinimizedForRelaunch()
    {
        if (_mainForm is null || _mainForm.IsDisposed)
        {
            return _startMinimized;
        }

        return !_mainForm.Visible
            || !_mainForm.ShowInTaskbar
            || _mainForm.WindowState == FormWindowState.Minimized;
    }

    private async void RelaunchAsAdministrator(HostRelaunchRequest request)
    {
        if (_exiting) return;
        _exiting = true;
        // Keep the confirmed draft stable while an accepted autostart operation drains.
        if (_mainForm is { IsDisposed: false } mainForm) mainForm.Enabled = false;
        try
        {
            var arguments = new List<string>();
            if (request.StartCore)
            {
                arguments.Add(LaunchArguments.StartCore);
            }
            if (request.StartMinimized)
            {
                arguments.Add(LaunchArguments.Minimized);
            }
            if (request.ElevatedRestart)
            {
                arguments.Add(LaunchArguments.ElevatedRestart);
            }
            if (HostOperationLogger.IsDiagnosticEnabled)
            {
                arguments.Add(LaunchArguments.DiagnosticLog);
            }
            if (_enableDevTools)
            {
                arguments.Add(LaunchArguments.EnableDevTools);
            }

            using var handoff = new ElevationHandoff();
            arguments.Add(LaunchArguments.ExpectedUserSid);
            arguments.Add(handoff.UserSid);
            arguments.Add(LaunchArguments.ElevationHandoff);
            arguments.Add(handoff.PipeName);
            var handedOff = await RelaunchAfterConfirmationAsync(
                ConfirmCurrentWindowExitAsync,
                () => _host.RelaunchAfterAutostartAsync(
                    async () =>
                    {
                        using var replacement = Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", arguments))
                        {
                            WorkingDirectory = AppSettings.AppDirectory,
                            UseShellExecute = true,
                            Verb = "runas"
                        }) ?? throw new InvalidOperationException("未能创建管理员进程。");
                        await handoff.WaitForReadyAsync(replacement.WaitForExitAsync());
                    },
                    FinishExitAsync));
            if (!handedOff)
            {
                _exiting = false;
                if (_mainForm is { IsDisposed: false } cancelledForm) cancelledForm.Enabled = true;
            }
        }
        catch (Exception ex)
        {
            HostOperationLogger.Error("host", "Failed to restart as administrator.", ex);
            if (_host.IsClosing)
            {
                await FinishExitAsync();
                return;
            }
            _exiting = false;
            if (_mainForm is { IsDisposed: false } retainedForm) retainedForm.Enabled = true;
            if (!request.StartMinimized)
            {
                ShowMainWindow();
            }
            MessageBox.Show(
                _mainForm,
                $"无法以管理员权限重启：{ex.Message}",
                "管理员重启失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void RunOnUiThread(Action action)
    {
        if (_disposed) return;
        DesktopUiHelper.RunOnUiThread(_dispatcher, action);
    }

    private async void ExitApplication()
    {
        if (_exiting) return;

        _exiting = true;
        if (!await ConfirmCurrentWindowExitAsync())
        {
            _exiting = false;
            return;
        }
        await FinishExitAsync();
    }

    private Task<bool> ConfirmCurrentWindowExitAsync() =>
        _mainForm is { IsDisposed: false } form
            ? ConfirmExitAsync(form.FlushPreferencesAsync,
                () => MessageBox.Show(form, "存在未保存修改或保存尚未确认。仍然退出并放弃未保存修改？", "修改尚未保存", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            : Task.FromResult(true);

    internal static async Task<bool> RelaunchAfterConfirmationAsync(
        Func<Task<bool>> confirmExit, Func<Task> relaunchAsync)
    {
        if (!await confirmExit()) return false;
        await relaunchAsync();
        return true;
    }

    private async Task FinishExitAsync()
    {
        HostOperationLogger.Diagnostic("window-lifecycle", "context exit requested; awaiting host shutdown.");
        _trayMenu?.Close();
        _trayIcon.Visible = false;
        if (_mainForm is { IsDisposed: false } mainForm)
        {
            mainForm.Enabled = false;
            await mainForm.PersistWindowPlacementAsync();
        }
        await CompleteExitAsync(
            _host.ShutdownAsync,
            _host.RetryCoreShutdownAsync,
            () => MessageBox.Show(_mainForm,
                (_host.IsRunning ? $"内核仍在运行（PID：{_host.ProcessId}）。" : "尚未能确认内核关闭已完成。")
                    + "\n\nDashboard 已进入退出流程，无法恢复正常使用。\n选择“是”重试停止；选择“否”强制退出 Dashboard，内核可能继续运行。",
                "内核停止失败", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1) == DialogResult.Yes,
            () =>
            {
                if (_mainForm is { IsDisposed: false } form)
                    form.CloseForApplicationExit();
                _mainForm = null;
            },
            ExitThread);
    }

    internal static async Task<bool> ConfirmExitAsync(Func<Task<bool>> flushAsync, Func<bool> confirmDiscard) =>
        await flushAsync() || confirmDiscard();

    internal static async Task CompleteExitAsync(
        Func<Task<bool>> shutdownAsync,
        Func<Task<bool>> retryCoreShutdownAsync,
        Func<bool> retryInsteadOfForceExit,
        Action closeWindows,
        Action exitThread)
    {
        var stop = shutdownAsync;
        while (true)
        {
            var stopped = false;
            try
            {
                // Keep the UI loop alive for accepted operations and the explicit exit decision.
                stopped = await stop();
            }
            catch (Exception ex)
            {
                HostOperationLogger.Error("shutdown", "Asynchronous host shutdown failed.", ex);
            }
            if (stopped || !retryInsteadOfForceExit()) break;
            stop = retryCoreShutdownAsync;
        }
        try { closeWindows(); }
        finally { exitThread(); }
    }

    protected override void ExitThreadCore()
    {
        HostOperationLogger.Diagnostic("window-lifecycle", "context ExitThreadCore.");
        DisposeOwnedResources();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeOwnedResources();
        }

        base.Dispose(disposing);
    }

    private void DisposeOwnedResources()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetimeCancellation.Cancel();
        _host.StateChanged -= OnHostStateChanged;
        _host.RuntimeStateChanged -= OnHostStateChanged;
        _host.NoticeRequested -= OnNoticeRequested;
        _host.TrayNotificationRequested -= OnTrayNotificationRequested;
        _host.MessageRequested -= OnMessageRequested;
        _host.RelaunchRequested -= OnRelaunchRequested;
        _trayIcon.Visible = false;
        ShutdownResourceDisposer.DisposeAll(
            ("Tray icon theme", _trayIconTheme.Dispose),
            ("Tray icon", _trayIcon.Dispose),
            ("Tray menu", () => _trayMenu?.Dispose()),
            ("Application icon", _appIcon.Dispose),
            ("Dashboard host", _host.Dispose),
            ("Application lifetime cancellation", _lifetimeCancellation.Dispose),
            ("UI dispatcher", _dispatcher.Dispose));
    }

    private static ToolTipIcon ToToolTipIcon(MessageBoxIcon icon)
    {
        return icon switch
        {
            MessageBoxIcon.Error => ToolTipIcon.Error,
            MessageBoxIcon.Warning => ToolTipIcon.Warning,
            _ => ToolTipIcon.Info
        };
    }

}
