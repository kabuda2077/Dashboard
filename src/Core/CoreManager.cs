using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Dashboard.Diagnostics;

namespace Dashboard.Core;

internal enum CoreRuntimeStatus
{
    Stopped,
    Starting,
    Running,
    Stopping
}

internal sealed record CoreRuntimeSnapshot(
    CoreKind ActiveCore,
    CoreRuntimeStatus Status,
    string ApiStatus,
    string ApiUrl,
    string Secret,
    string CoreVersion,
    bool? TunEnabled,
    string? ConfigError,
    long RuntimeEpoch,
    int? ProcessId,
    string CoreUpdateMode,
    string CoreReleaseUrl,
    bool CoreUpdateAvailable,
    bool CoreUpdateChecked,
    bool CoreUpdateChecking,
    string LatestCoreVersion,
    string CoreBuildInfo,
    bool CoreUpgrading);

internal sealed class CoreManager : IDisposable
{
    private const int MaxLogLines = 500;
    private const int MaxLogLineLength = 8192;
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ApiProbeRequestTimeout = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan ApiProbeTotalTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ApiProbeRetryDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan TunReadyGraceTimeout = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan TunReadyPollDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan SelfUpgradeRecoveryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SelfUpgradeRecoveryPollDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan AutoUpdateCheckCooldown = TimeSpan.FromHours(24);

    private readonly SettingsStore _settings;
    private readonly Func<bool> _isAdministrator;
    private readonly Func<string, CoreKind, CancellationToken, Task<string>> _readCoreVersion;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly Lock _stateLock = new();
    private readonly Lock _logLock = new();
    private readonly Queue<string> _logBuffer = new(MaxLogLines);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    private readonly HttpClient _releaseHttpClient = CoreUpdateChecker.CreateReleaseHttpClient();

    private Process? _process;
    private CoreProcessJob? _job;
    private CancellationTokenSource? _probeCts;
    private CoreRuntimeStatus _status = CoreRuntimeStatus.Stopped;
    private string _apiStatus = "stopped";
    private string _coreVersion = "";
    private long _runtimeEpoch;
    private bool _isUpgrading;
    private bool _expectSelfRestart;
    private string _metadataKey = "";
    private string _metadataRawVersion = "";
    private string _metadataDisplayVersion = "";
    private string _metadataBuildInfo = "";
    private string _coreUpdateMode = CoreUpdateMode.Unknown;
    private string _coreReleaseUrl = "";
    private bool _coreUpdateAvailable;
    private string _latestCoreVersion = "";
    private string _updateCheckedKey = "";
    private DateTimeOffset? _lastUpdateCheckUtc;
    private bool _metadataRefreshInFlight;
    private bool _updateCheckInFlight;
    private bool _disposed;

