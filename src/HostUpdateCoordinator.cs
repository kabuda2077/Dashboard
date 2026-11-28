namespace Dashboard;

internal sealed class HostUpdateCoordinator : IDisposable
{
    private readonly CoreLifecycleController _lifecycle;
    private readonly ShutdownTaskTracker _tasks;
    private readonly CoreMetadataStore _metadata;
    private readonly Func<CoreKind, CoreProfile> _effectiveProfile;
    private readonly Func<bool> _isDisposed;
    private readonly Action _publishState;
    private readonly Action<object> _publishAppUpdateResult;
    private readonly SemaphoreSlim _appUpdateGate = new(1, 1);
    private readonly SemaphoreSlim _coreUpdateGate = new(1, 1);
    private int _coreUpdatePending;
    private string _coreUpdateMetadataKey = "";

    public HostUpdateCoordinator(
        CoreLifecycleController lifecycle,
        ShutdownTaskTracker tasks,
        CoreMetadataStore metadata,
        Func<CoreKind, CoreProfile> effectiveProfile,
        Func<bool> isDisposed,
        Action publishState,
        Action<object> publishAppUpdateResult)
    {
        _lifecycle = lifecycle;
        _tasks = tasks;
        _metadata = metadata;
        _effectiveProfile = effectiveProfile;
        _isDisposed = isDisposed;
        _publishState = publishState;
        _publishAppUpdateResult = publishAppUpdateResult;
    }

    public bool IsAppUpdateChecking { get; private set; }
    public bool AppUpdateAvailable { get; private set; }
    public string LatestAppVersion { get; private set; } = "";
    public bool IsCoreUpdateChecking { get; private set; }
    public bool CoreUpdateAvailable { get; private set; }
    public string LatestCoreVersion { get; private set; } = "";

    public bool MatchesCoreUpdate(string coreUpdateMode, CoreProfile effectiveProfile) =>
        coreUpdateMode == CoreUpdateModeKind.Automatic
        && _coreUpdateMetadataKey == CoreMetadataStore.MetadataKey(effectiveProfile);

    internal void SeedCoreUpdateForTests(string metadataKey, bool available, string latestVersion)
    {
        _coreUpdateMetadataKey = metadataKey;
        CoreUpdateAvailable = available;
        LatestCoreVersion = latestVersion;
    }

    public void ResetCoreUpdateState()
    {
        _coreUpdateMetadataKey = "";
        LatestCoreVersion = "";
        CoreUpdateAvailable = false;
        _publishState();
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
            await _metadata.RefreshAsync().ConfigureAwait(false);
            var metadata = _metadata.TryGet(kind);
            if (metadata is null || metadata.Key != CoreMetadataStore.MetadataKey(_effectiveProfile(kind))
                || CoreUpdateSource.Resolve(metadata.RawVersion, kind).Mode != CoreUpdateModeKind.Automatic) return;
            var result = await CoreUpdateChecker.CheckReleaseAsync(CoreUpgradeSupport.SharedClient, metadata.RawVersion, kind == CoreKind.SingBox, token).ConfigureAwait(false);
            if (kind == _lifecycle.Kind && epoch == _lifecycle.Epoch && !_isDisposed()
                && metadata.Key == CoreMetadataStore.MetadataKey(_effectiveProfile(kind)))
            { _coreUpdateMetadataKey = metadata.Key; LatestCoreVersion = result.LatestVersion; CoreUpdateAvailable = result.UpdateAvailable; }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { HostOperationLogger.Error("update", "Core update check failed.", error); }
        finally
        {
            IsCoreUpdateChecking = false;
            _coreUpdateGate.Release();
            _publishState();
            if (Interlocked.Exchange(ref _coreUpdatePending, 0) != 0 && !_tasks.IsClosing) _ = CheckForCoreUpdateAsync(CancellationToken.None);
        }
    });

    public Task CheckForAppUpdateAsync(bool manual, CancellationToken cancellationToken = default) => _tasks.Run(async lifetime =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        if (!await _appUpdateGate.WaitAsync(0, linked.Token).ConfigureAwait(false))
        { PublishAppUpdateResult(AppUpdateResultKind.Busy, manual); return; }
        IsAppUpdateChecking = true; _publishState();
        try
        {
            var result = await AppUpdateChecker.CheckAsync(DashboardVersion.Current, cancellationToken: linked.Token).ConfigureAwait(false);
            LatestAppVersion = result.LatestVersion;
            AppUpdateAvailable = result.UpdateAvailable;
            PublishAppUpdateResult(AppUpdateAvailable ? AppUpdateResultKind.Available : AppUpdateResultKind.UpToDate, manual);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { HostOperationLogger.Error("update", "Dashboard update check failed.", error); PublishAppUpdateResult(AppUpdateResultKind.Failed, manual); }
        finally { IsAppUpdateChecking = false; _appUpdateGate.Release(); _publishState(); }
    });

    private void PublishAppUpdateResult(string result, bool manual) =>
        _publishAppUpdateResult(HostOutboundMessage.AppUpdateResult(result, manual, DashboardVersion.Current, LatestAppVersion));

    public void Dispose()
    {
        _appUpdateGate.Dispose();
        _coreUpdateGate.Dispose();
    }
}
