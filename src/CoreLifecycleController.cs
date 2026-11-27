namespace Dashboard;

// All core mutations enter here. Window dialogs and desktop options never hold this gate.
internal sealed class CoreLifecycleController : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly CoreProcessManager _core;
    private readonly CoreOperationGate _gate = new();
    private readonly ShutdownTaskTracker _tasks = new();
    private readonly object _sync = new();
    private readonly Func<bool> _isAdministrator;
    private readonly Func<string, CoreKind, CancellationToken, Task<string>> _readCoreVersion;
    private CancellationTokenSource? _probe;
    private CoreLaunchSpec? _running;
    private RoutingProbeInbound? _routingInbound;
    private CoreProfile? _connection;
    private int? _observedPid;
    private long _epoch;
    private readonly double _diagnosticsSessionStartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private NetworkDiagnosticsSnapshot? _networkDiagnostics;
    private string _apiStatus = "idle";
    private string _apiVersion = "";
    private bool _apiIsManaged;
    private string _operation = "idle";
    private bool _closing;
    private Task<bool>? _shutdownTask;
    private Task? _shutdownStop;

    public event EventHandler? Changed;
    public long Epoch { get { lock (_sync) return _epoch; } }
    public string ApiVersion { get { lock (_sync) return _apiVersion; } }
    public string ApiStatus { get { lock (_sync) return _apiStatus; } }
    public bool ApiIsManaged { get { lock (_sync) return _apiIsManaged; } }
    public string Operation { get { lock (_sync) return _operation; } }
    public CoreLaunchSpec? Running { get { lock (_sync) return _running; } }
    public bool IsUpgradeInProgress => Operation == "upgradeCore";
    public bool IsSwitchInProgress => Operation == "switchCore";
    public bool IsBusy => Operation != "idle";
    internal (TimeSpan RequestTimeout, TimeSpan TotalTimeout, TimeSpan RetryDelay) ProbeTiming { get; set; }
        = (TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500));
    public CoreProfile Connection { get { lock (_sync) return _core.IsRunning ? _connection ?? _settings.Current.ActiveProfile : _settings.Current.ActiveProfile; } }
    public CoreKind Kind => _core.IsRunning && Running is { } running ? running.Kind : _settings.Current.ActiveCoreKind;
    public bool RequiresRestart => _core.IsRunning && Running is { } running
        && !running.SameProcessTarget(new CoreLaunchSpec(running.Kind, _settings.Current.Profile(running.Kind)));

    public CoreLifecycleController(SettingsStore settings, CoreProcessManager core, Func<bool>? isAdministrator = null,
        Func<string, CoreKind, CancellationToken, Task<string>>? readCoreVersion = null)
    {
        _settings = settings;
        _core = core;
        _readCoreVersion = readCoreVersion ?? CoreVersionReader.ReadAsync;
        _isAdministrator = isAdministrator ?? DashboardHost.IsRunningAsAdministrator;
        _core.StatusChanged += OnProcessChanged;
    }

    internal CommandResult? CaptureRoutingSession(CoreKind kind, long epoch, out RoutingProbeSession? session)
    {
        lock (_sync)
        {
            session = null;
            if (_closing) return CommandResult.Rejected("closing");
            if (epoch != _epoch) return CommandResult.Rejected("staleRuntime");
            if (_operation != "idle") return CommandResult.Rejected("busy");
            if (_running is not { } running || _core.ProcessId is not { } pid || !_core.IsRunning || _apiStatus != "ready")
                return CommandResult.Rejected("apiNotReady");
            if (running.Kind != kind) return CommandResult.Rejected("wrongCore");
            session = new(kind, _connection ?? running.Profile, running.Profile, epoch, pid, _routingInbound);
            return null;
        }
    }

    internal CommandResult NetworkDiagnostics(HostRequest request)
    {
        // Short memory operations share the lifecycle lock, never the core write gate.
        // Epoch changes and cache reads/writes therefore have one ordering.
        lock (_sync)
        {
            if (request.CoreType is not { } kind || request.ExpectedRuntimeEpoch is not { } epoch)
                return CommandResult.Rejected("invalidInput");
            var rejected = CaptureRoutingSession(kind, epoch, out _);
            if (rejected is not null) return rejected;
            if (request.Type == "setNetworkDiagnostics")
            {
                if (!NetworkDiagnosticsSnapshots.IsValid(request.NetworkDiagnostics, _diagnosticsSessionStartedAt))
                    return CommandResult.Rejected("invalidInput");
                _networkDiagnostics = NetworkDiagnosticsSnapshots.Clone(request.NetworkDiagnostics!);
                return CommandResult.Completed("networkDiagnosticsSaved");
            }
            return new("completed", "networkDiagnosticsLoaded", NetworkDiagnostics:
                _networkDiagnostics is null ? null : NetworkDiagnosticsSnapshots.Clone(_networkDiagnostics));
        }
    }

    internal void ClearNetworkDiagnostics()
    {
        lock (_sync) _networkDiagnostics = null;
    }

    public Task<CommandResult> ExecuteAsync(HostRequest request)
    {
        if (_closing) return Task.FromResult(CommandResult.Rejected("closing"));
        var lease = _gate.TryEnter();
        if (lease is null) return Task.FromResult(CommandResult.Rejected("busy"));
        lock (_sync) _operation = request.Type;
        Publish();
        return RunAcceptedAsync(request, lease);
    }

    private async Task<CommandResult> RunAcceptedAsync(HostRequest request, IDisposable lease)
    {
        var result = CommandResult.Rejected("closing");
        try
        {
            await _tasks.Run(token => Task.Run(async () => result = await ExecuteOwnedAsync(request, token), token)).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) { return new CommandResult("cancelled", "cancelled"); }
        catch (Exception error)
        {
            HostOperationLogger.Error("core", "Core command failed.", error);
            return CommandResult.Failed("operationFailed", error.Message);
        }
        finally
        {
            lock (_sync) _operation = "idle";
            lease.Dispose();
            Publish();
        }
    }

    private async Task<CommandResult> ExecuteOwnedAsync(HostRequest request, CancellationToken token)
    {
        var kind = request.CoreType ?? _settings.Current.ActiveCoreKind;
        var saved = false;
        try
        {
            if (request.Type == "start" && _core.IsRunning) return CommandResult.Rejected("alreadyRunning");
            if (request.Type is "restart" or "upgradeCore" && _core.IsRunning && Kind != kind)
                return CommandResult.Rejected("wrongCore");
            if (request.Type == "upgradeCore")
            {
                if (request.Draft is not null) return CommandResult.Rejected("invalidInput");
                if (request.ExpectedRevision is { } revision && revision != _settings.Current.Profile(kind).Revision)
                    return CommandResult.Rejected("staleRevision");
                if (request.ExpectedRuntimeEpoch is { } epoch && epoch != Epoch)
                    return CommandResult.Rejected("staleRuntime");
            }
            if (request.Type == "completeSetup")
            {
                if (!_core.IsRunning || ApiStatus != "ready") return CommandResult.Rejected("apiNotReady");
                await _settings.CompleteSetupAsync(token).ConfigureAwait(false);
                return CommandResult.Completed("setupCompleted", saved: true);
            }
            if (request.Draft is not null)
            {
                var before = _settings.Current.Profile(kind);
                await _settings.UpdateProfileAsync(kind, request.ExpectedRevision ?? -1, request.Draft, token).ConfigureAwait(false);
                saved = true;
                var current = _settings.Current.Profile(kind);
                if (_core.IsRunning && Kind == kind && (before.ApiUrl != current.ApiUrl || before.Secret != current.Secret
                    || before.SecretDecryptionFailed != current.SecretDecryptionFailed))
                    _ = Connect(current);
            }
            switch (request.Type)
            {
                case "saveProfile":
                    if (!saved) return CommandResult.Rejected("missingDraft");
                    return CommandResult.Completed("profileSaved", saved: true);
                case "stop":
                    CancelProbe();
                    await _core.StopAsync().ConfigureAwait(false);
                    return CommandResult.Completed("stopped");
                case "start":
                case "restart":
                    ValidateLaunch(new CoreLaunchSpec(kind, _settings.Current.Profile(kind)));
                    if (request.Type == "restart")
                    {
                        CancelProbe();
                        await _core.StopAsync().ConfigureAwait(false);
                    }
                    if (_settings.Current.ActiveCoreKind != kind)
                        await _settings.SetActiveCoreAsync(kind, token).ConfigureAwait(false);
                    return await StartAsync(new CoreLaunchSpec(kind, _settings.Current.Profile(kind)), saved, token).ConfigureAwait(false);
                case "switchCore":
                    return await SwitchAsync(kind, saved, token).ConfigureAwait(false);
                case "upgradeCore":
                    return await UpgradeAsync(kind, saved, token).ConfigureAwait(false);
                default:
                    return CommandResult.Rejected("unknownCommand");
            }
        }
        catch (HttpRequestException error) when (error.InnerException is CoreApiOwnershipException) { return CommandResult.Rejected("apiNotManaged"); }
        catch (SettingsConflictException) { return CommandResult.Rejected("staleRevision"); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new("cancelled", "cancelled", Saved: saved); }
        catch (Exception error)
        {
            HostOperationLogger.Error("core", $"Core operation {request.Type} failed.", error);
            return CommandResult.Failed(error is ArgumentException ? "invalidInput" : "operationFailed",
                error is MihomoApiUpgradeException upgradeError ? upgradeError.UserMessage : error.Message, saved);
        }
    }

    private async Task<CommandResult> StartAsync(CoreLaunchSpec spec, bool saved, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_closing) return CommandResult.Rejected("closing");
        if (!_isAdministrator()) return new("elevationRequired", "elevationRequired", Saved: saved);
        if (spec.Profile.SecretDecryptionFailed) return CommandResult.Rejected("credentialRecoveryRequired");
        RoutingProbeInbound? inbound = null;
        if (spec.Kind == CoreKind.SingBox)
        {
            // Read only at launch and retain no credential-bearing raw JSON.
            // Unsupported/oversized/non-JSON configs must not prevent core launch.
            try
            {
                var file = new FileInfo(spec.Profile.ConfigPath);
                if (file.Length <= 4 * 1024 * 1024)
                    inbound = RoutingProbe.CaptureSingBoxInbound(await File.ReadAllTextAsync(spec.Profile.ConfigPath, token).ConfigureAwait(false));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
        }
        lock (_sync) { _running = spec; _connection = spec.Profile; _routingInbound = inbound; }
        await _core.StartAsync(spec, token).ConfigureAwait(false);
        if (!_core.IsRunning) return CommandResult.Failed("processStartFailed", saved: saved);
        _ = Connect(spec.Profile);
        return CommandResult.Completed("processStarted", saved);
    }

    private static void ValidateLaunch(CoreLaunchSpec spec)
    {
        if (!File.Exists(spec.Profile.ExePath)) throw new FileNotFoundException("找不到内核文件。", spec.Profile.ExePath);
        if (!File.Exists(spec.Profile.ConfigPath)) throw new FileNotFoundException("找不到核心配置文件。", spec.Profile.ConfigPath);
        if (spec.Profile.SecretDecryptionFailed) throw new InvalidOperationException("请先明确替换无法解密的 Secret。");
    }

    private async Task<CommandResult> SwitchAsync(CoreKind kind, bool saved, CancellationToken token)
    {
        var target = new CoreLaunchSpec(kind, _settings.Current.Profile(kind));
        ValidateLaunch(target);
        var previousKind = Kind;
        var previous = _core.IsRunning ? Running : null;
        CancelProbe();
        // A failed stop leaves the existing active selection/owned Process unchanged.
        await _core.StopAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        try
        {
            await _settings.SetActiveCoreAsync(kind, token).ConfigureAwait(false);
            var result = await StartAsync(new(kind, _settings.Current.Profile(kind)), saved, token).ConfigureAwait(false);
            if (result.Status is "failed" or "rejected") await RecoverAsync(previousKind, previous, token).ConfigureAwait(false);
            return result;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            await RecoverAsync(previousKind, previous, token).ConfigureAwait(false);
            throw;
        }
    }

    private async Task RecoverAsync(CoreKind kind, CoreLaunchSpec? previous, CancellationToken token)
    {
        if (_closing || token.IsCancellationRequested) return;
        try
        {
            if (_core.IsRunning) await _core.StopAsync().ConfigureAwait(false);
            await _settings.SetActiveCoreAsync(kind, token).ConfigureAwait(false);
            if (previous is not null)
            {
                var connection = _settings.Current.Profile(kind);
                var recovery = previous with
                {
                    Profile = previous.Profile with
                    {
                        ApiUrl = connection.ApiUrl,
                        Secret = connection.Secret,
                        SecretDecryptionFailed = connection.SecretDecryptionFailed
                    }
                };
                await StartAsync(recovery, saved: false, token).ConfigureAwait(false);
            }
        }
        catch (Exception error) { HostOperationLogger.Error("core", "One-shot recovery failed; no further restart attempted.", error); }
    }

    private async Task<CommandResult> UpgradeAsync(CoreKind kind, bool saved, CancellationToken token)
    {
        if (_core.IsRunning && RequiresRestart) return CommandResult.Rejected("restartRequired");
        var profile = _settings.Current.Profile(kind);
        if (profile.SecretDecryptionFailed) return CommandResult.Rejected("credentialRecoveryRequired");
        string raw;
        try { raw = await _readCoreVersion(profile.ExePath, kind, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            HostOperationLogger.Error("version", "Unable to identify core update source.", error);
            return CommandResult.Rejected("unknownCoreSource");
        }
        var source = CoreUpdateSource.Resolve(raw, kind);
        if (source.Mode != "automatic")
            return CommandResult.Rejected(source.Mode == "manual" ? "manualCoreUpdate" : "unknownCoreSource");
        if (!_core.IsRunning || ApiStatus != "ready") return CommandResult.Rejected("apiNotReady");
        if (!ApiIsManaged) return CommandResult.Rejected("apiNotManaged");
        var previousPid = _core.BeginSelfUpgrade();
        try
        {
            var result = await MihomoApiUpdater.UpgradeAsync(profile.ApiUrl, profile.Secret, previousPid, token,
                owner => _core.OwnsProcess(owner, previousPid)).ConfigureAwait(false);
            if (result.IsAlreadyLatest) return CommandResult.Completed("alreadyLatest", saved);
            using var recovery = CancellationTokenSource.CreateLinkedTokenSource(token);
            var timing = ProbeTiming;
            recovery.CancelAfter(timing.TotalTimeout);
            try
            {
                while (_core.ProcessId is not { } pid || pid == previousPid)
                    await Task.Delay(timing.RetryDelay, recovery.Token).ConfigureAwait(false);
                OnProcessChanged(_core, EventArgs.Empty);
                var probe = Connect(profile, recovery.Token);
                var epoch = Epoch;
                await probe.ConfigureAwait(false);
                if (!_core.IsRunning || Epoch != epoch || ApiStatus != "ready" || !ApiIsManaged)
                    return CommandResult.Failed("upgradeUnconfirmed", saved: saved);
                return CommandResult.Completed("upgraded", saved);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return CommandResult.Failed("upgradeUnconfirmed", saved: saved);
            }
        }
        finally { _core.EndSelfUpgrade(); }
    }

    private void OnProcessChanged(object? sender, EventArgs args)
    {
        var pid = _core.ProcessId;
        lock (_sync)
        {
            if (_observedPid != pid)
            {
                _observedPid = pid;
                if (pid is null) _routingInbound = null;
                _epoch++;
                _networkDiagnostics = null;
                _apiStatus = pid is null ? "idle" : "checking";
                _apiVersion = "";
                _apiIsManaged = false;
            }
        }
        if (pid is null) CancelProbe();
        Publish();
    }

    public CommandResult RefreshConnection()
    {
        using var lease = _gate.TryEnter();
        if (lease is null) return CommandResult.Rejected(_closing ? "closing" : "busy");
        if (!_core.IsRunning) return CommandResult.Rejected("apiNotReady");
        _ = Connect(_settings.Current.Profile(Kind));
        return CommandResult.Completed();
    }

    private Task Connect(CoreProfile profile, CancellationToken operationToken = default)
    {
        CancelProbe();
        if (_closing || _core.ProcessId is not { } processId) return Task.CompletedTask;
        CancellationTokenSource probe;
        long epoch;
        CoreKind kind;
        lock (_sync)
        {
            kind = Kind;
            _connection = profile;
            epoch = ++_epoch;
            _networkDiagnostics = null;
            _apiVersion = "";
            _apiIsManaged = false;
            _apiStatus = profile.SecretDecryptionFailed ? "unauthorized" : "checking";
            probe = CancellationTokenSource.CreateLinkedTokenSource(_tasks.Token, operationToken);
            _probe = probe;
        }
        Publish();
        var timing = ProbeTiming;
        return _tasks.Run(async _ =>
        {
            try
            {
                var result = profile.SecretDecryptionFailed ? new CoreApiStatus("unauthorized", "")
                    : await CoreApiProbe.ProbeManagedAsync(profile.ApiUrl, profile.Secret, processId,
                        timing.RequestTimeout, timing.TotalTimeout, timing.RetryDelay, probe.Token,
                        owner => _core.OwnsProcess(owner, processId), coreKind: kind).ConfigureAwait(false);
                lock (_sync)
                {
                    if (_closing || epoch != _epoch || probe.IsCancellationRequested || _core.ProcessId != processId) return;
                    _apiStatus = result.Status;
                    _apiIsManaged = result.IsManaged;
                    _apiVersion = result.Version;
                }
                Publish();
            }
            catch (OperationCanceledException)
            {
                lock (_sync)
                {
                    if (_closing || epoch != _epoch || _core.ProcessId != processId) return;
                    _apiStatus = "unreachable";
                    _apiIsManaged = false;
                }
                Publish();
            }
            catch (Exception error)
            {
                lock (_sync)
                {
                    if (_closing || epoch != _epoch || probe.IsCancellationRequested || !_core.IsRunning) return;
                    _apiStatus = "unreachable";
                    _apiVersion = "";
                    _apiIsManaged = false;
                }
                HostOperationLogger.Error("api", "API readiness probe failed.", error);
                Publish();
            }
            finally
            {
                lock (_sync) { if (ReferenceEquals(_probe, probe)) _probe = null; }
                probe.Dispose();
            }
        });
    }

    private void CancelProbe()
    {
        lock (_sync)
        {
            try { _probe?.Cancel(); } catch (ObjectDisposedException) { }
            _probe = null;
            if (_apiStatus == "checking") _apiStatus = "unreachable";
        }
    }

    private void Publish()
    {
        if (!_closing) Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task<bool> ShutdownAsync(TimeSpan timeout)
    {
        lock (_sync)
        {
            if (_shutdownTask is null || (_shutdownTask.IsCompleted
                && (!_shutdownTask.IsCompletedSuccessfully || !_shutdownTask.Result)))
                _shutdownTask = ShutdownOwnedAsync(timeout);
            return _shutdownTask;
        }
    }

    private async Task<bool> ShutdownOwnedAsync(TimeSpan timeout)
    {
        _closing = true;
        ClearNetworkDiagnostics();
        _gate.Close();
        CancelProbe();
        var drain = _tasks.StopAndWaitAsync(timeout);
        // A timeout ends this wait, not the stop; retries must not queue another stop behind it.
        var stop = _shutdownStop is { IsCompleted: false } pending ? pending : _shutdownStop = _core.StopAsync();
        try
        {
            await Task.WhenAll(drain, stop).WaitAsync(timeout).ConfigureAwait(false);
            return await drain && !_core.IsRunning;
        }
        catch (Exception error)
        {
            HostOperationLogger.Error("shutdown", "Core shutdown did not finish within its budget.", error);
            _ = stop.ContinueWith(task => { _ = task.Exception; }, TaskScheduler.Default);
            return false;
        }
    }

    public void Dispose()
    {
        _closing = true;
        ClearNetworkDiagnostics();
        _gate.Close();
        CancelProbe();
        _core.StatusChanged -= OnProcessChanged;
        if (_shutdownTask is { IsCompletedSuccessfully: true } && _shutdownTask.Result) _tasks.Dispose();
    }
}
