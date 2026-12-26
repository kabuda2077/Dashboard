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
    bool CoreUpgrading,
    bool AppUpdateAvailable,
    bool AppUpdateChecking,
    string LatestAppVersion,
    string AppReleaseUrl);

internal sealed partial class CoreManager : IDisposable
{
    private const int MaxLogLines = 500;
    private const int MaxLogLineLength = 8192;
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CoreStopReleaseDelay = TimeSpan.FromMilliseconds(500);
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
    private readonly Func<HttpClient, string, string, CancellationToken, Task<MihomoUpgradeResult>> _invokeMihomoUpgrade;
    private readonly Func<CoreProcessJob?, string, int, CancellationToken, Task<Process?>> _waitForRestartedCore;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly Lock _stateLock = new();
    private readonly Lock _logLock = new();
    private readonly Queue<string> _logBuffer = new(MaxLogLines);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly HttpClient _httpClient;
    private readonly HttpClient _releaseHttpClient;
    private readonly string? _appVersionOverride;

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
    private bool _appUpdateAvailable;
    private bool _appUpdateCheckInFlight;
    private string _latestAppVersion = "";
    private string _appReleaseUrl = CoreUpdateChecker.DashboardReleasesUrl;
    private DateTimeOffset? _lastAppUpdateCheckUtc;
    private bool _disposed;

    public CoreManager(
        SettingsStore settings,
        Func<bool>? isAdministrator = null,
        Func<string, CoreKind, CancellationToken, Task<string>>? readCoreVersion = null,
        HttpMessageHandler? apiHttpHandler = null,
        Func<HttpClient, string, string, CancellationToken, Task<MihomoUpgradeResult>>? invokeMihomoUpgrade = null,
        Func<CoreProcessJob?, string, int, CancellationToken, Task<Process?>>? waitForRestartedCore = null,
        HttpMessageHandler? releaseHttpHandler = null,
        string? appVersionOverride = null)
    {
        _settings = settings;
        _isAdministrator = isAdministrator ?? Shell.ElevationHandoff.IsRunningAsAdministrator;
        _readCoreVersion = readCoreVersion ?? CoreVersionReader.ReadAsync;
        _invokeMihomoUpgrade = invokeMihomoUpgrade ?? MihomoUpgradeClient.UpgradeAsync;
        _waitForRestartedCore = waitForRestartedCore ?? WaitForRestartedCoreAsync;
        _appVersionOverride = appVersionOverride;
        _releaseHttpClient = CoreUpdateChecker.CreateReleaseHttpClient(releaseHttpHandler);
        _httpClient = new HttpClient(apiHttpHandler ?? new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _settings.Changed += OnSettingsChanged;
    }

    internal void AttachRunningProcessForTest(
        Process process,
        CoreProcessJob job,
        string coreVersion,
        bool markUpdateAvailable = false)
    {
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => OnProcessExited(process);

        lock (_stateLock)
        {
            _process = process;
            _job = job;
            _status = CoreRuntimeStatus.Running;
            _apiStatus = "ready";
            _coreVersion = coreVersion;
            _runtimeEpoch++;
            if (markUpdateAvailable)
            {
                _coreUpdateAvailable = true;
                _latestCoreVersion = "v9.9.9";
            }
        }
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
                _isUpgrading,
                _appUpdateAvailable,
                _appUpdateCheckInFlight,
                _latestAppVersion,
                _appReleaseUrl);
        }

        if (needsMetadataRefresh)
        {
            ScheduleMetadataRefresh();
        }

        return snapshot;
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
            var (ready, errorCode, detail, _) = PreflightStart(_settings.Current, _settings.Current.ActiveCoreKind);
            if (!ready)
            {
                return (false, errorCode, detail);
            }

            var wasRunning = IsRunning;
            if (wasRunning)
            {
                await StopCoreLockedAsync().ConfigureAwait(false);
                await DelayAfterCoreStopAsync(ct).ConfigureAwait(false);
            }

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
                var (ready, errorCode, detail, _) = PreflightStart(_settings.Current, target);
                if (!ready)
                {
                    return (false, errorCode, detail);
                }

                await StopCoreLockedAsync().ConfigureAwait(false);
            }

            _settings.Update(s => s with { ActiveCore = AppSettings.WireCoreKind(target) });
            IncrementEpoch();
            RaiseStateChanged();

            if (!wasRunning)
            {
                return (true, null, null);
            }

            await DelayAfterCoreStopAsync(ct).ConfigureAwait(false);
            return await StartCoreLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task DelayAfterCoreStopAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
        await Task.Delay(CoreStopReleaseDelay, linked.Token).ConfigureAwait(false);
    }

    private (bool Ok, string? ErrorCode, string? Detail, ParsedCoreConfig? Parsed) PreflightStart(
        AppSettings settings,
        CoreKind kind)
    {
        var (valid, errorCode, detail, parsed) = ValidateProfileForStart(settings, kind);
        if (!valid || parsed is null)
        {
            return (false, errorCode, detail, null);
        }

        if (parsed.TunEnabled == true && !_isAdministrator())
        {
            return (false, "elevation_required", null, parsed);
        }

        return (true, null, null, parsed);
    }

    private static (bool Ok, string? ErrorCode, string? Detail, ParsedCoreConfig? Parsed) ValidateProfileForStart(
        AppSettings settings,
        CoreKind kind)
    {
        var profile = settings.GetProfile(kind);

        if (string.IsNullOrWhiteSpace(profile.ExePath) || !File.Exists(profile.ExePath))
        {
            return (false, "core_exe_missing", profile.ExePath, null);
        }

        if (string.IsNullOrWhiteSpace(profile.ConfigPath) || !File.Exists(profile.ConfigPath))
        {
            return (false, "core_config_missing", profile.ConfigPath, null);
        }

        var parsed = CoreConfigParser.ParseFile(kind, profile.ConfigPath);
        if (!string.IsNullOrEmpty(parsed.ErrorCode))
        {
            return (false, parsed.ErrorCode, profile.ConfigPath, null);
        }

        return (true, null, null, parsed);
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

        var (ready, errorCode, detail, parsed) = PreflightStart(settings, kind);
        if (!ready || parsed is null)
        {
            return (false, errorCode, detail);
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
        var exited = false;
        try { exited = process.WaitForExit((int)StopTimeout.TotalMilliseconds); }
        catch { }

        if (!exited)
        {
            HostLogger.Warn("core", $"Core process did not exit within {(int)StopTimeout.TotalMilliseconds}ms; closing Job Object.");
        }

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
