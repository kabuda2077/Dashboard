namespace Dashboard;

internal sealed class ProxyIconSessionCoordinator
{
    private readonly CoreLifecycleController _lifecycle;
    private readonly ShutdownTaskTracker _tasks;
    private readonly ProxyGroupIconCache _icons;
    private readonly Func<bool> _isClosing;
    private readonly object _sync = new();
    private long _generation;
    private CancellationTokenSource? _cancellation;
    private string[]? _urls;

    public ProxyIconSessionCoordinator(
        CoreLifecycleController lifecycle,
        ShutdownTaskTracker tasks,
        ProxyGroupIconCache icons,
        Func<bool> isClosing)
    {
        _lifecycle = lifecycle;
        _tasks = tasks;
        _icons = icons;
        _isClosing = isClosing;
    }

    public CommandResult CacheIcons(HostRequest command)
    {
        var urls = command.IconUrls!.Select(url => new Uri(url).AbsoluteUri)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        CancellationTokenSource? previous;
        CancellationTokenSource request;
        long generation;
        bool scanExisting;
        lock (_sync)
        {
            if (command.CoreType != _lifecycle.Kind || command.ExpectedRuntimeEpoch != _lifecycle.Epoch)
                return CommandResult.Rejected(HostResultCode.StaleSession);
            scanExisting = _urls is null || !_urls.SequenceEqual(urls);
            if (!scanExisting && _cancellation is not null) return CommandResult.Completed(HostResultCode.IconsQueued);
            _urls = urls;
            generation = Interlocked.Increment(ref _generation);
            previous = _cancellation;
            request = CancellationTokenSource.CreateLinkedTokenSource(_tasks.Token);
            _cancellation = request;
        }
        // Never invoke cancellation callbacks while holding _sync.
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        _ = _tasks.Run(async _ =>
        {
            using (request)
            {
                bool Current() => !_isClosing() && !request.IsCancellationRequested
                    && command.CoreType == _lifecycle.Kind && command.ExpectedRuntimeEpoch == _lifecycle.Epoch
                    && generation == Interlocked.Read(ref _generation);
                try
                {
                    if (scanExisting) await _icons.LoadExistingAsync(urls, Current, request.Token).ConfigureAwait(false);
                    await _icons.RefreshAsync(urls, Current, request.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    lock (_sync) { if (ReferenceEquals(_cancellation, request)) _urls = null; }
                }
                catch (Exception error)
                {
                    lock (_sync) { if (ReferenceEquals(_cancellation, request)) _urls = null; }
                    HostOperationLogger.Error("icon-cache", "Icon refresh failed.", error);
                }
                finally { lock (_sync) { if (ReferenceEquals(_cancellation, request)) _cancellation = null; } }
            }
        });
        return CommandResult.Completed(HostResultCode.IconsQueued);
    }

    public void Reset()
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            Interlocked.Increment(ref _generation);
            _urls = null;
            previous = _cancellation;
            _cancellation = null;
        }
        // Never invoke cancellation callbacks while holding _sync.
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        _icons.ClearPublishedMap();
    }
}
