using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dashboard.Diagnostics;

namespace Dashboard.Bridge;

internal sealed record CachedIconEntry(
    string FileName,
    long CheckedAtUnixMs,
    long ContentVersion);

internal sealed record IconCacheManifest(
    int SchemaVersion,
    Dictionary<string, CachedIconEntry> Entries);

internal sealed record IconCacheEnsureResult(
    Dictionary<string, string> Icons,
    string[] FailedUrls);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = false)]
[JsonSerializable(typeof(IconCacheManifest))]
[JsonSerializable(typeof(CachedIconEntry))]
[JsonSerializable(typeof(Dictionary<string, CachedIconEntry>))]
internal sealed partial class IconCacheJsonContext : JsonSerializerContext;

internal sealed class IconCacheService : IDisposable
{
    private const int CurrentSchemaVersion = 1;
    private const int MaxIconBytes = 2 * 1024 * 1024;
    private const int MaxCacheEntries = 512;
    private const int MaxConcurrentDownloads = 6;
    private const string ManifestFileName = "index.json";

    internal static readonly TimeSpan StaleRefreshInterval = TimeSpan.FromDays(7);
    internal static readonly TimeSpan FailureRetryCooldown = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan BatchNotifyDelay = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan PersistDebounceDelay = TimeSpan.FromMilliseconds(150);

    private readonly string _cacheDirectory;
    private readonly string _manifestPath;
    private readonly string _iconBaseUrl;
    private readonly Action<Dictionary<string, string>?, string[]?>? _onIconsUpdated;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _downloadSlots = new(MaxConcurrentDownloads, MaxConcurrentDownloads);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _sync = new();

    private readonly Dictionary<string, CachedIconEntry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _failedUntil = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refreshedInSession = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pendingUpdated = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingFailed = new(StringComparer.Ordinal);

    private bool _notifyScheduled;
    private bool _persistScheduled;
    private bool _manifestDirty;
    private bool _disposed;

    public IconCacheService(
        string cacheDirectory,
        string iconBaseUrl,
        Action<Dictionary<string, string>?, string[]?>? onIconsUpdated = null,
        HttpClient? httpClient = null,
        TimeProvider? timeProvider = null)
    {
        _cacheDirectory = Path.GetFullPath(cacheDirectory);
        _manifestPath = Path.Combine(_cacheDirectory, ManifestFileName);
        _iconBaseUrl = iconBaseUrl.EndsWith('/') ? iconBaseUrl : $"{iconBaseUrl}/";
        _onIconsUpdated = onIconsUpdated;
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = CreateIconHttpClient();
            _ownsHttpClient = true;
        }

