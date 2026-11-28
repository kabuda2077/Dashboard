using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace Dashboard;

internal sealed class DashboardHost : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly CoreProcessManager _core;
    private readonly CoreLifecycleController _lifecycle;
    private readonly ProxyGroupIconCache _icons;
    private readonly DashboardServer _server;
    private readonly ShutdownTaskTracker _tasks = new();
    private readonly RoutingProbeCoordinator _routing;
    private readonly AutostartCoordinator _autostart;
    private readonly CoreMetadataStore _metadata;
    private readonly HostUpdateCoordinator _updates;
    private readonly ProxyIconSessionCoordinator _iconSessions;
    private long _lastRuntimeEpoch;
    private long _networkRevision;
    private CoreProfiles _lastProfiles;
    private CoreKind _lastActiveCoreKind;
    private Task<bool>? _shutdownTask;
    private bool _disposed;

    public DashboardHost(string? dataDirectory = null, string? dashboardDirectory = null, bool ephemeralPort = false,
        Func<bool>? isAdministrator = null, int testPort = 0,
        Func<string, CoreKind, CancellationToken, Task<string>>? readCoreVersion = null,
        Func<bool, Task<AutostartOperationResult>>? setAutostart = null,
        CoreProcessManager? core = null, RoutingProbe? routingProbe = null)
    {
        _core = core ?? new CoreProcessManager();
        var effectiveReadCoreVersion = readCoreVersion ?? CoreVersionReader.ReadAsync;
        var effectiveSetAutostart = setAutostart ?? AutostartManager.SetEnabledAsync;
        _settings = new SettingsStore(dataDirectory);
        _lastProfiles = Settings.Profiles;
        _lastActiveCoreKind = Settings.ActiveCoreKind;
        _icons = new ProxyGroupIconCache(Path.Combine(dataDirectory ?? AppSettings.AppDirectory, "resources", "icon-cache"));
        _server = new DashboardServer(dashboardDirectory ?? Path.Combine(AppSettings.ResourceDirectory, "dashboard"), _icons.CacheDirectory);
        DashboardUri = ephemeralPort ? _server.StartForTests(testPort) : _server.Start();
        _lifecycle = new(_settings, _core, isAdministrator, effectiveReadCoreVersion);
        _routing = new(_lifecycle, _tasks, routingProbe ?? new RoutingProbe(), () => _disposed);
        _autostart = new(_settings, _tasks, effectiveSetAutostart, () => _disposed, PublishState, notice => NoticeRequested?.Invoke(this, notice));
        _metadata = new(_tasks, EffectiveProfile, effectiveReadCoreVersion, PublishState);
        _updates = new(_lifecycle, _tasks, _metadata, EffectiveProfile, () => _disposed, PublishState, payload => AppUpdateResultRequested?.Invoke(this, payload));
        _iconSessions = new(_lifecycle, _tasks, _icons, () => IsClosing);
        _settings.Changed += OnSettingsChanged;
        _lifecycle.Changed += OnRuntimeChanged;
        _core.LogReceived += OnLog;
        _icons.CacheChanged += OnIcons;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _ = RefreshMetadataAsync();
    }

    public AppSettings Settings => _settings.Current;
    internal string DataDirectory => Path.GetDirectoryName(_settings.FilePath)!;
    public Uri DashboardUri { get; }
    public bool IsRunning => _core.IsRunning;
    internal bool IsClosing => _disposed || _tasks.IsClosing;
    public int? ProcessId => _core.ProcessId;
    public long RuntimeEpoch => _lifecycle.Epoch;
    public bool IsUpgradeInProgress => _lifecycle.IsUpgradeInProgress;
    public bool IsAutostartUpdating => _autostart.IsUpdating;
    public bool IsAppUpdateChecking => _updates.IsAppUpdateChecking;
    public bool AppUpdateAvailable => _updates.AppUpdateAvailable;
    public string LatestAppVersion => _updates.LatestAppVersion;
    public bool IsCoreUpdateChecking => _updates.IsCoreUpdateChecking;
    public bool CoreUpdateAvailable => _updates.CoreUpdateAvailable;
    public string LatestCoreVersion => _updates.LatestCoreVersion;

    public event EventHandler? StateChanged;
    public event EventHandler? RuntimeStateChanged;
    public event EventHandler<string>? LogReceived;
    public event EventHandler? IconCacheChanged;
    public event EventHandler<HostNotice>? NoticeRequested;
    public event EventHandler<object>? AppUpdateResultRequested;
    public event EventHandler<string>? TrayNotificationRequested;
    public event EventHandler<HostMessageRequest>? MessageRequested;
    public event EventHandler<HostRelaunchRequest>? RelaunchRequested;

    public DashboardRuntimeState BuildRuntimeState(bool isWindowMaximized)
    {
        var kind = _lifecycle.Kind;
        var connection = _lifecycle.Connection;
        var profile = EffectiveProfile(kind);
        var metadata = _metadata.TryGetCurrent(kind, profile);
        var source = CoreUpdateSource.Resolve(metadata?.RawVersion ?? "", kind);
        var apiVersion = _lifecycle.ApiVersion;
        return new()
        {
            IsRunning = _core.IsRunning,
            ProcessId = _core.ProcessId,
            CoreType = kind,
            RuntimeEpoch = _lifecycle.Epoch,
            NetworkRevision = Interlocked.Read(ref _networkRevision),
            CoreTitle = AppSettings.CoreTitleFor(kind),
            CoreVersion = apiVersion.Length > 0 ? apiVersion : metadata?.DisplayVersion ?? "",
            CoreUpdateMode = source.Mode,
            CoreReleaseUrl = source.ReleaseUrl,
            ApiStatus = _lifecycle.ApiStatus,
            ApiIsManaged = _lifecycle.ApiIsManaged,
            ApiUrl = connection.ApiUrl,
            Secret = connection.Secret,
            SecretDecryptionFailed = connection.SecretDecryptionFailed,
            Operation = _lifecycle.Operation,
            RequiresRestart = _lifecycle.RequiresRestart,
            CanUpgradeCore = source.Mode == CoreUpdateModeKind.Automatic && !_lifecycle.IsBusy && !_lifecycle.RequiresRestart
                && !connection.SecretDecryptionFailed && _core.IsRunning
                && _lifecycle.ApiStatus == HostApiStatus.Ready && _lifecycle.ApiIsManaged,
            IsWindowMaximized = isWindowMaximized,
            ReadOnlyTunEnabled = kind == CoreKind.SingBox && metadata?.ConfigKey == CoreMetadataStore.FileMetadataKey(profile.ConfigPath)
                ? metadata?.Tun : null
        };
    }

    public DashboardState BuildState(bool isWindowMaximized)
    {
        var settings = Settings;
        var runtime = BuildRuntimeState(isWindowMaximized);
        var currentUpdate = _updates.MatchesCoreUpdate(runtime.CoreUpdateMode, EffectiveProfile(runtime.CoreType));
        return new()
        {
            Runtime = runtime,
            Profiles = Enum.GetValues<CoreKind>().ToDictionary(AppSettings.WireKind, kind =>
            {
                var profile = settings.Profile(kind);
                return new CoreProfileState(profile.Revision, profile.ExePath, profile.ConfigPath, profile.ApiUrl, profile.Secret, profile.SecretDecryptionFailed);
            }),
            DesktopOptions = settings.DesktopOptions,
            SetupCompleted = settings.SetupCompleted,
            IsAutostartUpdating = IsAutostartUpdating,
            AppVersion = DashboardVersion.Current,
            LatestAppVersion = LatestAppVersion,
            IsAppUpdateChecking = IsAppUpdateChecking,
            AppUpdateAvailable = AppUpdateAvailable,
            LatestCoreVersion = currentUpdate ? LatestCoreVersion : "",
            IsCoreUpdateChecking = IsCoreUpdateChecking,
            CoreUpdateAvailable = currentUpdate && CoreUpdateAvailable,
            LogText = _core.GetLogTail(8000),
            DroppedLogEntries = HostOperationLogger.DroppedEntries,
            LogWriteFailures = HostOperationLogger.WriteFailures,
            IconCacheMap = GetIconCacheMap()
        };
    }

    public IReadOnlyDictionary<string, string> Preferences => Settings.DashboardPreferences;
    public IReadOnlyDictionary<string, string> GetIconCacheMap() => _icons.GetDashboardMap(DashboardUri);

    public async Task<CommandResult> ExecuteAsync(HostRequest request)
    {
        if (_disposed || _tasks.IsClosing) return CommandResult.Rejected(HostResultCode.Closing);
        if (request.Type == HostCommandType.TestRouting) return await _routing.ExecuteAsync(request).ConfigureAwait(false);
        if (request.Type is HostCommandType.GetNetworkDiagnostics or HostCommandType.SetNetworkDiagnostics) return _lifecycle.NetworkDiagnostics(request);
        if (request.Type is HostCommandType.SaveProfile or HostCommandType.Start or HostCommandType.Restart
            or HostCommandType.SwitchCore or HostCommandType.Stop or HostCommandType.UpgradeCore or HostCommandType.CompleteSetup)
        {
            var result = await _lifecycle.ExecuteAsync(request).ConfigureAwait(false);
            if (result.Status == HostCommandStatus.Completed && request.Type is (HostCommandType.Start or HostCommandType.Restart
                or HostCommandType.SwitchCore or HostCommandType.UpgradeCore or HostCommandType.SaveProfile))
            {
                // Metadata is a separate owner, not a prerequisite for acknowledging a committed command.
                _ = RefreshMetadataAsync();
                if (!_disposed) _ = CheckForCoreUpdateAsync();
            }
            return result;
        }
        var response = CommandResult.Rejected(HostResultCode.Closing);
        await _tasks.Run(async token =>
        {
            try
            {
                switch (request.Type)
                {
                    case HostCommandType.SaveDashboardPreferences:
                        await _settings.SavePreferencesAsync(request.Preferences!, token).ConfigureAwait(false);
                        response = CommandResult.Completed(HostResultCode.PreferencesSaved, saved: true); break;
                    case HostCommandType.SetDesktopOption:
                        response = request.Option == DesktopOptionName.Autostart
                            ? await _autostart.SetEnabledAsync(request.Value!.Value, token).ConfigureAwait(false)
                            : await SaveOptionAsync(request.Option!, request.Value!.Value, token).ConfigureAwait(false); break;
                    case HostCommandType.RefreshCoreMetadata:
                        await RefreshMetadataAsync(force: true).ConfigureAwait(false);
                        response = _lifecycle.RefreshConnection(); break;
                    case HostCommandType.CacheProxyIcons:
                        response = _iconSessions.CacheIcons(request); break;
                    default: response = CommandResult.Rejected(HostResultCode.UnknownCommand); break;
                }
            }
            catch (OperationCanceledException) { response = CommandResult.Cancelled(); }
            catch (Exception error)
            {
                HostOperationLogger.Error("host", "Host command failed.", error);
                response = CommandResult.Failed(HostResultCode.SaveFailed, error.Message);
            }
        }).ConfigureAwait(false);
        return response;
    }

    private async Task<CommandResult> SaveOptionAsync(string name, bool value, CancellationToken token)
    {
        await _settings.SetOptionAsync(name, value, token).ConfigureAwait(false);
        return CommandResult.Completed(HostResultCode.OptionSaved, saved: true);
    }

    // Native entry points share the same command path as the WebView.
    public Task<CommandResult> StartCoreAsync(bool showTrayNotification = false) => ExecuteNativeCoreAsync(HostCommandType.Start, showTrayNotification);
    public Task<CommandResult> StopCoreAsync(bool showTrayNotification = false) => ExecuteNativeCoreAsync(HostCommandType.Stop, showTrayNotification);
    public async Task<bool> RestartCoreAsync(bool showTrayNotification = false) =>
        (await ExecuteNativeCoreAsync(HostCommandType.Restart, showTrayNotification).ConfigureAwait(false)).Status == HostCommandStatus.Completed;
    private async Task<CommandResult> ExecuteNativeCoreAsync(string type, bool showTrayNotification)
    {
        var result = await ExecuteAsync(new() { ProtocolVersion = HostBridgeJson.ProtocolVersion, Type = type, CoreType = Settings.ActiveCoreKind }).ConfigureAwait(false);
        if (result.Status == HostCommandStatus.ElevationRequired) RequestElevation();
        if (showTrayNotification) TrayNotificationRequested?.Invoke(this,
            result.Status == HostCommandStatus.Completed ? "内核操作已完成。" : result.Message ?? result.Code);
        return result;
    }

    public void RequestElevation()
    {
        if (!_disposed && !_tasks.IsClosing) RelaunchRequested?.Invoke(this, new(true, true, true));
    }

    internal Task RelaunchAfterAutostartAsync(Func<Task> startReplacement, Func<Task> finishExit) =>
        _autostart.RelaunchAfterAutostartAsync(startReplacement, finishExit);

    public Task ReconcileAutostartAsync() => _autostart.ReconcileAsync();

    private CoreProfile EffectiveProfile(CoreKind kind)
    {
        var current = Settings.Profile(kind);
        var running = _lifecycle.Running;
        return _core.IsRunning && running?.Kind == kind
            ? current with { ExePath = running.Profile.ExePath, ConfigPath = running.Profile.ConfigPath }
            : current;
    }

    public Task RefreshMetadataAsync(bool force = false) => _metadata.RefreshAsync(force);

    public Task CheckForCoreUpdateAsync(CancellationToken cancellationToken = default) =>
        _updates.CheckForCoreUpdateAsync(cancellationToken);

    public Task CheckForAppUpdateAsync(bool manual, CancellationToken cancellationToken = default) =>
        _updates.CheckForAppUpdateAsync(manual, cancellationToken);

    internal void SeedCoreUpdateForTests(CoreProfile profile, bool available, string latestVersion) =>
        _updates.SeedCoreUpdateForTests(CoreMetadataStore.MetadataKey(profile), available, latestVersion);

    public void OpenAppReleasePage() => OpenWeb(AppUpdateChecker.ReleasesPageUrl);
    public void OpenCoreRepositoryPage()
    {
        var url = CoreUpdateSource.RepositoryUrlFor(BuildRuntimeState(false).CoreReleaseUrl);
        if (url.Length > 0) OpenWeb(url);
    }
    public void OpenCoreReleasePage()
    {
        var url = BuildRuntimeState(false).CoreReleaseUrl;
        if (url.Length > 0) OpenWeb(url);
    }
    private void OpenWeb(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception error) { MessageRequested?.Invoke(this, new("无法打开链接", error.Message, MessageBoxIcon.Warning)); }
    }

    private void OnSettingsChanged(object? sender, EventArgs args)
    {
        var selectionChanged = _lastActiveCoreKind != Settings.ActiveCoreKind;
        if (selectionChanged) { _lifecycle.ClearNetworkDiagnostics(); _iconSessions.Reset(); }
        if (!ReferenceEquals(_lastProfiles, Settings.Profiles) || selectionChanged)
        {
            _lastProfiles = Settings.Profiles; _lastActiveCoreKind = Settings.ActiveCoreKind;
            _ = RefreshMetadataAsync(); _updates.ResetCoreUpdateState();
        }
        PublishState();
    }

    internal async Task SaveWindowPlacementAsync(WindowPlacement placement, CancellationToken token = default)
    {
        if (IsClosing)
        {
            return;
        }

        try
        {
            await _settings.SaveWindowPlacementAsync(placement, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || IsClosing)
        {
        }
        catch (Exception error)
        {
            HostOperationLogger.Error("settings", "Failed to persist window placement.", error);
        }
    }

    internal Task SaveWindowPlacementTrackedAsync(WindowPlacement? placement)
    {
        if (placement is null || IsClosing)
        {
            return Task.CompletedTask;
        }

        return _tasks.Run(token => SaveWindowPlacementAsync(placement, token));
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs args) => NotifyNetworkChanged();
    internal void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Resume) NotifyNetworkChanged();
    }
    internal void NotifyNetworkChanged()
    {
        if (IsClosing) return;
        // Retain display history; the frontend uses this revision to schedule fresh diagnostics.
        Interlocked.Increment(ref _networkRevision);
        if (!IsClosing) RuntimeStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnRuntimeChanged(object? sender, EventArgs args)
    {
        _routing.CancelStale();
        if (_lastRuntimeEpoch != _lifecycle.Epoch)
        { _lastRuntimeEpoch = _lifecycle.Epoch; _iconSessions.Reset(); _updates.ResetCoreUpdateState(); _ = RefreshMetadataAsync(); }
        if (_lifecycle.IsUpgradeInProgress) _updates.ResetCoreUpdateState();
        if (!_disposed) RuntimeStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLog(object? sender, string text) => LogReceived?.Invoke(this, text);
    private void OnIcons(object? sender, EventArgs args) => IconCacheChanged?.Invoke(this, args);
    private void PublishState() { if (!_disposed) StateChanged?.Invoke(this, EventArgs.Empty); }
    public void ShowNotice(string code, string? message = null, string severity = "info") =>
        NoticeRequested?.Invoke(this, new HostNotice(code, message, severity));

    public Task<bool> ShutdownAsync() => ShutdownAsync(TimeSpan.FromSeconds(10));
    internal Task<bool> ShutdownAsync(TimeSpan timeout) => _shutdownTask ??= ShutdownOwnedAsync(timeout);
    private async Task<bool> ShutdownOwnedAsync(TimeSpan timeout)
    {
        _disposed = true;
        var core = _lifecycle.ShutdownAsync(timeout);
        var background = _tasks.StopAndWaitAsync(timeout);
        var server = _server.StopAsync();
        await _autostart.DrainAsync().ConfigureAwait(false);
        await Task.WhenAll(core, background, server).ConfigureAwait(false);
        if (!core.Result || !background.Result) HostOperationLogger.Error("shutdown", "Shutdown budget expired; unfinished resources are not disposed under active work.", new TimeoutException());
        Detach();
        if (core.Result) { _lifecycle.Dispose(); _core.Dispose(); }
        if (background.Result) { _tasks.Dispose(); _icons.Dispose(); _updates.Dispose(); _autostart.Dispose(); }
        if (core.Result && background.Result) _settings.Dispose();
        return core.Result;
    }

    internal async Task<bool> RetryCoreShutdownAsync()
    {
        if (!_disposed || _shutdownTask is not { IsCompleted: true })
            throw new InvalidOperationException("只能在退出失败后重试停止内核。");
        var stopped = await _lifecycle.ShutdownAsync(TimeSpan.FromSeconds(10));
        if (stopped)
        {
            _lifecycle.Dispose();
            _core.Dispose();
            _shutdownTask = Task.FromResult(true);
        }
        return stopped;
    }

    private void Detach()
    {
        _settings.Changed -= OnSettingsChanged;
        _lifecycle.Changed -= OnRuntimeChanged;
        _core.LogReceived -= OnLog;
        _icons.CacheChanged -= OnIcons;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    public void Dispose()
    {
        Detach();
        if (_shutdownTask is null) _ = ShutdownAsync();
    }
}

internal sealed record HostRelaunchRequest(bool StartCore, bool StartMinimized, bool ElevatedRestart);
internal sealed record HostMessageRequest(string Title, string Message, MessageBoxIcon Icon);
