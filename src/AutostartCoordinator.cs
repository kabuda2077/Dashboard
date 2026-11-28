namespace Dashboard;

internal sealed class AutostartCoordinator : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly ShutdownTaskTracker _tasks;
    private readonly Func<bool, Task<AutostartOperationResult>> _setAutostart;
    private readonly Func<bool> _isDisposed;
    private readonly Action _publishState;
    private readonly Action<HostNotice> _publishNotice;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AutostartCoordinator(
        SettingsStore settings,
        ShutdownTaskTracker tasks,
        Func<bool, Task<AutostartOperationResult>> setAutostart,
        Func<bool> isDisposed,
        Action publishState,
        Action<HostNotice> publishNotice)
    {
        _settings = settings;
        _tasks = tasks;
        _setAutostart = setAutostart;
        _isDisposed = isDisposed;
        _publishState = publishState;
        _publishNotice = publishNotice;
    }

    public bool IsUpdating { get; private set; }

    public async Task RelaunchAfterAutostartAsync(Func<Task> startReplacement, Func<Task> finishExit)
    {
        if (_isDisposed() || _tasks.IsClosing) throw new InvalidOperationException("Dashboard 已进入退出流程。");
        try { await _gate.WaitAsync(); }
        catch (ObjectDisposedException) { throw new InvalidOperationException("Dashboard 已进入退出流程。"); }
        Task exit;
        try
        {
            if (_isDisposed() || _tasks.IsClosing) throw new InvalidOperationException("Dashboard 已进入退出流程。");
            await startReplacement(); // UAC or identity confirmation failure leaves the old host usable.
            exit = finishExit(); // seals new host work synchronously before the gate is released
        }
        finally { _gate.Release(); }
        await exit;
    }

    public Task ReconcileAsync() => _tasks.Run(async token =>
    {
        // Only reconcile this version's explicitly enabled task. No registry/old-install migration.
        if (!_settings.Current.DesktopOptions.Autostart) return;
        var status = await Task.Run(AutostartManager.QueryStatus, token).ConfigureAwait(false);
        if (!status.IsValid)
        {
            var result = await SetEnabledAsync(true, token).ConfigureAwait(false);
            if (result.Status != HostCommandStatus.Completed)
                _publishNotice(new HostNotice(result.Code, result.Message, "warning"));
        }
    });

    public async Task<CommandResult> SetEnabledAsync(bool value, CancellationToken token)
    {
        if (!await _gate.WaitAsync(0, token).ConfigureAwait(false)) return CommandResult.Rejected(HostResultCode.Busy);
        try
        {
            token.ThrowIfCancellationRequested();
            if (_isDisposed()) return CommandResult.Rejected(HostResultCode.Closing);
            IsUpdating = true;
            _publishState();
            var previous = _settings.Current.DesktopOptions.Autostart;
            var result = await _setAutostart(value).ConfigureAwait(false);
            if (!result.Success)
            {
                HostOperationLogger.Error(
                    "autostart",
                    $"Autostart update failed ({result.Code}): {result.Message}",
                    new InvalidOperationException(result.Message));
                return CommandResult.Failed(result.Code, result.Message);
            }
            try
            {
                // The OS operation completed: persist its verified result even during shutdown.
                await _settings.SetOptionAsync(DesktopOptionName.Autostart, value, CancellationToken.None).ConfigureAwait(false);
                return CommandResult.Completed(HostResultCode.OptionSaved, saved: true);
            }
            catch (Exception error)
            {
                HostOperationLogger.Error("autostart", "Failed to save autostart setting after OS change.", error);
                AutostartOperationResult rollback;
                try { rollback = await _setAutostart(previous).ConfigureAwait(false); }
                catch (Exception rollbackError)
                {
                    HostOperationLogger.Error("autostart", "Unable to restore autostart after settings commit failed.", rollbackError);
                    return CommandResult.Failed(HostResultCode.AutostartRollbackFailed, error.Message + "; " + rollbackError.Message);
                }
                if (!rollback.Success)
                {
                    HostOperationLogger.Error(
                        "autostart",
                        $"Unable to restore autostart after settings commit failed ({rollback.Code}): {rollback.Message}",
                        new InvalidOperationException(rollback.Message));
                    return CommandResult.Failed(HostResultCode.AutostartRollbackFailed, error.Message + "; " + rollback.Message);
                }
                return CommandResult.Failed(HostResultCode.AutostartNotSaved, error.Message);
            }
        }
        finally { IsUpdating = false; _gate.Release(); _publishState(); }
    }

    public async Task DrainAsync()
    {
        // The autostart gate covers both the OS mutation and its settings commit.
        // New work is sealed before draining; an accepted mutation must finish before exit.
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
    }

    public void Dispose() => _gate.Dispose();
}
