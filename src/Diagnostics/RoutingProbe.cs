using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using Dashboard.Core;

namespace Dashboard.Diagnostics;

internal sealed record RoutingTargetSpec(string Id, string Host, int Port, string Path);

internal sealed record RoutingTargetInput(string Id, string Host);

internal sealed record RoutingProbeItem(
    string Id,
    string Status,
    string? Outbound = null,
    string[]? Chain = null,
    string? Rule = null,
    string? Detail = null);

internal sealed record RoutingProbeResponse(long RuntimeEpoch, string? OverallStatus, RoutingProbeItem[] Results);

internal enum ProxyInboundKind { Http, Socks5 }

internal sealed record ProxyInboundEndpoint(ProxyInboundKind Kind, string Host, int Port);

internal sealed record InboundDiscoveryResult(ProxyInboundEndpoint? Endpoint, string? FailureStatus, string? Detail = null);

internal sealed record ClashConnectionMatch(string Outbound, string[] Chain, string Rule);

internal sealed class RoutingProbe : IDisposable
{
    internal const string StatusConfirmed = "confirmed";
    internal const string StatusUnconfirmed = "unconfirmed";
    internal const string StatusNoInbound = "noInbound";
    internal const string StatusProxyAuthRequired = "proxyAuthRequired";
    internal const string StatusCoreNotReady = "coreNotReady";
    internal const string StatusStaleEpoch = "staleEpoch";
    internal const string StatusCancelled = "cancelled";

    private const int MaxConcurrency = 4;
    internal const int MaxCustomTargets = 8;
    private const int MaxTargetIdLength = 64;
    private const int MaxTargetHostLength = 253;
    private static readonly TimeSpan ApiRequestTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TargetProbeTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ConnectionPollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ConnectionPollBudget = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan FallbackHttpTriggerDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PooledProxyLifetime = TimeSpan.FromSeconds(30);

    private static readonly JsonDocumentOptions SingBoxJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    internal static readonly RoutingTargetSpec[] DefaultTargets =
    [
        new("alibaba", "www.aliyun.com", 443, "/robots.txt"),
        new("bilibili", "www.bilibili.com", 443, "/robots.txt"),
        new("youtube", "www.youtube.com", 443, "/robots.txt"),
        new("google", "www.google.com", 443, "/robots.txt"),
        new("telegram", "telegram.org", 443, "/robots.txt"),
        new("cloudflare", "www.cloudflare.com", 443, "/cdn-cgi/trace"),
        new("chatgpt", "chatgpt.com", 443, "/robots.txt"),
        new("github", "github.com", 443, "/robots.txt")
    ];

