using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace Dashboard;

internal sealed class DashboardHost : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly CoreProcessManager _core;
    private readonly CoreLifecycleController _lifecycle;
    private readonly Func<string, CoreKind, CancellationToken, Task<string>> _readCoreVersion;
    private readonly Func<bool, Task<AutostartOperationResult>> _setAutostart;
    private readonly ProxyGroupIconCache _icons;
    private readonly DashboardServer _server;
    private readonly ShutdownTaskTracker _tasks = new();
    private readonly SemaphoreSlim _autostartGate = new(1, 1);
    private readonly SemaphoreSlim _appUpdateGate = new(1, 1);
    private readonly SemaphoreSlim _coreUpdateGate = new(1, 1);
    private readonly object _routingSync = new();
    private CancellationTokenSource? _routingCancellation;
    private RoutingProbeSession? _routingSession;
    private int _routingBusy;
    private readonly RoutingProbe _routingProbe;
    private readonly object _metadataSync = new();
    private readonly Dictionary<CoreKind, Metadata> _metadata = new();
    private Task? _metadataTask;
    private bool _metadataAgain;
    private bool _metadataForce;
    private int _coreUpdatePending;
    private string _coreUpdateMetadataKey = "";
    private long _iconGeneration;
    private CancellationTokenSource? _iconCancellation;
    private long _lastRuntimeEpoch;
    private long _networkRevision;
    private CoreProfiles _lastProfiles;
    private CoreKind _lastActiveCoreKind;
    private Task<bool>? _shutdownTask;
    private bool _disposed;
    private string[]? _iconUrls;

    private sealed record Metadata(string Key, string ConfigKey, string RawVersion, string DisplayVersion, bool? Tun, bool NeedsRetry);

    public DashboardHost(string? dataDirectory = null, string? dashboardDirectory = null, bool ephemeralPort = false,
        Func<bool>? isAdministrator = null, int testPort = 0,
        Func<string, CoreKind, CancellationToken, Task<string>>? readCoreVersion = null,
        Func<bool, Task<AutostartOperationResult>>? setAutostart = null,
        CoreProcessManager? core = null, RoutingProbe? routingProbe = null)
    {
        _core = core ?? new CoreProcessManager();
        _routingProbe = routingProbe ?? new RoutingProbe();
        _readCoreVersion = readCoreVersion ?? CoreVersionReader.ReadAsync;
        _setAutostart = setAutostart ?? AutostartManager.SetEnabledAsync;
        _settings = new SettingsStore(dataDirectory);
        _lastProfiles = Settings.Profiles;
        _lastActiveCoreKind = Settings.ActiveCoreKind;
        _icons = new ProxyGroupIconCache(Path.Combine(dataDirectory ?? AppSettings.AppDirectory, "resources", "icon-cache"));
        _server = new DashboardServer(dashboardDirectory ?? Path.Combine(AppSettings.ResourceDirectory, "dashboard"), _icons.CacheDirectory);
        DashboardUri = ephemeralPort ? _server.StartForTests(testPort) : _server.Start();
        _lifecycle = new(_settings, _core, isAdministrator, _readCoreVersion);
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
    public bool IsAutostartUpdating { get; private set; }
    public bool IsAppUpdateChecking { get; private set; }
    public bool AppUpdateAvailable { get; private set; }
    public string LatestAppVersion { get; private set; } = "";
    public bool IsCoreUpdateChecking { get; private set; }
    public bool CoreUpdateAvailable { get; private set; }
    public string LatestCoreVersion { get; private set; } = "";

    public event EventHandler? StateChanged;
    public event EventHandler? RuntimeStateChanged;
    public event EventHandler<string>? LogReceived;
    public event EventHandler? IconCacheChanged;
    public event EventHandler<string>? NoticeRequested;
    public event EventHandler<object>? AppUpdateResultRequested;
    public event EventHandler<string>? TrayNotificationRequested;
    public event EventHandler<HostMessageRequest>? MessageRequested;
    public event EventHandler<HostRelaunchRequest>? RelaunchRequested;

    public DashboardRuntimeState BuildRuntimeState(bool isWindowMaximized)
    {
        var kind = _lifecycle.Kind;
        var connection = _lifecycle.Connection;
        Metadata? metadata;
        lock (_metadataSync) _metadata.TryGetValue(kind, out metadata);
        var profile = EffectiveProfile(kind);
        if (metadata?.Key != MetadataKey(profile)) metadata = null;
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
            ReadOnlyTunEnabled = kind == CoreKind.SingBox && metadata?.ConfigKey == FileMetadataKey(profile.ConfigPath)
                ? metadata?.Tun : null
        };
    }

    public DashboardState BuildState(bool isWindowMaximized)
    {
        var settings = Settings;
        var runtime = BuildRuntimeState(isWindowMaximized);
        var currentUpdate = runtime.CoreUpdateMode == CoreUpdateModeKind.Automatic
            && _coreUpdateMetadataKey == MetadataKey(EffectiveProfile(runtime.CoreType));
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
        if (request.Type == HostCommandType.TestRouting) return await TestRoutingAsync(request).ConfigureAwait(false);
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
                            ? await SetAutostartAsync(request.Value!.Value, token).ConfigureAwait(false)
                            : await SaveOptionAsync(request.Option!, request.Value!.Value, token).ConfigureAwait(false); break;
                    case HostCommandType.RefreshCoreMetadata:
                        await RefreshMetadataAsync(force: true).ConfigureAwait(false);
                        response = _lifecycle.RefreshConnection(); break;
                    case HostCommandType.CacheProxyIcons:
                        response = CacheProxyIcons(request); break;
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

    private async Task<CommandResult> TestRoutingAsync(HostRequest request)
    {
        if (request.CoreType is not { } kind || request.ExpectedRuntimeEpoch is not { } epoch
            || request.Draft is not null || !RoutingProbe.ValidTargetIds(request.TargetIds)) return CommandResult.Rejected(HostResultCode.InvalidInput);
        if (Interlocked.CompareExchange(ref _routingBusy, 1, 0) != 0) return CommandResult.Rejected(HostResultCode.Busy);
        var result = CommandResult.Rejected(HostResultCode.Closing);
        try
        {
            await _tasks.Run(async lifetime =>
            {
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                var rejected = _lifecycle.CaptureRoutingSession(kind, epoch, out var session);
                if (rejected is not null) { result = rejected; return; }
                lock (_routingSync)
                {
                    _routingSession = session;
                    _routingCancellation = cancel;
                }
                // Capture never holds the host routing lock: lifecycle events can be
                // published synchronously while its own shutdown lock is held.
                CancelStaleRouting();
                try
                {
                    var rows = await Task.Run(() => _routingProbe.RunAsync(session!, cancel.Token, request.TargetIds), cancel.Token).ConfigureAwait(false);
                    var stale = _lifecycle.CaptureRoutingSession(kind, epoch, out _);
                    result = cancel.IsCancellationRequested || stale is not null
                        ? CommandResult.Cancelled() : new(HostCommandStatus.Completed, HostResultCode.RoutingTested, Routing: rows);
                }
                catch (OperationCanceledException) { result = CommandResult.Cancelled(); }
                catch (Exception)
                {
                    // Exceptions may contain endpoints or API secrets. Never log their text.
                    result = CommandResult.Failed(HostResultCode.RoutingProbeFailed);
                }
                finally
                {
                    lock (_routingSync) { _routingCancellation = null; _routingSession = null; }
                }
            }).ConfigureAwait(false);
            return result;
        }
        finally { Interlocked.Exchange(ref _routingBusy, 0); }
    }

    private void CancelStaleRouting()
    {
        RoutingProbeSession? session;
        CancellationTokenSource? cancellation;
        lock (_routingSync) { session = _routingSession; cancellation = _routingCancellation; }
        if (session is not null
            && (_disposed || _lifecycle.CaptureRoutingSession(session.Kind, session.Epoch, out _) is not null))
        {
            // Completion may dispose the source after this snapshot. Never run
            // cancellation callbacks under either the routing or lifecycle lock.
            try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        }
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

    internal async Task RelaunchAfterAutostartAsync(Func<Task> startReplacement, Func<Task> finishExit)
    {
        await _autostartGate.WaitAsync();
        Task exit;
        try
        {
            if (_disposed || _tasks.IsClosing) throw new InvalidOperationException("Dashboard 已进入退出流程。");
            await startReplacement(); // UAC or identity confirmation failure leaves the old host usable.
            exit = finishExit(); // seals new host work synchronously before the gate is released
        }
        finally { _autostartGate.Release(); }
        await exit;
    }

    public Task ReconcileAutostartAsync() => _tasks.Run(async token =>
    {
        // Only reconcile this version's explicitly enabled task. No registry/old-install migration.
        if (!Settings.DesktopOptions.Autostart) return;
        var status = await Task.Run(AutostartManager.QueryStatus, token).ConfigureAwait(false);
        if (!status.IsValid)
        {
            var result = await SetAutostartAsync(true, token).ConfigureAwait(false);
            if (result.Status != HostCommandStatus.Completed) NoticeRequested?.Invoke(this, result.Message ?? result.Code);
        }
    });

    private async Task<CommandResult> SetAutostartAsync(bool value, CancellationToken token)
    {
        if (!await _autostartGate.WaitAsync(0, token).ConfigureAwait(false)) return CommandResult.Rejected(HostResultCode.Busy);
        try
        {
            token.ThrowIfCancellationRequested();
            if (_disposed) return CommandResult.Rejected(HostResultCode.Closing);
            IsAutostartUpdating = true;
            PublishState();
            var previous = Settings.DesktopOptions.Autostart;
            var result = await _setAutostart(value).ConfigureAwait(false);
            if (!result.Success) return CommandResult.Failed(HostResultCode.AutostartFailed, result.Message);
            try
            {
                // The OS operation completed: persist its verified result even during shutdown.
                await _settings.SetOptionAsync(DesktopOptionName.Autostart, value, CancellationToken.None).ConfigureAwait(false);
                return CommandResult.Completed(HostResultCode.OptionSaved, saved: true);
            }
            catch (Exception error)
            {
                AutostartOperationResult rollback;
                try { rollback = await _setAutostart(previous).ConfigureAwait(false); }
                catch (Exception rollbackError)
                {
                    HostOperationLogger.Error("autostart", "Unable to restore autostart after settings commit failed.", rollbackError);
                    return CommandResult.Failed(HostResultCode.AutostartRollbackFailed, "设置未保存，系统自启状态也未能恢复，请检查任务计划程序：" + error.Message + "；" + rollbackError.Message);
                }
                if (!rollback.Success)
                    return CommandResult.Failed(HostResultCode.AutostartRollbackFailed, "设置未保存，系统自启状态也未能恢复，请检查任务计划程序：" + error.Message + "；" + rollback.Message);
                return CommandResult.Failed(HostResultCode.AutostartNotSaved, "设置未保存，系统自启状态已恢复：" + error.Message);
            }
        }
        finally { IsAutostartUpdating = false; _autostartGate.Release(); PublishState(); }
    }

    private CoreProfile EffectiveProfile(CoreKind kind)
    {
        var current = Settings.Profile(kind);
        var running = _lifecycle.Running;
        return _core.IsRunning && running?.Kind == kind
            ? current with { ExePath = running.Profile.ExePath, ConfigPath = running.Profile.ConfigPath }
            : current;
    }

    private static string MetadataKey(CoreProfile profile) => FileMetadataKey(profile.ExePath);

    private static string FileMetadataKey(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : path + "|missing";
    }

    public Task RefreshMetadataAsync(bool force = false)
    {
        lock (_metadataSync)
        {
            if (_tasks.IsClosing) return Task.CompletedTask;
            _metadataAgain = true;
            _metadataForce |= force;
            if (_metadataTask is { IsCompleted: false }) return _metadataTask;
            _metadataTask = _tasks.Run(token => Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    bool forced;
                    lock (_metadataSync)
                    {
                        if (!_metadataAgain) { _metadataTask = null; return; }
                        _metadataAgain = false; forced = _metadataForce; _metadataForce = false;
                    }
                    foreach (var kind in Enum.GetValues<CoreKind>())
                    {
                        var profile = EffectiveProfile(kind);
                        var key = MetadataKey(profile);
                        var configKey = FileMetadataKey(profile.ConfigPath);
                        Metadata? cached;
                        lock (_metadataSync) _metadata.TryGetValue(kind, out cached);
                        var reuseVersion = !forced && cached?.Key == key && !cached.NeedsRetry;
                        if (reuseVersion && cached!.ConfigKey == configKey) continue;
                        var raw = reuseVersion ? cached!.RawVersion : "";
                        var failed = false;
                        var exists = File.Exists(profile.ExePath);
                        if (!reuseVersion)
                        {
                            try { if (exists) raw = await _readCoreVersion(profile.ExePath, kind, token).ConfigureAwait(false); }
                            catch (OperationCanceledException) { return; }
                            catch (Exception error) { failed = true; HostOperationLogger.Error("version", "Core metadata query failed.", error); }
                        }
                        var version = CoreUpdateChecker.DisplayVersion(raw, kind);
                        var tun = kind == CoreKind.SingBox ? ReadTun(profile.ConfigPath) : null;
                        var currentProfile = EffectiveProfile(kind);
                        if (MetadataKey(currentProfile) != key || FileMetadataKey(currentProfile.ConfigPath) != configKey)
                        { lock (_metadataSync) _metadataAgain = true; continue; }
                        lock (_metadataSync) _metadata[kind] = new(key, configKey, raw, version, tun, failed || (exists && version.Length == 0));
                    }
                    PublishState();
                }
            }, token));
            return _metadataTask;
        }
    }

    private static bool? ReadTun(string path)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!json.RootElement.TryGetProperty("inbounds", out var inbounds)) return false;
            if (inbounds.ValueKind != JsonValueKind.Array) return null;
            var hasTun = false;
            foreach (var item in inbounds.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(type.GetString())) return null;
                var disabled = false;
                var enabled = true;
                if (item.TryGetProperty("disabled", out var disabledValue))
                {
                    if (disabledValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                    disabled = disabledValue.GetBoolean();
                }
                if (item.TryGetProperty("enabled", out var enabledValue))
                {
                    if (enabledValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                    enabled = enabledValue.GetBoolean();
                }
                hasTun |= type.GetString() == "tun" && !disabled && enabled;
            }
            return hasTun;
        }
        catch { return null; }
    }

    public Task CheckForCoreUpdateAsync(CancellationToken cancellationToken = default) => _tasks.Run(async lifetime =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var token = linked.Token;
        if (!await _coreUpdateGate.WaitAsync(0, token).ConfigureAwait(false)) { Interlocked.Exchange(ref _coreUpdatePending, 1); return; }
        IsCoreUpdateChecking = true;
        ResetCoreUpdateState();
        var kind = _lifecycle.Kind;
        var epoch = _lifecycle.Epoch;
        try
        {
            await RefreshMetadataAsync().ConfigureAwait(false);
            Metadata? metadata;
            lock (_metadataSync) _metadata.TryGetValue(kind, out metadata);
            if (metadata is null || metadata.Key != MetadataKey(EffectiveProfile(kind))
                || CoreUpdateSource.Resolve(metadata.RawVersion, kind).Mode != CoreUpdateModeKind.Automatic) return;
            var result = await CoreUpdateChecker.CheckReleaseAsync(CoreUpgradeSupport.SharedClient, metadata.RawVersion, kind == CoreKind.SingBox, token).ConfigureAwait(false);
            if (kind == _lifecycle.Kind && epoch == _lifecycle.Epoch && !_disposed
                && metadata.Key == MetadataKey(EffectiveProfile(kind)))
            { _coreUpdateMetadataKey = metadata.Key; LatestCoreVersion = result.LatestVersion; CoreUpdateAvailable = result.UpdateAvailable; }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { HostOperationLogger.Error("update", "Core update check failed.", error); }
        finally
        {
            IsCoreUpdateChecking = false;
            _coreUpdateGate.Release();
            PublishState();
            if (Interlocked.Exchange(ref _coreUpdatePending, 0) != 0 && !_tasks.IsClosing) _ = CheckForCoreUpdateAsync(CancellationToken.None);
        }
    });

    public Task CheckForAppUpdateAsync(bool manual, CancellationToken cancellationToken = default) => _tasks.Run(async lifetime =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        if (!await _appUpdateGate.WaitAsync(0, linked.Token).ConfigureAwait(false))
        { PublishAppUpdateResult(AppUpdateResultKind.Busy, manual); return; }
        IsAppUpdateChecking = true; PublishState();
        try
        {
            var result = await AppUpdateChecker.CheckAsync(DashboardVersion.Current, cancellationToken: linked.Token).ConfigureAwait(false);
            LatestAppVersion = result.LatestVersion;
            AppUpdateAvailable = result.UpdateAvailable;
            PublishAppUpdateResult(AppUpdateAvailable ? AppUpdateResultKind.Available : AppUpdateResultKind.UpToDate, manual);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { HostOperationLogger.Error("update", "Dashboard update check failed.", error); PublishAppUpdateResult(AppUpdateResultKind.Failed, manual); }
        finally { IsAppUpdateChecking = false; _appUpdateGate.Release(); PublishState(); }
    });

    private void PublishAppUpdateResult(string result, bool manual) => AppUpdateResultRequested?.Invoke(this,
        HostOutboundMessage.AppUpdateResult(result, manual, DashboardVersion.Current, LatestAppVersion));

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

    private CommandResult CacheProxyIcons(HostRequest command)
    {
        var urls = command.IconUrls!.Select(url => new Uri(url).AbsoluteUri)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        CancellationTokenSource request;
        long generation;
        bool scanExisting;
        lock (_metadataSync)
        {
            if (command.CoreType != _lifecycle.Kind || command.ExpectedRuntimeEpoch != _lifecycle.Epoch)
                return CommandResult.Rejected(HostResultCode.StaleSession);
            scanExisting = _iconUrls is null || !_iconUrls.SequenceEqual(urls);
            if (!scanExisting && _iconCancellation is not null) return CommandResult.Completed(HostResultCode.IconsQueued);
            _iconUrls = urls;
            generation = Interlocked.Increment(ref _iconGeneration);
            _iconCancellation?.Cancel();
            request = CancellationTokenSource.CreateLinkedTokenSource(_tasks.Token);
            _iconCancellation = request;
        }
        _ = _tasks.Run(async _ =>
        {
            using (request)
            {
                bool Current() => !IsClosing && !request.IsCancellationRequested
                    && command.CoreType == _lifecycle.Kind && command.ExpectedRuntimeEpoch == _lifecycle.Epoch
                    && generation == Interlocked.Read(ref _iconGeneration);
                try
                {
                    if (scanExisting) await _icons.LoadExistingAsync(urls, Current, request.Token).ConfigureAwait(false);
                    await _icons.RefreshAsync(urls, Current, request.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    lock (_metadataSync) { if (ReferenceEquals(_iconCancellation, request)) _iconUrls = null; }
                }
                catch (Exception error)
                {
                    lock (_metadataSync) { if (ReferenceEquals(_iconCancellation, request)) _iconUrls = null; }
                    HostOperationLogger.Error("icon-cache", "Icon refresh failed.", error);
                }
                finally { lock (_metadataSync) { if (ReferenceEquals(_iconCancellation, request)) _iconCancellation = null; } }
            }
        });
        return CommandResult.Completed(HostResultCode.IconsQueued);
    }

    private void ResetIconCache()
    {
        lock (_metadataSync)
        {
            Interlocked.Increment(ref _iconGeneration);
            _iconUrls = null;
            _iconCancellation?.Cancel();
            _iconCancellation = null;
        }
        _icons.ClearPublishedMap();
    }

    private void OnSettingsChanged(object? sender, EventArgs args)
    {
        var selectionChanged = _lastActiveCoreKind != Settings.ActiveCoreKind;
        if (selectionChanged) { _lifecycle.ClearNetworkDiagnostics(); ResetIconCache(); }
        if (!ReferenceEquals(_lastProfiles, Settings.Profiles) || selectionChanged)
        {
            _lastProfiles = Settings.Profiles; _lastActiveCoreKind = Settings.ActiveCoreKind;
            _ = RefreshMetadataAsync(); ResetCoreUpdateState();
        }
        PublishState();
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
        CancelStaleRouting();
        if (_lastRuntimeEpoch != _lifecycle.Epoch)
        { _lastRuntimeEpoch = _lifecycle.Epoch; ResetIconCache(); ResetCoreUpdateState(); _ = RefreshMetadataAsync(); }
        if (_lifecycle.IsUpgradeInProgress) ResetCoreUpdateState();
        if (!_disposed) RuntimeStateChanged?.Invoke(this, EventArgs.Empty);
    }
    private void ResetCoreUpdateState() { _coreUpdateMetadataKey = ""; LatestCoreVersion = ""; CoreUpdateAvailable = false; PublishState(); }
    private void OnLog(object? sender, string text) => LogReceived?.Invoke(this, text);
    private void OnIcons(object? sender, EventArgs args) => IconCacheChanged?.Invoke(this, args);
    private void PublishState() { if (!_disposed) StateChanged?.Invoke(this, EventArgs.Empty); }
    public void ShowNotice(string text) => NoticeRequested?.Invoke(this, text);
    public static bool IsRunningAsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public Task<bool> ShutdownAsync() => ShutdownAsync(TimeSpan.FromSeconds(10));
    internal Task<bool> ShutdownAsync(TimeSpan timeout) => _shutdownTask ??= ShutdownOwnedAsync(timeout);
    private async Task<bool> ShutdownOwnedAsync(TimeSpan timeout)
    {
        _disposed = true;
        var core = _lifecycle.ShutdownAsync(timeout);
        var background = _tasks.StopAndWaitAsync(timeout);
        var server = _server.StopAsync();
        // The autostart gate covers both the OS mutation and its settings commit.
        // New work is sealed above; an accepted mutation must finish before exit.
        await _autostartGate.WaitAsync().ConfigureAwait(false);
        _autostartGate.Release();
        await Task.WhenAll(core, background, server).ConfigureAwait(false);
        if (!core.Result || !background.Result) HostOperationLogger.Error("shutdown", "Shutdown budget expired; unfinished resources are not disposed under active work.", new TimeoutException());
        Detach();
        if (core.Result) { _lifecycle.Dispose(); _core.Dispose(); }
        if (background.Result) { _tasks.Dispose(); _icons.Dispose(); }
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