        LoadManifestFromDisk();
    }

    internal static HttpClient CreateIconHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = MaxConcurrentDownloads
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = DownloadTimeout
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Dashboard-IconCache/3.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/avif,image/webp,image/png,image/svg+xml,image/*;q=0.8,*/*;q=0.5");
        return client;
    }

    public Dictionary<string, string> GetCachedSnapshot()
    {
        lock (_sync)
        {
            var snapshot = new Dictionary<string, string>(_entries.Count, StringComparer.Ordinal);
            List<string>? missing = null;
            foreach (var (url, entry) in _entries)
            {
                if (IsCachedFilePresent(entry.FileName))
                {
                    snapshot[url] = BuildLocalUrl(entry);
                }
                else
                {
                    missing ??= [];
                    missing.Add(url);
                }
            }

            if (missing is not null)
            {
                foreach (var url in missing)
                {
                    _entries.Remove(url);
                }

                SchedulePersistLocked();
            }

            return snapshot;
        }
    }

    public IconCacheEnsureResult QueueEnsureCached(IReadOnlyCollection<string>? rawUrls)
    {
        var immediate = new Dictionary<string, string>(StringComparer.Ordinal);
        List<string>? failed = null;
        List<(string Key, Uri FetchUri)>? toDownload = null;

        if (rawUrls is null || rawUrls.Count == 0 || _disposed)
        {
            return new IconCacheEnsureResult(immediate, []);
        }

        var nowMs = NowUnixMs();
        var staleMs = (long)StaleRefreshInterval.TotalMilliseconds;

        lock (_sync)
        {
            if (_disposed)
            {
                return new IconCacheEnsureResult(immediate, []);
            }

            foreach (var raw in rawUrls)
            {
                if (!TryParseCacheableUrl(raw, out var key, out var uri))
                {
                    continue;
                }

                if (_entries.TryGetValue(key, out var existing))
                {
                    if (IsCachedFilePresent(existing.FileName))
                    {
                        immediate[key] = BuildLocalUrl(existing);
                        if (nowMs - existing.CheckedAtUnixMs >= staleMs
                            && _refreshedInSession.Add(key)
                            && _inFlight.Add(key))
                        {
                            toDownload ??= [];
                            toDownload.Add((key, uri));
                        }

                        continue;
                    }

                    _entries.Remove(key);
                    SchedulePersistLocked();
                }

                if (_failedUntil.TryGetValue(key, out var retryAt) && nowMs < retryAt)
                {
                    failed ??= [];
                    failed.Add(key);
                    continue;
                }

                if (_inFlight.Add(key))
                {
                    toDownload ??= [];
                    toDownload.Add((key, uri));
                }
            }
        }

        if (toDownload is not null)
        {
            foreach (var (key, uri) in toDownload)
            {
                _ = DownloadAndStoreAsync(key, uri);
            }
        }

        return new IconCacheEnsureResult(immediate, failed is null ? [] : [.. failed]);
    }

    internal async Task WaitForIdleForTestAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            bool idle;
            lock (_sync)
            {
                idle = _inFlight.Count == 0 && !_notifyScheduled && !_persistScheduled;
            }

            if (idle) return;
            await Task.Delay(15, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DownloadAndStoreAsync(string key, Uri uri)
    {
        var ct = _disposeCts.Token;
        var slotAcquired = false;

        try
        {
            await _downloadSlots.WaitAsync(ct).ConfigureAwait(false);
            slotAcquired = true;

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                RecordFailure(key);
                return;
            }

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxIconBytes or 0)
            {
                RecordFailure(key);
                return;
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            var payload = await ReadBoundedBytesAsync(response.Content, ct).ConfigureAwait(false);
            if (payload is null || payload.Length == 0)
            {
                RecordFailure(key);
                return;
            }

            var extension = ResolveImageExtension(payload, mediaType);
            if (extension is null)
            {
                RecordFailure(key);
                return;
            }

            StoreValidatedIcon(key, payload, extension);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Disposing; leave disk state untouched.
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("icons", $"Icon download failed for '{key}': {ex.Message}");
            RecordFailure(key);
        }
        finally
        {
            if (slotAcquired)
            {
                try
                {
                    _downloadSlots.Release();
                }
                catch (ObjectDisposedException) { }
            }

            lock (_sync)
            {
                _inFlight.Remove(key);
            }
        }
    }

    private void StoreValidatedIcon(string key, byte[] payload, string extension)
    {
        var nowMs = NowUnixMs();
        var fileName = $"{ComputeFileStem(key)}{extension}";
        var targetPath = Path.Combine(_cacheDirectory, fileName);

        CachedIconEntry? previous;
        lock (_sync)
        {
            _entries.TryGetValue(key, out previous);
        }

        Directory.CreateDirectory(_cacheDirectory);

        var bytesUnchanged = previous is not null
            && string.Equals(previous.FileName, fileName, StringComparison.Ordinal)
            && FileEquals(targetPath, payload);

        if (!bytesUnchanged)
        {
            var tempPath = Path.Combine(_cacheDirectory, $".{fileName}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(tempPath, payload);
                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tempPath);
                RecordFailure(key);
                return;
            }

            if (previous is not null && !string.Equals(previous.FileName, fileName, StringComparison.Ordinal))
            {
                TryDeleteFile(Path.Combine(_cacheDirectory, previous.FileName));
            }
        }

        var nextVersion = bytesUnchanged && previous is not null
            ? previous.ContentVersion
            : (previous is not null && nowMs <= previous.ContentVersion ? previous.ContentVersion + 1 : nowMs);

        var entry = new CachedIconEntry(fileName, nowMs, nextVersion);
        string? notifyLocalUrl = null;
        List<string>? evictedFiles = null;

        lock (_sync)
        {
            if (_disposed) return;

            _failedUntil.Remove(key);
            _entries[key] = entry;
            evictedFiles = PruneOverflowLocked();
            SchedulePersistLocked();

            if (!bytesUnchanged || previous is null)
            {
                notifyLocalUrl = BuildLocalUrl(entry);
                _pendingFailed.Remove(key);
                _pendingUpdated[key] = notifyLocalUrl;
                ScheduleNotifyLocked();
            }
        }

        if (evictedFiles is not null)
        {
            foreach (var file in evictedFiles)
            {
                TryDeleteFile(Path.Combine(_cacheDirectory, file));
            }
        }
    }

    private void RecordFailure(string key)
    {
        var retryAt = NowUnixMs() + (long)FailureRetryCooldown.TotalMilliseconds;
        lock (_sync)
        {
            if (_disposed) return;
            _failedUntil[key] = retryAt;
            if (!_entries.ContainsKey(key))
            {
                _pendingFailed.Add(key);
                ScheduleNotifyLocked();
            }
        }
    }

    private List<string>? PruneOverflowLocked()
    {
        if (_entries.Count <= MaxCacheEntries) return null;

        var removeCount = _entries.Count - MaxCacheEntries;
        var victims = _entries
            .OrderBy(static pair => pair.Value.CheckedAtUnixMs)
            .Take(removeCount)
            .ToArray();

        var filesToDelete = new List<string>(victims.Length);
        foreach (var (url, entry) in victims)
        {
            _entries.Remove(url);
            filesToDelete.Add(entry.FileName);
        }

        return filesToDelete;
    }

    private void ScheduleNotifyLocked()
    {
        if (_onIconsUpdated is null || _notifyScheduled || _disposed) return;
        _notifyScheduled = true;
        _ = FlushNotifyAfterDelayAsync();
    }

    private async Task FlushNotifyAfterDelayAsync()
    {
        try
        {
            await Task.Delay(BatchNotifyDelay, _disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Dictionary<string, string>? updated = null;
        string[]? failed = null;

        lock (_sync)
        {
            _notifyScheduled = false;
            if (_disposed) return;

            if (_pendingUpdated.Count > 0)
            {
                updated = new Dictionary<string, string>(_pendingUpdated, StringComparer.Ordinal);
                _pendingUpdated.Clear();
            }

            if (_pendingFailed.Count > 0)
            {
                failed = [.. _pendingFailed];
                _pendingFailed.Clear();
            }
        }

        if (updated is not null || failed is not null)
        {
            _onIconsUpdated?.Invoke(updated, failed);
        }
    }

    private void SchedulePersistLocked()
    {
        _manifestDirty = true;
        if (_persistScheduled || _disposed) return;
        _persistScheduled = true;
        _ = PersistAfterDelayAsync();
    }

    private async Task PersistAfterDelayAsync()
    {
        try
        {
            await Task.Delay(PersistDebounceDelay, _disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        PersistManifestNow();
    }

    private void PersistManifestNow()
    {
        IconCacheManifest? snapshot = null;
        lock (_sync)
        {
            _persistScheduled = false;
            if (!_manifestDirty) return;
            _manifestDirty = false;
            snapshot = new IconCacheManifest(
                CurrentSchemaVersion,
                new Dictionary<string, CachedIconEntry>(_entries, StringComparer.Ordinal));
        }

        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var json = JsonSerializer.Serialize(snapshot, IconCacheJsonContext.Default.IconCacheManifest);
            var tempPath = $"{_manifestPath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, _manifestPath, overwrite: true);
        }
        catch (Exception ex)
        {
            HostLogger.Warn("icons", $"Failed to persist icon cache manifest: {ex.Message}");
        }
    }

    private void LoadManifestFromDisk()
    {
        if (!Directory.Exists(_cacheDirectory)) return;

        // Clean up any stray temp files from an interrupted prior session.
        try
        {
            foreach (var temp in Directory.EnumerateFiles(_cacheDirectory, "*.tmp"))
            {
                TryDeleteFile(temp);
            }
        }
        catch { }

        if (!File.Exists(_manifestPath)) return;

        try
        {
            var json = File.ReadAllText(_manifestPath, Encoding.UTF8);
            var manifest = JsonSerializer.Deserialize(json, IconCacheJsonContext.Default.IconCacheManifest);
            if (manifest is null || manifest.SchemaVersion != CurrentSchemaVersion || manifest.Entries is null)
            {
                return;
            }

            var referencedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pruned = false;

            foreach (var (url, entry) in manifest.Entries)
            {
                if (!TryParseCacheableUrl(url, out var key, out _)
                    || string.IsNullOrWhiteSpace(entry.FileName)
                    || entry.FileName.IndexOfAny(['/', '\\']) >= 0
                    || !IsCachedFilePresent(entry.FileName))
                {
                    pruned = true;
                    continue;
                }

                _entries[key] = entry;
                referencedFiles.Add(entry.FileName);
            }

            // Sweep orphan files not present in the loaded manifest.
            try
            {
                foreach (var path in Directory.EnumerateFiles(_cacheDirectory))
                {
                    var name = Path.GetFileName(path);
                    if (string.Equals(name, ManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!referencedFiles.Contains(name))
                    {
                        TryDeleteFile(path);
                    }
                }
            }
            catch { }

            if (pruned)
            {
                _manifestDirty = true;
                PersistManifestNow();
            }
        }
        catch (Exception ex)
        {
            HostLogger.Warn("icons", $"Failed to load icon cache manifest; starting fresh: {ex.Message}");
        }
    }

    private bool IsCachedFilePresent(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(['/', '\\']) >= 0) return false;
        var fullPath = Path.Combine(_cacheDirectory, fileName);
        return File.Exists(fullPath);
    }

    private string BuildLocalUrl(CachedIconEntry entry) =>
        $"{_iconBaseUrl}{entry.FileName}?v={entry.ContentVersion}";

    private long NowUnixMs() => _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    internal static bool TryParseCacheableUrl(string? raw, out string normalizedKey, out Uri uri)
    {
        normalizedKey = "";
        uri = null!;

        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https")) return false;
        if (!string.IsNullOrEmpty(parsed.UserInfo)) return false;
        if (string.Equals(parsed.IdnHost, WebViewController.VirtualHostName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(parsed.IdnHost, WebViewController.IconVirtualHostName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        normalizedKey = trimmed;
        uri = parsed;
        return true;
    }

    internal static string? ResolveImageExtension(ReadOnlySpan<byte> data, string? mediaType)
    {
        if (data.IsEmpty) return null;

        var normalizedType = (mediaType ?? "").Trim().ToLowerInvariant();
        if (normalizedType is "text/html" or "application/json" or "text/javascript" or "application/javascript")
        {
            return null;
        }

        var magic = DetectMagicExtension(data);
        if (magic is not null)
        {
            return magic;
        }

        if (LooksLikeHtml(data))
        {
            return null;
        }

        return normalizedType switch
        {
            "image/png" => ".png",
            "image/svg+xml" => ".svg",
            "image/webp" => ".webp",
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/gif" => ".gif",
            "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
            "image/avif" => ".avif",
            "image/bmp" => ".bmp",
            _ => null
        };
    }

    private static string? DetectMagicExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8
            && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
        {
            return ".png";
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ".jpg";
        }

        if (data.Length >= 6
            && data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8'
            && (data[4] == '7' || data[4] == '9') && data[5] == 'a')
        {
            return ".gif";
        }

        if (data.Length >= 12
            && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
            && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
        {
            return ".webp";
        }

        if (data.Length >= 4
            && data[0] == 0x00 && data[1] == 0x00 && (data[2] == 0x01 || data[2] == 0x02) && data[3] == 0x00)
        {
            return ".ico";
        }

        if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M')
        {
            return ".bmp";
        }

        if (data.Length >= 12
            && data[4] == 'f' && data[5] == 't' && data[6] == 'y' && data[7] == 'p'
            && data[8] == 'a' && data[9] == 'v' && data[10] == 'i' && (data[11] == 'f' || data[11] == 's'))
        {
            return ".avif";
        }

        if (LooksLikeSvg(data))
        {
            return ".svg";
        }

        return null;
    }

    private static bool LooksLikeSvg(ReadOnlySpan<byte> data)
    {
        var sampleLen = Math.Min(data.Length, 1024);
        var text = DecodeLeadingText(data[..sampleLen]);
        if (text.Length < 4) return false;
        if (text.Contains("<html", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<!doctype html", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("<!--", StringComparison.OrdinalIgnoreCase))
            && text.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeHtml(ReadOnlySpan<byte> data)
    {
        var sampleLen = Math.Min(data.Length, 512);
        var text = DecodeLeadingText(data[..sampleLen]);
        return text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<head", StringComparison.OrdinalIgnoreCase);
    }

    private static string DecodeLeadingText(ReadOnlySpan<byte> slice)
    {
        if (slice.Length >= 3 && slice[0] == 0xEF && slice[1] == 0xBB && slice[2] == 0xBF)
        {
            slice = slice[3..];
        }

        return Encoding.UTF8.GetString(slice).TrimStart();
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];

        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaxIconBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string ComputeFileStem(string key)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(key), hash);
        return Convert.ToHexStringLower(hash[..16]);
    }

    private static bool FileEquals(string path, byte[] expected)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != expected.Length) return false;
            var existing = File.ReadAllBytes(path);
            return existing.AsSpan().SequenceEqual(expected);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _disposeCts.Cancel();
        PersistManifestNow();
        _disposeCts.Dispose();
        _downloadSlots.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
