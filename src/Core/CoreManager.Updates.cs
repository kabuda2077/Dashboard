using System.Diagnostics;
using Dashboard.Diagnostics;

namespace Dashboard.Core;

internal sealed partial class CoreManager
{
    public void ScheduleMetadataRefresh()
    {
        lock (_stateLock)
        {
            if (_disposed || _metadataRefreshInFlight) return;
            _metadataRefreshInFlight = true;
        }

        _ = Task.Run(RunMetadataRefreshLoopAsync);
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
                upgradeResult = await _invokeMihomoUpgrade(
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
            var restarted = await _waitForRestartedCore(job, fullExePath, previousPid, token).ConfigureAwait(false);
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

    public void ScheduleAppUpdateCheck()
    {
        _ = CheckAppUpdateAsync(manual: false);
    }

    public async Task<(bool Ok, string? ErrorCode, string? Detail)> CheckAppUpdateAsync(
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

            if (_appUpdateCheckInFlight)
            {
                return manual ? (false, "busy", null) : (true, "update_check_skipped", null);
            }

            if (!manual
                && _lastAppUpdateCheckUtc is { } lastCheck
                && DateTimeOffset.UtcNow - lastCheck < AutoUpdateCheckCooldown)
            {
                return (true, "update_check_skipped", null);
            }

            _appUpdateCheckInFlight = true;
            entered = true;
        }

        if (manual)
        {
            RaiseStateChanged();
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
            var result = await CoreUpdateChecker.CheckAppReleaseAsync(
                _releaseHttpClient,
                _appVersionOverride,
                linked.Token).ConfigureAwait(false);

            lock (_stateLock)
            {
                if (!_disposed)
                {
                    _appUpdateAvailable = result.UpdateAvailable;
                    _latestAppVersion = result.UpdateAvailable ? result.LatestVersion : "";
                    _appReleaseUrl = result.ReleaseUrl;
                    _lastAppUpdateCheckUtc = DateTimeOffset.UtcNow;
                }
            }

            HostLogger.Info(
                "upgrade",
                $"App update check completed (manual={manual}, current={result.CurrentVersion}, latest={result.LatestVersion}, available={result.UpdateAvailable}).");
            return result.UpdateAvailable
                ? (true, "update_available", result.LatestVersion)
                : (true, "app_already_latest", result.CurrentVersion);
        }
        catch (OperationCanceledException)
        {
            return manual ? (false, "update_check_failed", "Cancelled") : (true, "update_check_skipped", null);
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("upgrade", $"App update check failed (manual={manual}): {ex.Message}");
            return manual ? (false, "update_check_failed", ex.Message) : (true, "update_check_skipped", null);
        }
        finally
        {
            if (entered)
            {
                lock (_stateLock)
                {
                    _appUpdateCheckInFlight = false;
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
}