    private static readonly Dictionary<string, RoutingTargetSpec> TargetLookup =
        DefaultTargets.ToDictionary(static t => t.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> DefaultPathByHost =
        DefaultTargets.ToDictionary(static t => t.Host, static t => t.Path, StringComparer.OrdinalIgnoreCase);

    private readonly SettingsStore _settings;
    private readonly CoreManager _core;
    private readonly HttpClient _apiClient;
    private readonly bool _ownsApiClient;
    private readonly RemoteCertificateValidationCallback? _tlsCertValidator;
    private readonly Lock _batchLock = new();

    private CancellationTokenSource? _activeBatchCts;
    private long _activeBatchEpoch = -1;
    private bool _disposed;

    public RoutingProbe(
        SettingsStore settings,
        CoreManager core,
        HttpClient? apiClient = null,
        RemoteCertificateValidationCallback? tlsCertValidator = null)
    {
        _settings = settings;
        _core = core;
        _tlsCertValidator = tlsCertValidator;
        _ownsApiClient = apiClient is null;
        _apiClient = apiClient ?? new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        });
        _core.StateChanged += OnCoreStateChanged;
    }

    public void CancelActiveBatch()
    {
        CancellationTokenSource? cts;
        lock (_batchLock)
        {
            cts = _activeBatchCts;
            _activeBatchCts = null;
        }

        CancelAndDispose(cts);
    }

    public async Task<RoutingProbeResponse> ProbeAsync(
        IReadOnlyList<string>? targetIds = null,
        long? expectedRuntimeEpoch = null,
        IReadOnlyList<RoutingTargetInput>? customTargets = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var targets = ResolveTargets(targetIds, customTargets);
        var snapshot = _core.GetSnapshot();
        var currentEpoch = snapshot.RuntimeEpoch;

        if (targets.Length == 0)
        {
            return new RoutingProbeResponse(currentEpoch, null, []);
        }

        if (expectedRuntimeEpoch.HasValue && expectedRuntimeEpoch.Value != currentEpoch)
        {
            return BuildUniformResponse(currentEpoch, targets, StatusStaleEpoch, StatusStaleEpoch);
        }

        if (snapshot.Status != CoreRuntimeStatus.Running
            || !string.Equals(snapshot.ApiStatus, "ready", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(snapshot.ApiUrl))
        {
            return BuildUniformResponse(currentEpoch, targets, StatusCoreNotReady, StatusCoreNotReady);
        }

        var batchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationTokenSource? previousCts;
        lock (_batchLock)
        {
            previousCts = _activeBatchCts;
            _activeBatchCts = batchCts;
            _activeBatchEpoch = currentEpoch;
        }

        CancelAndDispose(previousCts);

        try
        {
            var token = batchCts.Token;
            var profile = _settings.Current.GetProfile(snapshot.ActiveCore);
            var discovery = await DiscoverInboundAsync(
                snapshot.ActiveCore, snapshot.ApiUrl, snapshot.Secret, profile.ConfigPath, token).ConfigureAwait(false);

            if (!IsEpochCurrent(currentEpoch))
            {
                return BuildUniformResponse(_core.RuntimeEpoch, targets, StatusStaleEpoch, StatusStaleEpoch);
            }

            if (discovery.Endpoint is null)
            {
                var status = discovery.FailureStatus ?? StatusNoInbound;
                return BuildUniformResponse(currentEpoch, targets, status, status, discovery.Detail);
            }

            var results = new RoutingProbeItem[targets.Length];
            using var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
            using var connections = new SharedConnectionsSnapshot(_apiClient, snapshot.ApiUrl, snapshot.Secret);

            await Task.WhenAll(targets.Select(async (target, index) =>
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    results[index] = await ProbeTargetAsync(
                        discovery.Endpoint, connections, currentEpoch, target, token).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            })).ConfigureAwait(false);

            if (!IsEpochCurrent(currentEpoch))
            {
                return BuildUniformResponse(_core.RuntimeEpoch, targets, StatusStaleEpoch, StatusStaleEpoch);
            }

            var overallStatus = results.Length > 0 && results.All(static item => item.Status == StatusProxyAuthRequired)
                ? StatusProxyAuthRequired
                : null;
            return new RoutingProbeResponse(currentEpoch, overallStatus, results);
        }
        catch (OperationCanceledException)
        {
            var latestEpoch = _core.RuntimeEpoch;
            return latestEpoch != currentEpoch
                ? BuildUniformResponse(latestEpoch, targets, StatusStaleEpoch, StatusStaleEpoch)
                : BuildUniformResponse(currentEpoch, targets, StatusCancelled, StatusCancelled);
        }
        finally
        {
            lock (_batchLock)
            {
                if (ReferenceEquals(_activeBatchCts, batchCts))
                {
                    _activeBatchCts = null;
                }
            }

            batchCts.Dispose();
        }
    }

    internal static RoutingTargetSpec[] ResolveTargets(
        IReadOnlyList<string>? targetIds,
        IReadOnlyList<RoutingTargetInput>? customTargets = null)
    {
        if (customTargets is not null && customTargets.Count > 0)
        {
            var resolved = new List<RoutingTargetSpec>(Math.Min(customTargets.Count, MaxCustomTargets));
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in customTargets)
            {
                if (resolved.Count >= MaxCustomTargets) break;
                if (item is null) continue;
                var id = item.Id?.Trim();
                if (string.IsNullOrEmpty(id) || id.Length > MaxTargetIdLength || !seenIds.Add(id)) continue;
                if (!TryNormalizeProbeHost(item.Host, out var host)) continue;

                var path = DefaultPathByHost.TryGetValue(host, out var knownPath) ? knownPath : "/robots.txt";
                resolved.Add(new RoutingTargetSpec(id, host, 443, path));
            }

            return [.. resolved];
        }

        if (targetIds is null || targetIds.Count == 0) return DefaultTargets;

        var selected = new List<RoutingTargetSpec>(targetIds.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in targetIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            var trimmed = id.Trim();
            if (seen.Add(trimmed) && TargetLookup.TryGetValue(trimmed, out var spec))
            {
                selected.Add(spec);
            }
        }

        return selected.Count > 0 ? [.. selected] : DefaultTargets;
    }

    internal static bool TryNormalizeProbeHost(string? rawHost, out string normalizedHost)
    {
        normalizedHost = string.Empty;
        if (string.IsNullOrWhiteSpace(rawHost)) return false;

        var candidate = rawHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (candidate.Length == 0 || candidate.Length > MaxTargetHostLength) return false;
        if (candidate.Contains("://", StringComparison.Ordinal)
            || candidate.IndexOfAny(['/', '\\', '?', '#', '@', ':', ' ', '\t', '\r', '\n']) >= 0)
        {
            return false;
        }

        if (Uri.CheckHostName(candidate) != UriHostNameType.Dns) return false;
        if (string.Equals(candidate, "localhost", StringComparison.OrdinalIgnoreCase)
            || candidate.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Require at least one dot and valid LDH labels so malformed or single-word hostnames are rejected.
        var labels = candidate.Split('.');
        if (labels.Length < 2) return false;

        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63) return false;
            if (label[0] == '-' || label[^1] == '-') return false;
            foreach (var ch in label)
            {
                var isAsciiAlphaNum = (ch is >= 'a' and <= 'z') || (ch is >= '0' and <= '9');
                if (!isAsciiAlphaNum && ch != '-') return false;
            }
        }

        normalizedHost = candidate;
        return true;
    }

    internal async Task<InboundDiscoveryResult> DiscoverInboundAsync(
        CoreKind coreKind, string apiUrl, string secret, string? configPath, CancellationToken ct) =>
        coreKind == CoreKind.SingBox
            ? DiscoverSingBoxInboundFromFile(configPath)
            : await DiscoverMihomoInboundFromApiAsync(apiUrl, secret, ct).ConfigureAwait(false);

    internal async Task<InboundDiscoveryResult> DiscoverMihomoInboundFromApiAsync(string apiUrl, string secret, CancellationToken ct)
    {
        try
        {
            using var req = CreateApiRequest($"{apiUrl.TrimEnd('/')}/configs", secret);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ApiRequestTimeout);

            using var res = await _apiClient.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return new InboundDiscoveryResult(null, StatusNoInbound, $"configs_http_{(int)res.StatusCode}");
            }

            return ParseMihomoConfigsInbound(await res.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("routing", $"Failed to query mihomo /configs: {ex.Message}");
            return new InboundDiscoveryResult(null, StatusNoInbound, "configs_query_failed");
        }
    }

    internal static InboundDiscoveryResult ParseMihomoConfigsInbound(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new InboundDiscoveryResult(null, StatusNoInbound, "configs_empty");

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new InboundDiscoveryResult(null, StatusNoInbound, "configs_invalid");
            }

            var root = doc.RootElement;
            var connectHost = "127.0.0.1";
            if (root.TryGetProperty("allow-lan", out var allowLan)
                && allowLan.ValueKind == JsonValueKind.True
                && TryNormalizeLocalConnectHost(ReadStringProperty(root, "bind-address"), out var normalizedHost))
            {
                connectHost = normalizedHost;
            }

            if (TryReadPort(root, "mixed-port", out var mixedPort))
                return new InboundDiscoveryResult(new ProxyInboundEndpoint(ProxyInboundKind.Http, connectHost, mixedPort), null);
            if (TryReadPort(root, "port", out var httpPort))
                return new InboundDiscoveryResult(new ProxyInboundEndpoint(ProxyInboundKind.Http, connectHost, httpPort), null);
            if (TryReadPort(root, "socks-port", out var socksPort))
                return new InboundDiscoveryResult(new ProxyInboundEndpoint(ProxyInboundKind.Socks5, connectHost, socksPort), null);

            return new InboundDiscoveryResult(null, StatusNoInbound, "mihomo_no_local_port");
        }
        catch (JsonException)
        {
            return new InboundDiscoveryResult(null, StatusNoInbound, "configs_invalid");
        }
    }

    internal static InboundDiscoveryResult DiscoverSingBoxInboundFromFile(string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_config_missing");
        }

        try
        {
            return ParseSingBoxConfigInbound(File.ReadAllText(configPath));
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("routing", $"Failed to read sing-box config for inbound discovery: {ex.Message}");
            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_config_unreadable");
        }
    }

    internal static InboundDiscoveryResult ParseSingBoxConfigInbound(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_config_empty");

        try
        {
            using var doc = JsonDocument.Parse(json, SingBoxJsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("inbounds", out var inbounds)
                || inbounds.ValueKind != JsonValueKind.Array)
            {
                return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_no_inbounds");
            }

            ProxyInboundEndpoint? bestEndpoint = null;
            var bestPriority = int.MaxValue;
            var sawAuthProtected = false;

            foreach (var item in inbounds.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || IsDisabledInbound(item)) continue;
                if (!item.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String) continue;

                var (kind, priority) = typeProp.GetString() switch
                {
                    "mixed" => (ProxyInboundKind.Http, 0),
                    "http" => (ProxyInboundKind.Http, 1),
                    "socks" => (ProxyInboundKind.Socks5, 2),
                    _ => (ProxyInboundKind.Http, -1)
                };

                if (priority < 0 || !TryReadPort(item, "listen_port", out var port)) continue;
                var listenRaw = ReadStringProperty(item, "listen");
                if (!TryNormalizeLocalConnectHost(listenRaw, out var connectHost)) continue;

                if (HasNonEmptyUsersArray(item))
                {
                    sawAuthProtected = true;
                    continue;
                }

                if (priority < bestPriority)
                {
                    bestPriority = priority;
                    bestEndpoint = new ProxyInboundEndpoint(kind, connectHost, port);
                }
            }

            if (bestEndpoint is not null) return new InboundDiscoveryResult(bestEndpoint, null);
            if (sawAuthProtected) return new InboundDiscoveryResult(null, StatusProxyAuthRequired, "singbox_inbound_auth_required");
            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_no_local_proxy_inbound");
        }
        catch (JsonException)
        {
            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_config_invalid");
        }
    }

    internal static ClashConnectionMatch? MatchConnectionBySourcePort(string connectionsJson, int localSourcePort, string expectedHost)
    {
        if (string.IsNullOrWhiteSpace(connectionsJson) || localSourcePort is < 1 or > 65535) return null;

        try
        {
            using var doc = JsonDocument.Parse(connectionsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("connections", out var connections)
                || connections.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            ClashConnectionMatch? portOnlyFallback = null;
            foreach (var conn in connections.EnumerateArray())
            {
                if (conn.ValueKind != JsonValueKind.Object
                    || !conn.TryGetProperty("metadata", out var metadata)
                    || metadata.ValueKind != JsonValueKind.Object
                    || !TryReadPort(metadata, "sourcePort", out var sourcePort)
                    || sourcePort != localSourcePort)
                {
                    continue;
                }

                var sourceIp = ReadStringProperty(metadata, "sourceIP");
                if (!string.IsNullOrWhiteSpace(sourceIp)
                    && IPAddress.TryParse(sourceIp, out var parsedSourceIp)
                    && !IsLoopbackAddress(parsedSourceIp))
                {
                    continue;
                }

                var chain = ReadChains(conn);
                if (chain.Length == 0) continue;

                var match = new ClashConnectionMatch(chain[0], chain, FormatRule(conn));
                var host = ReadStringProperty(metadata, "host");
                var sniffHost = ReadStringProperty(metadata, "sniffHost");
                if (string.Equals(host, expectedHost, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(sniffHost, expectedHost, StringComparison.OrdinalIgnoreCase))
                {
                    return match;
                }

                portOnlyFallback ??= match;
            }

            return portOnlyFallback;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<RoutingProbeItem> ProbeTargetAsync(
        ProxyInboundEndpoint inbound,
        SharedConnectionsSnapshot connections,
        long expectedEpoch,
        RoutingTargetSpec target,
        CancellationToken ct)
    {
        using var targetCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        targetCts.CancelAfter(TargetProbeTimeout);
        var token = targetCts.Token;

        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var localPort = 0;
        ClashConnectionMatch? earlyMatch = null;
        var fallbackReleasedTcs = new TaskCompletionSource<(int Port, long ReleasedAtTick)>(TaskCreationOptions.RunContinuationsAsynchronously);

        var scheme = inbound.Kind == ProxyInboundKind.Socks5 ? "socks5" : "http";
        var proxyHost = inbound.Host.Contains(':', StringComparison.Ordinal) && !inbound.Host.StartsWith('[')
            ? $"[{inbound.Host}]"
            : inbound.Host;

        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            Proxy = new WebProxy($"{scheme}://{proxyHost}:{inbound.Port}"),
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = PooledProxyLifetime,
            ConnectCallback = async (context, connectCt) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint, connectCt).ConfigureAwait(false);
                    if (socket.LocalEndPoint is IPEndPoint localEndPoint && localEndPoint.Port > 0)
                    {
                        Volatile.Write(ref localPort, localEndPoint.Port);
                    }

                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            PlaintextStreamFilter = async (context, filterCt) =>
            {
                // .NET invokes PlaintextStreamFilter right after HTTP CONNECT / SOCKS5 + TLS handshake,
                // before writing HTTP bytes. Hold the open tunnel briefly so fast domestic DIRECT
                // connections are observed in /connections before the origin can close them.
                var port = Volatile.Read(ref localPort);
                if (port > 0)
                {
                    var establishedAtTick = Environment.TickCount64;
                    var earlyDeadline = establishedAtTick + (long)FallbackHttpTriggerDelay.TotalMilliseconds;

                    while (!filterCt.IsCancellationRequested)
                    {
                        if (!IsEpochCurrent(expectedEpoch))
                        {
                            throw new StaleEpochProbeException();
                        }

                        var match = await connections.MatchOnceAsync(port, target.Host, establishedAtTick, filterCt).ConfigureAwait(false);
                        if (match is not null)
                        {
                            Volatile.Write(ref earlyMatch, match);
                            throw new EarlyMatchFoundException();
                        }

                        if (Environment.TickCount64 >= earlyDeadline) break;
                        await Task.Delay(ConnectionPollInterval, filterCt).ConfigureAwait(false);
                    }
                }

                fallbackReleasedTcs.TrySetResult((port, Environment.TickCount64));
                return context.PlaintextStream;
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = _tlsCertValidator
            }
        };

        using var proxyClient = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        var requestUri = target.Port == 443
            ? $"https://{target.Host}{target.Path}"
            : $"https://{target.Host}:{target.Port}{target.Path}";

        using var request = new HttpRequestMessage(HttpMethod.Head, requestUri)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.TryAddWithoutValidation("User-Agent", "Dashboard-Probe/3");
        request.Headers.ConnectionClose = false;

        var sendTask = proxyClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestCts.Token);
        var fallbackPollTask = PollAfterFallbackReleaseAsync(
            fallbackReleasedTcs.Task, connections, target.Host, expectedEpoch, requestCts.Token);
        HttpResponseMessage? response = null;

        try
        {
            var winner = await Task.WhenAny(sendTask, fallbackPollTask).ConfigureAwait(false);
            ClashConnectionMatch? match;

            if (winner == fallbackPollTask)
            {
                match = await fallbackPollTask.ConfigureAwait(false);
                if (match is not null) return BuildConfirmedOrStale(target.Id, expectedEpoch, match);
                if (!IsEpochCurrent(expectedEpoch)) return new RoutingProbeItem(target.Id, StatusStaleEpoch);
                if (Volatile.Read(ref localPort) <= 0)
                {
                    return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: "local_port_unavailable");
                }

                return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: "connection_not_matched");
            }

            try
            {
                response = await sendTask.ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                {
                    return new RoutingProbeItem(target.Id, StatusProxyAuthRequired, Detail: "http_proxy_407");
                }

                match = fallbackReleasedTcs.Task.IsCompletedSuccessfully
                    ? await fallbackPollTask.ConfigureAwait(false)
                    : null;
            }
            catch (Exception ex) when (ContainsException<EarlyMatchFoundException>(ex) && Volatile.Read(ref earlyMatch) is { } found)
            {
                return BuildConfirmedOrStale(target.Id, expectedEpoch, found);
            }
            catch (Exception ex) when (ContainsException<StaleEpochProbeException>(ex))
            {
                return new RoutingProbeItem(target.Id, StatusStaleEpoch);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsProxyAuthFailure(ex))
            {
                return new RoutingProbeItem(target.Id, StatusProxyAuthRequired, Detail: ex.GetType().Name);
            }
            catch (Exception ex)
            {
                if (fallbackReleasedTcs.Task.IsCompletedSuccessfully)
                {
                    match = await fallbackPollTask.ConfigureAwait(false);
                    if (match is not null) return BuildConfirmedOrStale(target.Id, expectedEpoch, match);
                }

                HostLogger.Diagnostic("routing", $"Probe '{target.Id}' unconfirmed: {ex.GetType().Name}: {ex.Message}");
                return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: ex.GetType().Name);
            }

            if (!IsEpochCurrent(expectedEpoch)) return new RoutingProbeItem(target.Id, StatusStaleEpoch);
            if (Volatile.Read(ref localPort) <= 0)
            {
                return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: "local_port_unavailable");
            }

            return match is null
                ? new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: "connection_not_matched")
                : BuildConfirmedOrStale(target.Id, expectedEpoch, match);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: "probe_timeout");
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("routing", $"Probe '{target.Id}' unconfirmed: {ex.GetType().Name}: {ex.Message}");
            return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: ex.GetType().Name);
        }
        finally
        {
            response?.Dispose();
            requestCts.Cancel();
            if (!sendTask.IsCompleted)
            {
                try { (await sendTask.ConfigureAwait(false)).Dispose(); }
                catch { }
            }
            else if (sendTask.IsCompletedSuccessfully && response is null)
            {
                sendTask.Result.Dispose();
            }

            if (!fallbackPollTask.IsCompleted)
            {
                try { await fallbackPollTask.ConfigureAwait(false); }
                catch { }
            }
        }
    }

    private async Task<ClashConnectionMatch?> PollAfterFallbackReleaseAsync(
        Task<(int Port, long ReleasedAtTick)> releaseTask,
        SharedConnectionsSnapshot connections,
        string host,
        long expectedEpoch,
        CancellationToken ct)
    {
        var (port, releasedAtTick) = await releaseTask.WaitAsync(ct).ConfigureAwait(false);
        if (port <= 0) return null;

        var remainingMs = Math.Max(0L, (long)(ConnectionPollBudget - FallbackHttpTriggerDelay).TotalMilliseconds);
        var deadline = releasedAtTick + remainingMs;
        var minFetchedAtTick = releasedAtTick;

        while (!ct.IsCancellationRequested)
        {
            if (!IsEpochCurrent(expectedEpoch)) return null;

            var match = await connections.MatchOnceAsync(port, host, minFetchedAtTick, ct).ConfigureAwait(false);
            if (match is not null) return match;
            if (Environment.TickCount64 >= deadline) break;

            await Task.Delay(ConnectionPollInterval, ct).ConfigureAwait(false);
            minFetchedAtTick = Environment.TickCount64;
        }

        return null;
    }

    private static bool IsProxyAuthFailure(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException hre
                && (hre.StatusCode == HttpStatusCode.ProxyAuthenticationRequired
                    || (hre.HttpRequestError == HttpRequestError.ProxyTunnelError
                        && hre.Message.Contains("407", StringComparison.Ordinal))))
            {
                return true;
            }

            if (current.GetType().Name.Contains("Socks", StringComparison.OrdinalIgnoreCase)
                && (current.Message.Contains("auth", StringComparison.OrdinalIgnoreCase)
                    || current.Message.Contains("身份验证", StringComparison.Ordinal)
                    || current.Message.Contains("认证", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsException<T>(Exception ex) where T : Exception
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is T) return true;
        }

        return false;
    }

    private RoutingProbeItem BuildConfirmedOrStale(string targetId, long expectedEpoch, ClashConnectionMatch match) =>
        !IsEpochCurrent(expectedEpoch)
            ? new RoutingProbeItem(targetId, StatusStaleEpoch)
            : new RoutingProbeItem(
                targetId,
                StatusConfirmed,
                Outbound: match.Outbound,
                Chain: match.Chain,
                Rule: string.IsNullOrEmpty(match.Rule) ? null : match.Rule);

    private static bool IsLoopbackAddress(IPAddress ip) =>
        IPAddress.IsLoopback(ip) || (ip.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(ip.MapToIPv4()));

    private sealed class EarlyMatchFoundException : Exception;

    private sealed class StaleEpochProbeException : Exception;

    private static HttpRequestMessage CreateApiRequest(string url, string secret)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(secret) && AuthenticationHeaderValue.TryParse("Bearer " + secret, out var auth))
        {
            req.Headers.Authorization = auth;
        }

        return req;
    }

    private static bool TryReadPort(JsonElement obj, string propertyName, out int port)
    {
        port = 0;
        if (!obj.TryGetProperty(propertyName, out var prop)) return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var numericPort) && numericPort is >= 1 and <= 65535)
        {
            port = numericPort;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String
            && int.TryParse(prop.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPort)
            && parsedPort is >= 1 and <= 65535)
        {
            port = parsedPort;
            return true;
        }

        return false;
    }

    private static bool IsDisabledInbound(JsonElement item) =>
        (item.TryGetProperty("disabled", out var disabledProp) && disabledProp.ValueKind == JsonValueKind.True)
        || (item.TryGetProperty("enabled", out var enabledProp) && enabledProp.ValueKind == JsonValueKind.False);

    private static bool HasNonEmptyUsersArray(JsonElement item) =>
        item.TryGetProperty("users", out var usersProp)
        && usersProp.ValueKind == JsonValueKind.Array
        && usersProp.GetArrayLength() > 0;

    private static bool TryNormalizeLocalConnectHost(string? listen, out string connectHost)
    {
        if (string.IsNullOrWhiteSpace(listen))
        {
            connectHost = "127.0.0.1";
            return true;
        }

        var trimmed = listen.Trim();
        if (trimmed is "0.0.0.0" or "*" or "127.0.0.1" or "localhost")
        {
            connectHost = "127.0.0.1";
            return true;
        }

        if (trimmed is "::" or "0:0:0:0:0:0:0:0" or "::1" or "[::]" or "[::1]")
        {
            connectHost = "::1";
            return true;
        }

        if (IPAddress.TryParse(trimmed, out var ip)
            && (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)))
        {
            connectHost = ip.AddressFamily == AddressFamily.InterNetworkV6 ? "::1" : "127.0.0.1";
            return true;
        }

        connectHost = "";
        return false;
    }

    private static string[] ReadChains(JsonElement conn)
    {
        if (!conn.TryGetProperty("chains", out var chainsProp) || chainsProp.ValueKind != JsonValueKind.Array) return [];

        var list = new List<string>(chainsProp.GetArrayLength());
        foreach (var item in chainsProp.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value))
            {
                list.Add(value);
            }
        }

        return [.. list];
    }

    private static string FormatRule(JsonElement conn)
    {
        var rule = ReadStringProperty(conn, "rule");
        var payload = ReadStringProperty(conn, "rulePayload");
        return string.IsNullOrEmpty(rule) ? "" : (string.IsNullOrEmpty(payload) ? rule : $"{rule} ({payload})");
    }

    private static string ReadStringProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() ?? "" : "";

    private static RoutingProbeResponse BuildUniformResponse(
        long runtimeEpoch, RoutingTargetSpec[] targets, string overallStatus, string itemStatus, string? detail = null) =>
        new(runtimeEpoch, overallStatus, targets.Select(t => new RoutingProbeItem(t.Id, itemStatus, Detail: detail)).ToArray());

    private bool IsEpochCurrent(long expectedEpoch) => _core.RuntimeEpoch == expectedEpoch;

    internal async Task<RoutingProbeItem> ProbeTargetDirectForTestAsync(
        ProxyInboundEndpoint inbound, string apiUrl, string secret, RoutingTargetSpec target, CancellationToken ct)
    {
        using var connections = new SharedConnectionsSnapshot(_apiClient, apiUrl, secret);
        return await ProbeTargetAsync(inbound, connections, _core.RuntimeEpoch, target, ct).ConfigureAwait(false);
    }

    private void OnCoreStateChanged(object? sender, EventArgs e)
    {
        var shouldCancel = !_core.IsApiReady;
        if (!shouldCancel)
        {
            var epoch = _core.RuntimeEpoch;
            lock (_batchLock)
            {
                shouldCancel = _activeBatchCts is not null && _activeBatchEpoch != epoch;
            }
        }

        if (shouldCancel) CancelActiveBatch();
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch { }
        cts.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _core.StateChanged -= OnCoreStateChanged;
        CancelActiveBatch();
        if (_ownsApiClient) _apiClient.Dispose();
    }

    private sealed class SharedConnectionsSnapshot(HttpClient apiClient, string apiUrl, string secret) : IDisposable
    {
        private const long MinRefreshMs = 35;

        private readonly SemaphoreSlim _fetchGate = new(1, 1);
        private readonly string _endpoint = $"{apiUrl.TrimEnd('/')}/connections";
        private long _fetchedAtTick;
        private string? _cachedJson;

        public async Task<ClashConnectionMatch?> MatchOnceAsync(int localPort, string host, long minFetchedAtTick, CancellationToken ct)
        {
            var json = await GetJsonAsync(minFetchedAtTick, ct).ConfigureAwait(false);
            return json is null ? null : MatchConnectionBySourcePort(json, localPort, host);
        }

        private async Task<string?> GetJsonAsync(long minFetchedAtTick, CancellationToken ct)
        {
            if (TryReadFresh(minFetchedAtTick, out var cached)) return cached;

            await _fetchGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (TryReadFresh(minFetchedAtTick, out cached)) return cached;

                try
                {
                    var requestStartedAt = Environment.TickCount64;
                    using var req = CreateApiRequest(_endpoint, secret);
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    attemptCts.CancelAfter(ApiRequestTimeout);

                    using var res = await apiClient.SendAsync(req, attemptCts.Token).ConfigureAwait(false);
                    if (!res.IsSuccessStatusCode) return null;

                    var json = await res.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);
                    Volatile.Write(ref _cachedJson, json);
                    Volatile.Write(ref _fetchedAtTick, requestStartedAt);
                    return json;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    return null;
                }
            }
            finally
            {
                _fetchGate.Release();
            }
        }

        private bool TryReadFresh(long minFetchedAtTick, out string? json)
        {
            var snapshot = Volatile.Read(ref _cachedJson);
            var fetchedAt = Volatile.Read(ref _fetchedAtTick);
            if (snapshot is not null
                && fetchedAt >= minFetchedAtTick
                && Environment.TickCount64 - fetchedAt < MinRefreshMs)
            {
                json = snapshot;
                return true;
            }

            json = null;
            return false;
        }

        public void Dispose() => _fetchGate.Dispose();
    }
}
