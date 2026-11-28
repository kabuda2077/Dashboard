namespace Dashboard;

internal sealed record CoreMetadataEntry(
    string Key,
    string ConfigKey,
    string RawVersion,
    string DisplayVersion,
    bool? Tun,
    bool NeedsRetry);

internal sealed class CoreMetadataStore
{
    private readonly ShutdownTaskTracker _tasks;
    private readonly Func<CoreKind, CoreProfile> _effectiveProfile;
    private readonly Func<string, CoreKind, CancellationToken, Task<string>> _readCoreVersion;
    private readonly Action _publishState;
    private readonly object _sync = new();
    private readonly Dictionary<CoreKind, CoreMetadataEntry> _entries = new();
    private Task? _refreshTask;
    private bool _refreshAgain;
    private bool _refreshForce;

    public CoreMetadataStore(
        ShutdownTaskTracker tasks,
        Func<CoreKind, CoreProfile> effectiveProfile,
        Func<string, CoreKind, CancellationToken, Task<string>> readCoreVersion,
        Action publishState)
    {
        _tasks = tasks;
        _effectiveProfile = effectiveProfile;
        _readCoreVersion = readCoreVersion;
        _publishState = publishState;
    }

    public static string MetadataKey(CoreProfile profile) => FileMetadataKey(profile.ExePath);

    public static string FileMetadataKey(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : path + "|missing";
    }

    public CoreMetadataEntry? TryGet(CoreKind kind)
    {
        lock (_sync) return _entries.TryGetValue(kind, out var metadata) ? metadata : null;
    }

    public CoreMetadataEntry? TryGetCurrent(CoreKind kind, CoreProfile profile)
    {
        var metadata = TryGet(kind);
        return metadata?.Key == MetadataKey(profile) ? metadata : null;
    }

    public Task RefreshAsync(bool force = false)
    {
        lock (_sync)
        {
            if (_tasks.IsClosing) return Task.CompletedTask;
            _refreshAgain = true;
            _refreshForce |= force;
            if (_refreshTask is { IsCompleted: false }) return _refreshTask;
            _refreshTask = _tasks.Run(token => Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    bool forced;
                    lock (_sync)
                    {
                        if (!_refreshAgain) { _refreshTask = null; return; }
                        _refreshAgain = false; forced = _refreshForce; _refreshForce = false;
                    }
                    foreach (var kind in Enum.GetValues<CoreKind>())
                    {
                        var profile = _effectiveProfile(kind);
                        var key = MetadataKey(profile);
                        var configKey = FileMetadataKey(profile.ConfigPath);
                        CoreMetadataEntry? cached;
                        lock (_sync) _entries.TryGetValue(kind, out cached);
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
                        var tun = kind == CoreKind.SingBox ? SingBoxConfigParser.ReadTunEnabled(profile.ConfigPath) : null;
                        var currentProfile = _effectiveProfile(kind);
                        if (MetadataKey(currentProfile) != key || FileMetadataKey(currentProfile.ConfigPath) != configKey)
                        { lock (_sync) _refreshAgain = true; continue; }
                        lock (_sync) _entries[kind] = new(key, configKey, raw, version, tun, failed || (exists && version.Length == 0));
                    }
                    _publishState();
                }
            }, token));
            return _refreshTask;
        }
    }
}
