namespace Dashboard;

internal sealed class RoutingProbeCoordinator
{
    private readonly CoreLifecycleController _lifecycle;
    private readonly ShutdownTaskTracker _tasks;
    private readonly RoutingProbe _probe;
    private readonly Func<bool> _isDisposed;
    private readonly object _sync = new();
    private CancellationTokenSource? _cancellation;
    private RoutingProbeSession? _session;
    private int _busy;

    public RoutingProbeCoordinator(
        CoreLifecycleController lifecycle,
        ShutdownTaskTracker tasks,
        RoutingProbe probe,
        Func<bool> isDisposed)
    {
        _lifecycle = lifecycle;
        _tasks = tasks;
        _probe = probe;
        _isDisposed = isDisposed;
    }

    public async Task<CommandResult> ExecuteAsync(HostRequest request)
    {
        if (request.CoreType is not { } kind || request.ExpectedRuntimeEpoch is not { } epoch
            || request.Draft is not null || !RoutingProbe.ValidTargetIds(request.TargetIds))
            return CommandResult.Rejected(HostResultCode.InvalidInput);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return CommandResult.Rejected(HostResultCode.Busy);
        var result = CommandResult.Rejected(HostResultCode.Closing);
        try
        {
            await _tasks.Run(async lifetime =>
            {
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                var rejected = _lifecycle.CaptureRoutingSession(kind, epoch, out var session);
                if (rejected is not null) { result = rejected; return; }
                lock (_sync)
                {
                    _session = session;
                    _cancellation = cancel;
                }
                // Capture never holds the host routing lock: lifecycle events can be
                // published synchronously while its own shutdown lock is held.
                CancelStale();
                try
                {
                    var rows = await Task.Run(() => _probe.RunAsync(session!, cancel.Token, request.TargetIds), cancel.Token).ConfigureAwait(false);
                    var stale = _lifecycle.CaptureRoutingSession(kind, epoch, out _);
                    result = cancel.IsCancellationRequested || stale is not null
                        ? CommandResult.Cancelled()
                        : new(HostCommandStatus.Completed, HostResultCode.RoutingTested, Routing: rows);
                }
                catch (OperationCanceledException) { result = CommandResult.Cancelled(); }
                catch (Exception)
                {
                    // Exceptions may contain endpoints or API secrets. Never log their text.
                    result = CommandResult.Failed(HostResultCode.RoutingProbeFailed);
                }
                finally
                {
                    lock (_sync) { _cancellation = null; _session = null; }
                }
            }).ConfigureAwait(false);
            return result;
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public void CancelStale()
    {
        RoutingProbeSession? session;
        CancellationTokenSource? cancellation;
        lock (_sync) { session = _session; cancellation = _cancellation; }
        if (session is not null
            && (_isDisposed() || _lifecycle.CaptureRoutingSession(session.Kind, session.Epoch, out _) is not null))
        {
            // Completion may dispose the source after this snapshot. Never run
            // cancellation callbacks under either the routing or lifecycle lock.
            try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }
}