    public CoreManager(
        SettingsStore settings,
        Func<bool>? isAdministrator = null,
        Func<string, CoreKind, CancellationToken, Task<string>>? readCoreVersion = null)
    {
        _settings = settings;
        _isAdministrator = isAdministrator ?? Shell.ElevationHandoff.IsRunningAsAdministrator;
        _readCoreVersion = readCoreVersion ?? CoreVersionReader.ReadAsync;
        _settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? StateChanged;
    public event EventHandler<string>? LogAppended;

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
            {
                return _process is { HasExited: false };
            }
        }
    }

    public long RuntimeEpoch
    {
        get
        {
            lock (_stateLock)
            {
                return _runtimeEpoch;
            }
        }
    }

    public bool IsApiReady
    {
        get
        {
            lock (_stateLock)
            {
                return _process is { HasExited: false }
                    && _status == CoreRuntimeStatus.Running
                    && string.Equals(_apiStatus, "ready", StringComparison.Ordinal);
            }
        }
    }

    public bool RequiresElevationToStart()
    {
        var settings = _settings.Current;
        var kind = settings.ActiveCoreKind;
        var profile = settings.GetProfile(kind);
        if (string.IsNullOrWhiteSpace(profile.ExePath) || !File.Exists(profile.ExePath))
        {
            return false;
        }

        var parsed = CoreConfigParser.ParseFile(kind, profile.ConfigPath);
        return string.IsNullOrEmpty(parsed.ErrorCode) && parsed.TunEnabled == true;
    }

    public CoreRuntimeSnapshot GetSnapshot()
    {
        var currentSettings = _settings.Current;
        var kind = currentSettings.ActiveCoreKind;
        var profile = currentSettings.GetProfile(kind);
        var parsed = CoreConfigParser.ParseFile(kind, profile.ConfigPath);
        var currentExeKey = ComputeExeMetadataKey(kind, profile.ExePath);
        var needsMetadataRefresh = false;

        CoreRuntimeSnapshot snapshot;
        lock (_stateLock)
        {
            var running = _process is { HasExited: false } || _expectSelfRestart;
            var status = running ? _status : (_status == CoreRuntimeStatus.Stopping ? CoreRuntimeStatus.Stopping : CoreRuntimeStatus.Stopped);
            var apiStatus = running ? _apiStatus : "stopped";
            var pid = _process is { HasExited: false } ? _process.Id : (int?)null;

            var metadataMatches = currentExeKey.Length > 0 && string.Equals(_metadataKey, currentExeKey, StringComparison.Ordinal);
            if (currentExeKey.Length > 0 && !metadataMatches && !_disposed)
            {
                needsMetadataRefresh = true;
            }

            var displayVersion = running && !string.IsNullOrEmpty(_coreVersion)
                ? _coreVersion
                : (metadataMatches ? _metadataDisplayVersion : "");

            snapshot = new CoreRuntimeSnapshot(
                kind,
                status,
                apiStatus,
                parsed.ApiUrl,
                parsed.Secret,
                displayVersion,
                parsed.TunEnabled,
                parsed.ErrorCode,
                _runtimeEpoch,
                pid,
                metadataMatches ? _coreUpdateMode : CoreUpdateMode.Unknown,
                metadataMatches ? _coreReleaseUrl : "",
                metadataMatches && _coreUpdateAvailable,
                metadataMatches && string.Equals(_updateCheckedKey, currentExeKey, StringComparison.Ordinal),
                _updateCheckInFlight,
                metadataMatches ? _latestCoreVersion : "",
                metadataMatches ? _metadataBuildInfo : "",
                _isUpgrading);
        }

        if (needsMetadataRefresh)
        {
            ScheduleMetadataRefresh();
        }

        return snapshot;
    }

    public void ScheduleMetadataRefresh()
    {
        lock (_stateLock)
        {
            if (_disposed || _metadataRefreshInFlight) return;
            _metadataRefreshInFlight = true;
        }

        _ = Task.Run(RunMetadataRefreshLoopAsync);
    }

    public string GetLogTail()
    {
        lock (_logLock)
        {
            var sb = new StringBuilder();
            foreach (var line in _logBuffer)
            {
                sb.Append(line);
            }

            return sb.ToString();
        }
    }

    public void ClearLogs()
    {
        lock (_logLock)
        {
            _logBuffer.Clear();
        }
    }

    public async Task<(bool Ok, string? ErrorCode, string? Detail)> StartAsync(CancellationToken ct = default)
    {
        await _operationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await StartCoreLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<(bool Ok, string? ErrorCode, string? Detail)> StopAsync(CancellationToken ct = default)
    {
        await _operationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreLockedAsync().ConfigureAwait(false);
            return (true, null, null);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<(bool Ok, string? ErrorCode, string? Detail)> RestartAsync(CancellationToken ct = default)
    {
        await _operationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreLockedAsync().ConfigureAwait(false);
            return await StartCoreLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<(bool Ok, string? ErrorCode, string? Detail)> SwitchCoreAsync(CoreKind target, CancellationToken ct = default)
    {
        await _operationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wasRunning = IsRunning;
            if (wasRunning)
            {
                await StopCoreLockedAsync().ConfigureAwait(false);
            }

            _settings.Update(s => s with { ActiveCore = AppSettings.WireCoreKind(target) });
            IncrementEpoch();
            RaiseStateChanged();

            if (!wasRunning)
            {
                return (true, null, null);
            }

            return await StartCoreLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<(bool Ok, string? ErrorCode, string? Detail)> UpgradeCoreAsync(CancellationToken ct = default)
    {
        if (!await _operationGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return (false, "busy", null);
        }

        CoreProcessJob? jobToDispose = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var settings = _settings.Current;
            var kind = settings.ActiveCoreKind;
            var profile = settings.GetProfile(kind);
            if (string.IsNullOrWhiteSpace(profile.ExePath) || !File.Exists(profile.ExePath))
            {
                return (false, "core_exe_missing", profile.ExePath);
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
            var token = linked.Token;

            var (exeKey, _, source) = await EnsureMetadataFreshAsync(kind, profile.ExePath, force: true, token).ConfigureAwait(false);
            if (source.Mode == CoreUpdateMode.Manual)
            {
                return (false, "upgrade_manual_only", source.ReleaseUrl);
            }

            if (source.Mode != CoreUpdateMode.Automatic)
            {
                return (false, "upgrade_unknown_source", null);
            }

            Process? previousProcess;
            CoreProcessJob? job;
            int previousPid;
            lock (_stateLock)
            {
                if (_process is null || _process.HasExited)
                {
                    return (false, "upgrade_not_running", null);
                }

                if (_status != CoreRuntimeStatus.Running || !string.Equals(_apiStatus, "ready", StringComparison.Ordinal))
                {
                    return (false, "upgrade_api_not_ready", null);
                }

                previousProcess = _process;
                job = _job;
                previousPid = previousProcess.Id;
            }

            var parsed = CoreConfigParser.ParseFile(kind, profile.ConfigPath);
            if (!string.IsNullOrEmpty(parsed.ErrorCode))
            {
                return (false, parsed.ErrorCode, profile.ConfigPath);
            }

            var fullExePath = Path.GetFullPath(profile.ExePath);
            lock (_stateLock)
            {
                _isUpgrading = true;
                _expectSelfRestart = true;
            }

            RaiseStateChanged();
            AppendLogLine("[host] Requesting mihomo self-upgrade...", "");

            MihomoUpgradeResult upgradeResult;
            try
            {
                upgradeResult = await MihomoUpgradeClient.UpgradeAsync(
                    _httpClient,
                    parsed.ApiUrl,
                    parsed.Secret,
                    token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_lifetimeCts.IsCancellationRequested)
            {
                HostLogger.Warn("upgrade", "mihomo self-upgrade request timed out.");
                return (false, "upgrade_timeout", null);
            }
            catch (HttpRequestException ex)
            {
                HostLogger.Warn("upgrade", $"mihomo self-upgrade request failed: {ex.Message}");
                return (false, "upgrade_failed", ex.Message);
            }

            if (!upgradeResult.Ok)
            {
                AppendLogLine($"[host] Core upgrade failed: {upgradeResult.Detail ?? upgradeResult.ErrorCode}", "");
                return (false, upgradeResult.ErrorCode, upgradeResult.Detail);
            }

            if (upgradeResult.AlreadyLatest)
            {
                lock (_stateLock)
                {
                    if (string.Equals(_metadataKey, exeKey, StringComparison.Ordinal))
                    {
                        _coreUpdateAvailable = false;
                        _latestCoreVersion = "";
                        _updateCheckedKey = exeKey;
                        _lastUpdateCheckUtc = DateTimeOffset.UtcNow;
                    }
                }

                AppendLogLine("[host] Core is already using the latest version.", "");
                return (true, "upgrade_already_latest", upgradeResult.Detail);
            }

            AppendLogLine("[host] Upgrade downloaded; waiting for mihomo self-restart...", "");
            var restarted = await WaitForRestartedCoreAsync(job, fullExePath, previousPid, token).ConfigureAwait(false);
            if (restarted is null)
            {
                HostLogger.Warn("upgrade", "Timed out waiting for restarted mihomo process inside Job Object.");
                AppendLogLine("[host] Upgrade completed request, but restarted core process could not be confirmed.", "");
                return (false, "upgrade_unconfirmed", null);
            }

            CancellationToken probeToken;
            long newEpoch;
            CancellationTokenSource? oldProbeCts;
            var shouldDisposePrevious = false;
            try
            {
                restarted.EnableRaisingEvents = true;
                restarted.Exited += (_, _) => OnProcessExited(restarted);

                lock (_stateLock)
                {
                    shouldDisposePrevious = ReferenceEquals(_process, previousProcess);
                    oldProbeCts = _probeCts;
                    _process = restarted;
                    _status = CoreRuntimeStatus.Running;
                    _apiStatus = "probing";
                    _coreVersion = "";
                    _runtimeEpoch++;
                    newEpoch = _runtimeEpoch;
                    _expectSelfRestart = false;
                    _probeCts = new CancellationTokenSource();
                    probeToken = _probeCts.Token;
                }

                try { oldProbeCts?.Cancel(); }
                catch { }
                oldProbeCts?.Dispose();

                if (shouldDisposePrevious)
                {
                    _ = Task.Run(() =>
                    {
                        try { previousProcess.WaitForExit(3000); }
                        catch { }
                        previousProcess.Dispose();
                    }, CancellationToken.None);
                }

                if (restarted.HasExited)
                {
                    OnProcessExited(restarted);
                    return (false, "upgrade_unconfirmed", null);
                }
            }
            catch (Exception ex)
            {
                restarted.Dispose();
                HostLogger.Error("upgrade", "Failed to adopt restarted mihomo process.", ex);
                return (false, "upgrade_unconfirmed", ex.Message);
            }

            HostLogger.Info("upgrade", $"Adopted self-upgraded mihomo (pid={restarted.Id}, epoch={newEpoch}).");
            AppendLogLine($"[host] Core self-upgrade restarted (PID {restarted.Id})", "");
            RaiseStateChanged();

            await ProbeApiAsync(
                restarted,
                CoreKind.Mihomo,
                parsed.ApiUrl,
                parsed.Secret,
                parsed.TunEnabled == true,
                newEpoch,
                probeToken,
                triggerUpdateCheck: false).ConfigureAwait(false);

            var (newExeKey, _, _) = await EnsureMetadataFreshAsync(CoreKind.Mihomo, fullExePath, force: true, token).ConfigureAwait(false);
            lock (_stateLock)
            {
                if (newExeKey.Length > 0 && string.Equals(_metadataKey, newExeKey, StringComparison.Ordinal))
                {
                    _coreUpdateAvailable = false;
                    _latestCoreVersion = "";
                    _updateCheckedKey = newExeKey;
                    _lastUpdateCheckUtc = DateTimeOffset.UtcNow;
                }
            }

            if (!IsApiReady)
            {
                return (false, "upgrade_unconfirmed", null);
            }

            var upgradedVersion = GetSnapshot().CoreVersion;
            AppendLogLine($"[host] Core upgraded successfully ({upgradedVersion}).", "");
            return (true, "upgraded", upgradedVersion);
        }
        finally
        {
            lock (_stateLock)
            {
                _isUpgrading = false;
                _expectSelfRestart = false;
                if (_process is null && _job is not null)
                {
                    jobToDispose = _job;
                    _job = null;
                    _status = CoreRuntimeStatus.Stopped;
                    _apiStatus = "stopped";
                    _coreVersion = "";
                    _runtimeEpoch++;
                }
            }

            jobToDispose?.Dispose();
            RaiseStateChanged();
            _operationGate.Release();
        }
    }

    private static async Task<Process?> WaitForRestartedCoreAsync(
        CoreProcessJob? job,
        string fullExePath,
        int previousPid,
        CancellationToken ct)
    {
        if (job is null) return null;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(SelfUpgradeRecoveryTimeout);

        while (!budget.IsCancellationRequested)
        {
            var found = job.FindRestartedCore(fullExePath, previousPid);
            if (found is not null) return found;

            try
            {
                await Task.Delay(SelfUpgradeRecoveryPollDelay, budget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return null;
    }

    private async Task<(bool Ok, string? ErrorCode, string? Detail)> StartCoreLockedAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsRunning)
        {
            return (true, null, null);
        }

        var settings = _settings.Current;
        var kind = settings.ActiveCoreKind;
        var profile = settings.GetProfile(kind);

        if (string.IsNullOrWhiteSpace(profile.ExePath) || !File.Exists(profile.ExePath))
        {
            return (false, "core_exe_missing", profile.ExePath);
        }

        if (string.IsNullOrWhiteSpace(profile.ConfigPath) || !File.Exists(profile.ConfigPath))
        {
            return (false, "core_config_missing", profile.ConfigPath);
        }

        var parsed = CoreConfigParser.ParseFile(kind, profile.ConfigPath);
        if (!string.IsNullOrEmpty(parsed.ErrorCode))
        {
            return (false, parsed.ErrorCode, profile.ConfigPath);
        }

        if (parsed.TunEnabled == true && !_isAdministrator())
        {
            return (false, "elevation_required", null);
        }

        var startInfo = CreateStartInfo(kind, profile.ExePath, profile.ConfigPath);
        Process? process = null;
        CoreProcessJob? job = null;

        try
        {
            lock (_stateLock)
            {
                _status = CoreRuntimeStatus.Starting;
                _apiStatus = "probing";
                _coreVersion = "";
            }

            RaiseStateChanged();

            job = new CoreProcessJob();
            process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null) AppendLogLine(e.Data, parsed.Secret);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null) AppendLogLine(e.Data, parsed.Secret);
            };

            var capturedProcess = process;
            process.Exited += (_, _) => OnProcessExited(capturedProcess);

            if (!process.Start())
            {
                throw new InvalidOperationException("Failed to start core process.");
            }

            try
            {
                job.Add(process);
            }
            catch (Exception ex)
            {
                HostLogger.Error("core", "Failed to bind core process to Win32 Job Object.", ex);
                TryKillProcess(process);
                throw;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            CancellationTokenSource probeCts;
            long epoch;
            lock (_stateLock)
            {
                _process = process;
                _job = job;
                _status = CoreRuntimeStatus.Running;
                _runtimeEpoch++;
                epoch = _runtimeEpoch;
                _probeCts?.Cancel();
                _probeCts?.Dispose();
                _probeCts = new CancellationTokenSource();
                probeCts = _probeCts;
            }

            HostLogger.Info("core", $"Started {AppSettings.WireCoreKind(kind)} (pid={process.Id}, epoch={epoch}).");
            AppendLogLine($"[host] Started {AppSettings.WireCoreKind(kind)} (PID {process.Id})", "");
            RaiseStateChanged();

            _ = ProbeApiAsync(process, kind, parsed.ApiUrl, parsed.Secret, parsed.TunEnabled == true, epoch, probeCts.Token);
            return (true, null, null);
        }
        catch (Exception ex)
        {
            job?.Dispose();
            if (process is not null)
            {
                TryKillProcess(process);
                process.Dispose();
            }

            lock (_stateLock)
            {
                _status = CoreRuntimeStatus.Stopped;
                _apiStatus = "stopped";
                _coreVersion = "";
            }

            HostLogger.Error("core", "Failed to start core.", ex);
            RaiseStateChanged();
            return (false, "core_start_failed", ex.Message);
        }
    }

    private Task StopCoreLockedAsync() => Task.Run(() =>
    {
        Process? process;
        CoreProcessJob? job;
        CancellationTokenSource? probeCts;

        lock (_stateLock)
        {
            _expectSelfRestart = false;
            process = _process;
            job = _job;
            probeCts = _probeCts;
            _process = null;
            _job = null;
            _probeCts = null;

            if (process is null)
            {
                _status = CoreRuntimeStatus.Stopped;
                _apiStatus = "stopped";
                _coreVersion = "";
                job?.Dispose();
                return;
            }

            _status = CoreRuntimeStatus.Stopping;
            _apiStatus = "stopped";
            _coreVersion = "";
        }

        RaiseStateChanged();

        try { probeCts?.Cancel(); }
        catch { }
        probeCts?.Dispose();

        TryKillProcess(process);
        try { process.WaitForExit((int)StopTimeout.TotalMilliseconds); }
        catch { }

        process.Dispose();
        job?.Dispose();

        lock (_stateLock)
        {
            _status = CoreRuntimeStatus.Stopped;
            _apiStatus = "stopped";
            _coreVersion = "";
            _runtimeEpoch++;
        }

        HostLogger.Info("core", "Stopped core process.");
        AppendLogLine("[host] Core stopped.", "");
        RaiseStateChanged();
    });

    private async Task ProbeApiAsync(
        Process process,
        CoreKind kind,
        string apiUrl,
        string secret,
        bool expectTunEnabled,
        long epoch,
        CancellationToken ct,
        bool triggerUpdateCheck = true)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(ApiProbeTotalTimeout);

        var versionEndpoint = $"{apiUrl.TrimEnd('/')}/version";
        while (!budget.IsCancellationRequested)
        {
            if (process.HasExited) return;

            try
            {
                using var req = CreateApiGetRequest(versionEndpoint, secret);

                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                attempt.CancelAfter(ApiProbeRequestTimeout);

                using var res = await _httpClient.SendAsync(req, attempt.Token).ConfigureAwait(false);
                if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    UpdateApiProbeResult(epoch, "unauthorized", "");
                    return;
                }

                if (res.IsSuccessStatusCode)
                {
                    var text = await res.Content.ReadAsStringAsync(attempt.Token).ConfigureAwait(false);
                    var version = ParseVersionField(text);

                    if (kind == CoreKind.Mihomo && expectTunEnabled)
                    {
                        var tunReady = await WaitForTunReadyAsync(
                            _httpClient,
                            apiUrl,
                            secret,
                            () => process.HasExited,
                            TunReadyGraceTimeout,
                            TunReadyPollDelay,
                            ct).ConfigureAwait(false);
                        if (ct.IsCancellationRequested || process.HasExited) return;
                        if (!tunReady)
                        {
                            HostLogger.Diagnostic("core", $"Mihomo TUN readiness wait timed out after {(int)TunReadyGraceTimeout.TotalMilliseconds}ms; proceeding as ready (epoch={epoch}).");
                        }
                    }

                    UpdateApiProbeResult(epoch, "ready", version);
                    HostLogger.Info("core", $"Core API ready (epoch={epoch}, version={version}).");
                    if (triggerUpdateCheck)
                    {
                        ScheduleCoreUpdateCheck();
                    }
                    return;
                }
            }
            catch (HttpRequestException) { }
            catch (JsonException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && !budget.IsCancellationRequested) { }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await Task.Delay(ApiProbeRetryDelay, budget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        if (!ct.IsCancellationRequested && !process.HasExited)
        {
            UpdateApiProbeResult(epoch, "unreachable", "");
            HostLogger.Warn("core", $"Core API probe timed out (epoch={epoch}, url={apiUrl}).");
        }
    }

    internal static async Task<bool> WaitForTunReadyAsync(
        HttpClient httpClient,
        string apiUrl,
        string secret,
        Func<bool> isProcessExited,
        TimeSpan graceTimeout,
        TimeSpan pollDelay,
        CancellationToken ct)
    {
        var configsEndpoint = $"{apiUrl.TrimEnd('/')}/configs";
        using var grace = CancellationTokenSource.CreateLinkedTokenSource(ct);
        grace.CancelAfter(graceTimeout);

        while (!grace.IsCancellationRequested)
        {
            if (isProcessExited()) return false;

            try
            {
                using var req = CreateApiGetRequest(configsEndpoint, secret);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(grace.Token);
                attempt.CancelAfter(ApiProbeRequestTimeout);

                using var res = await httpClient.SendAsync(req, attempt.Token).ConfigureAwait(false);
                if (res.IsSuccessStatusCode)
                {
                    var text = await res.Content.ReadAsStringAsync(attempt.Token).ConfigureAwait(false);
                    if (ParseTunEnabledField(text) == true)
                    {
                        return true;
                    }
                }
            }
            catch (HttpRequestException) { }
            catch (JsonException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && !grace.IsCancellationRequested) { }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await Task.Delay(pollDelay, grace.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return false;
    }

    private static HttpRequestMessage CreateApiGetRequest(string endpoint, string secret)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        if (!string.IsNullOrEmpty(secret)
            && AuthenticationHeaderValue.TryParse("Bearer " + secret, out var auth))
        {
            req.Headers.Authorization = auth;
        }

        return req;
    }

    internal static bool? ParseTunEnabledField(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("tun", out var tunProp)
                && tunProp.ValueKind == JsonValueKind.Object
                && tunProp.TryGetProperty("enable", out var enableProp)
                && enableProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return enableProp.GetBoolean();
            }
        }
        catch (JsonException) { }

        return null;
    }

    private void UpdateApiProbeResult(long epoch, string apiStatus, string version)
    {
        var changed = false;
        lock (_stateLock)
        {
            if (_runtimeEpoch == epoch && _process is { HasExited: false })
            {
                _apiStatus = apiStatus;
                _coreVersion = version;
                changed = true;
            }
        }

        if (changed) RaiseStateChanged();
    }

    private static string ParseVersionField(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("version", out var prop)
                && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString() ?? "";
            }
        }
        catch (JsonException) { }

        return "";
    }

    private void OnProcessExited(Process exitedProcess)
    {
        var exitCode = 0;
        try { exitCode = exitedProcess.ExitCode; }
        catch { }

        CoreProcessJob? jobToDispose = null;
        CancellationTokenSource? probeToDispose = null;
        var wasTracked = false;
        var expectingSelfRestart = false;

        lock (_stateLock)
        {
            if (ReferenceEquals(_process, exitedProcess))
            {
                wasTracked = true;
                _process = null;
                probeToDispose = _probeCts;
                _probeCts = null;

                if (_expectSelfRestart)
                {
                    // Keep _job alive so the newly spawned mihomo process is not killed.
                    expectingSelfRestart = true;
                    _status = CoreRuntimeStatus.Starting;
                    _apiStatus = "probing";
                    _coreVersion = "";
                }
                else
                {
                    jobToDispose = _job;
                    _job = null;
                    _status = CoreRuntimeStatus.Stopped;
                    _apiStatus = "stopped";
                    _coreVersion = "";
                    _runtimeEpoch++;
                }
            }
        }

        if (!wasTracked) return;

        try { probeToDispose?.Cancel(); }
        catch { }
        probeToDispose?.Dispose();
        exitedProcess.Dispose();

        if (expectingSelfRestart)
        {
            HostLogger.Info("upgrade", $"Previous mihomo process exited during self-upgrade (exitCode={exitCode}); keeping Job Object alive.");
            RaiseStateChanged();
            return;
        }

        jobToDispose?.Dispose();
        HostLogger.Warn("core", $"Core process exited unexpectedly (exitCode={exitCode}).");
        AppendLogLine($"[host] Core exited (code {exitCode}).", "");
        RaiseStateChanged();
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        RaiseStateChanged();
        ScheduleMetadataRefresh();
    }

    private async Task RunMetadataRefreshLoopAsync()
    {
        try
        {
            while (!_lifetimeCts.IsCancellationRequested)
            {
                var settings = _settings.Current;
                var kind = settings.ActiveCoreKind;
                var profile = settings.GetProfile(kind);
                var key = ComputeExeMetadataKey(kind, profile.ExePath);

                bool alreadyFresh;
                lock (_stateLock)
                {
                    alreadyFresh = key.Length == 0
                        ? _metadataKey.Length == 0
                        : string.Equals(_metadataKey, key, StringComparison.Ordinal);
                }

                if (!alreadyFresh)
                {
                    await EnsureMetadataFreshAsync(kind, profile.ExePath, force: false, _lifetimeCts.Token).ConfigureAwait(false);
                }

                var after = _settings.Current;
                var afterKind = after.ActiveCoreKind;
                var afterKey = ComputeExeMetadataKey(afterKind, after.GetProfile(afterKind).ExePath);
                lock (_stateLock)
                {
                    if (string.Equals(afterKey, key, StringComparison.Ordinal) || _disposed)
                    {
                        _metadataRefreshInFlight = false;
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("upgrade", $"Core metadata refresh failed: {ex.Message}");
        }
        finally
        {
            lock (_stateLock)
            {
                _metadataRefreshInFlight = false;
            }
        }
    }

    private async Task<(string Key, string RawVersion, CoreUpdateSource Source)> EnsureMetadataFreshAsync(
        CoreKind kind,
        string exePath,
        bool force,
        CancellationToken ct)
    {
        var key = ComputeExeMetadataKey(kind, exePath);
        if (key.Length == 0)
        {
            var cleared = false;
            lock (_stateLock)
            {
                if (_metadataKey.Length > 0 || _coreUpdateMode != CoreUpdateMode.Unknown || _coreUpdateAvailable || _metadataBuildInfo.Length > 0)
                {
                    _metadataKey = "";
                    _metadataRawVersion = "";
                    _metadataDisplayVersion = "";
                    _metadataBuildInfo = "";
                    _coreUpdateMode = CoreUpdateMode.Unknown;
                    _coreReleaseUrl = "";
                    _coreUpdateAvailable = false;
                    _latestCoreVersion = "";
                    _updateCheckedKey = "";
                    _lastUpdateCheckUtc = null;
                    cleared = true;
                }
            }

            if (cleared) RaiseStateChanged();
            return ("", "", CoreUpdateSource.Unknown);
        }

        if (!force)
        {
            lock (_stateLock)
            {
                if (string.Equals(_metadataKey, key, StringComparison.Ordinal))
                {
                    return (key, _metadataRawVersion, new CoreUpdateSource(_coreUpdateMode, _coreReleaseUrl));
                }
            }
        }

        var raw = "";
        try
        {
            raw = await _readCoreVersion(exePath, kind, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("upgrade", $"Failed to read core version from '{exePath}': {ex.Message}");
        }

        var source = CoreUpdateSource.Resolve(raw, kind);
        var display = CoreUpdateSource.DisplayVersion(raw, kind);
        var buildInfo = CoreUpdateSource.ExtractBuildInfo(raw, exePath);

        var changed = false;
        lock (_stateLock)
        {
            if (ComputeExeMetadataKey(kind, exePath) == key && !_disposed)
            {
                changed = !string.Equals(_metadataKey, key, StringComparison.Ordinal)
                    || !string.Equals(_metadataDisplayVersion, display, StringComparison.Ordinal)
                    || !string.Equals(_metadataBuildInfo, buildInfo, StringComparison.Ordinal)
                    || !string.Equals(_coreUpdateMode, source.Mode, StringComparison.Ordinal)
                    || !string.Equals(_coreReleaseUrl, source.ReleaseUrl, StringComparison.Ordinal);

                var keyChanged = !string.Equals(_metadataKey, key, StringComparison.Ordinal);
                _metadataKey = key;
                _metadataRawVersion = raw;
                _metadataDisplayVersion = display;
                _metadataBuildInfo = buildInfo;
                _coreUpdateMode = source.Mode;
                _coreReleaseUrl = source.ReleaseUrl;
                if (keyChanged && !string.Equals(_updateCheckedKey, key, StringComparison.Ordinal))
                {
                    _coreUpdateAvailable = false;
                    _latestCoreVersion = "";
                }
            }
        }

        if (changed) RaiseStateChanged();
        return (key, raw, source);
    }

    private void ScheduleCoreUpdateCheck()
    {
        _ = CheckCoreUpdateAsync(manual: false);
    }

    public async Task<(bool Ok, string? ErrorCode, string? Detail)> CheckCoreUpdateAsync(
        bool manual,
        CancellationToken ct = default)
    {
        var entered = false;
        lock (_stateLock)
        {
            if (_disposed)
            {
                return (false, "closing", null);
            }

            if (_updateCheckInFlight)
            {
                return manual ? (false, "busy", null) : (true, "update_check_skipped", null);
            }

            _updateCheckInFlight = true;
            entered = true;
        }

        if (manual)
        {
            RaiseStateChanged();
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
            var token = linked.Token;

            var settings = _settings.Current;
            var kind = settings.ActiveCoreKind;
            var profile = settings.GetProfile(kind);

            var (key, raw, source) = await EnsureMetadataFreshAsync(kind, profile.ExePath, force: manual, token).ConfigureAwait(false);
            if (key.Length == 0)
            {
                return manual ? (false, "core_exe_missing", profile.ExePath) : (true, "update_check_skipped", null);
            }

            if (source.Mode == CoreUpdateMode.Unknown || string.IsNullOrEmpty(source.ReleaseUrl))
            {
                return manual ? (false, "upgrade_unknown_source", null) : (true, "update_check_skipped", null);
            }

            if (!manual)
            {
                lock (_stateLock)
                {
                    var withinCooldown = string.Equals(_updateCheckedKey, key, StringComparison.Ordinal)
                        && _lastUpdateCheckUtc is { } lastCheck
                        && DateTimeOffset.UtcNow - lastCheck < AutoUpdateCheckCooldown;
                    if (withinCooldown)
                    {
                        return (true, "update_check_skipped", null);
                    }
                }
            }

            var result = await CoreUpdateChecker.CheckReleaseAsync(_releaseHttpClient, raw, kind, token).ConfigureAwait(false);
            lock (_stateLock)
            {
                if (string.Equals(_metadataKey, key, StringComparison.Ordinal) && !_disposed)
                {
                    _coreUpdateAvailable = result.UpdateAvailable;
                    _latestCoreVersion = result.LatestVersion;
                    _updateCheckedKey = key;
                    _lastUpdateCheckUtc = DateTimeOffset.UtcNow;
                }
            }

            HostLogger.Info("upgrade", $"Core update check completed (manual={manual}, current={result.CurrentVersion}, latest={result.LatestVersion}, available={result.UpdateAvailable}).");
            return result.UpdateAvailable
                ? (true, "update_available", result.LatestVersion)
                : (true, "upgrade_already_latest", result.CurrentVersion);
        }
        catch (OperationCanceledException)
        {
            return manual ? (false, "update_check_failed", "Cancelled") : (true, "update_check_skipped", null);
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("upgrade", $"Core update check failed (manual={manual}): {ex.Message}");
            return manual ? (false, "update_check_failed", ex.Message) : (true, "update_check_skipped", null);
        }
        finally
        {
            if (entered)
            {
                lock (_stateLock)
                {
                    _updateCheckInFlight = false;
                }

                RaiseStateChanged();
            }
        }
    }

    private static string ComputeExeMetadataKey(CoreKind kind, string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return "";
        try
        {
            var file = new FileInfo(exePath);
            return file.Exists ? $"{kind}|{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : "";
        }
        catch
        {
            return "";
        }
    }

    private void IncrementEpoch()
    {
        lock (_stateLock)
        {
            _runtimeEpoch++;
        }
    }

    private void AppendLogLine(string rawLine, string secret)
    {
        var sanitized = string.IsNullOrEmpty(secret)
            ? rawLine
            : rawLine.Replace(secret, "***", StringComparison.Ordinal);

        if (sanitized.Length > MaxLogLineLength)
        {
            sanitized = string.Concat(sanitized.AsSpan(0, MaxLogLineLength), "...");
        }

        var line = sanitized + "\n";
        lock (_logLock)
        {
            if (_logBuffer.Count >= MaxLogLines) _logBuffer.Dequeue();
            _logBuffer.Enqueue(line);
        }

        LogAppended?.Invoke(this, line);
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    internal static ProcessStartInfo CreateStartInfo(CoreKind kind, string exePath, string configPath)
    {
        var configDir = Path.GetDirectoryName(configPath) ?? AppContext.BaseDirectory;
        var startInfo = new ProcessStartInfo(exePath)
        {
            WorkingDirectory = configDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        string[] arguments = kind == CoreKind.SingBox
            ? ["run", "-D", configDir, "-c", configPath]
            : ["-d", configDir, "-f", configPath];

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        return startInfo;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settings.Changed -= OnSettingsChanged;

        try { _lifetimeCts.Cancel(); }
        catch { }

        try { StopCoreLockedAsync().Wait(TimeSpan.FromSeconds(4)); }
        catch { }

        _lifetimeCts.Dispose();
        _releaseHttpClient.Dispose();
        _httpClient.Dispose();
        _operationGate.Dispose();
    }
}
