using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using Dashboard.Core;

namespace Dashboard.Diagnostics;

internal sealed record RoutingTargetSpec(string Id, string Host, int Port, string Path);

internal sealed record RoutingProbeItem(
    string Id,
    string Status,
    string? Outbound = null,
    string[]? Chain = null,
    string? Rule = null,
    string? Detail = null);

internal sealed record RoutingProbeResponse(
    long RuntimeEpoch,
    string? OverallStatus,
    RoutingProbeItem[] Results);

internal enum ProxyInboundKind
{
    Http,
    Socks5
}

internal sealed record ProxyInboundEndpoint(
    ProxyInboundKind Kind,
    string Host,
    int Port);

internal sealed record InboundDiscoveryResult(
    ProxyInboundEndpoint? Endpoint,
    string? FailureStatus,
    string? Detail = null);

internal sealed record ClashConnectionMatch(
    string Outbound,
    string[] Chain,
    string Rule);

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
    private static readonly TimeSpan ApiRequestTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TargetProbeTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ConnectionPollInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan ConnectionPollBudget = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan KeepAliveGraceDelay = TimeSpan.FromMilliseconds(150);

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
        if (apiClient is not null)
        {
            _apiClient = apiClient;
            _ownsApiClient = false;
        }
        else
        {
            _apiClient = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.None,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            });
            _ownsApiClient = true;
        }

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
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var targets = ResolveTargets(targetIds);
        var snapshot = _core.GetSnapshot();
        var currentEpoch = snapshot.RuntimeEpoch;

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
                snapshot.ActiveCore,
                snapshot.ApiUrl,
                snapshot.Secret,
                profile.ConfigPath,
                token).ConfigureAwait(false);

            if (!IsEpochCurrent(currentEpoch))
            {
                return BuildUniformResponse(_core.GetSnapshot().RuntimeEpoch, targets, StatusStaleEpoch, StatusStaleEpoch);
            }

            if (discovery.Endpoint is null)
            {
                var status = discovery.FailureStatus ?? StatusNoInbound;
                return BuildUniformResponse(currentEpoch, targets, status, status, discovery.Detail);
            }

            var results = new RoutingProbeItem[targets.Length];
            using var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
            var tasks = new Task[targets.Length];

            for (var i = 0; i < targets.Length; i++)
            {
                var index = i;
                var target = targets[index];
                tasks[index] = Task.Run(async () =>
                {
                    await gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        results[index] = await ProbeTargetAsync(
                            discovery.Endpoint,
                            snapshot.ApiUrl,
                            snapshot.Secret,
                            currentEpoch,
                            target,
                            token).ConfigureAwait(false);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, token);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            if (!IsEpochCurrent(currentEpoch))
            {
                return BuildUniformResponse(_core.GetSnapshot().RuntimeEpoch, targets, StatusStaleEpoch, StatusStaleEpoch);
            }

            var overallStatus = results.Length > 0
                && results.All(static item => item.Status == StatusProxyAuthRequired)
                ? StatusProxyAuthRequired
                : null;

            return new RoutingProbeResponse(currentEpoch, overallStatus, results);
        }
        catch (OperationCanceledException)
        {
            var latestEpoch = _core.GetSnapshot().RuntimeEpoch;
            if (latestEpoch != currentEpoch)
            {
                return BuildUniformResponse(latestEpoch, targets, StatusStaleEpoch, StatusStaleEpoch);
            }

            return BuildUniformResponse(currentEpoch, targets, StatusCancelled, StatusCancelled);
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

    internal static RoutingTargetSpec[] ResolveTargets(IReadOnlyList<string>? targetIds)
    {
        if (targetIds is null || targetIds.Count == 0)
        {
            return DefaultTargets;
        }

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

    internal async Task<InboundDiscoveryResult> DiscoverInboundAsync(
        CoreKind coreKind,
        string apiUrl,
        string secret,
        string? configPath,
        CancellationToken ct)
    {
        if (coreKind == CoreKind.SingBox)
        {
            return DiscoverSingBoxInboundFromFile(configPath);
        }

        return await DiscoverMihomoInboundFromApiAsync(apiUrl, secret, ct).ConfigureAwait(false);
    }

    internal async Task<InboundDiscoveryResult> DiscoverMihomoInboundFromApiAsync(
        string apiUrl,
        string secret,
        CancellationToken ct)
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

            var json = await res.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return ParseMihomoConfigsInbound(json);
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
        if (string.IsNullOrWhiteSpace(json))
        {
            return new InboundDiscoveryResult(null, StatusNoInbound, "configs_empty");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new InboundDiscoveryResult(null, StatusNoInbound, "configs_invalid");
            }

            var root = doc.RootElement;
            if (TryReadPort(root, "mixed-port", out var mixedPort))
            {
                return new InboundDiscoveryResult(new ProxyInboundEndpoint(ProxyInboundKind.Http, "127.0.0.1", mixedPort), null);
            }

            if (TryReadPort(root, "port", out var httpPort))
            {
                return new InboundDiscoveryResult(new ProxyInboundEndpoint(ProxyInboundKind.Http, "127.0.0.1", httpPort), null);
            }

            if (TryReadPort(root, "socks-port", out var socksPort))
            {
                return new InboundDiscoveryResult(new ProxyInboundEndpoint(ProxyInboundKind.Socks5, "127.0.0.1", socksPort), null);
            }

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
            var json = File.ReadAllText(configPath);
            return ParseSingBoxConfigInbound(json);
        }
        catch (Exception ex)
        {
            HostLogger.Diagnostic("routing", $"Failed to read sing-box config for inbound discovery: {ex.Message}");
            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_config_unreadable");
        }
    }

    internal static InboundDiscoveryResult ParseSingBoxConfigInbound(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_config_empty");
        }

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
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (IsDisabledInbound(item)) continue;

                if (!item.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var type = typeProp.GetString();
                var (kind, priority) = type switch
                {
                    "mixed" => (ProxyInboundKind.Http, 0),
                    "http" => (ProxyInboundKind.Http, 1),
                    "socks" => (ProxyInboundKind.Socks5, 2),
                    _ => (ProxyInboundKind.Http, -1)
                };

                if (priority < 0) continue;

                if (!TryReadPort(item, "listen_port", out var port)) continue;

                var listenRaw = item.TryGetProperty("listen", out var listenProp) && listenProp.ValueKind == JsonValueKind.String
                    ? listenProp.GetString()
                    : null;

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

            if (bestEndpoint is not null)
            {
                return new InboundDiscoveryResult(bestEndpoint, null);
            }

            if (sawAuthProtected)
            {
                return new InboundDiscoveryResult(null, StatusProxyAuthRequired, "singbox_inbound_auth_required");
            }

            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_no_local_proxy_inbound");
        }
        catch (JsonException)
        {
            return new InboundDiscoveryResult(null, StatusNoInbound, "singbox_config_invalid");
        }
    }

    internal static ClashConnectionMatch? MatchConnectionBySourcePort(
        string connectionsJson,
        int localSourcePort,
        string expectedHost)
    {
        if (string.IsNullOrWhiteSpace(connectionsJson) || localSourcePort is < 1 or > 65535)
        {
            return null;
        }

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
                    || metadata.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!TryReadPortValue(metadata, "sourcePort", out var sourcePort)
                    || sourcePort != localSourcePort)
                {
                    continue;
                }

                var chain = ReadChains(conn);
                if (chain.Length == 0) continue;

                var outbound = chain[0];
                var rule = FormatRule(conn);
                var match = new ClashConnectionMatch(outbound, chain, rule);

                var host = ReadStringProperty(metadata, "host");
                if (!string.IsNullOrEmpty(host)
                    && string.Equals(host, expectedHost, StringComparison.OrdinalIgnoreCase))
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

    internal async Task<RoutingProbeItem> ProbeTargetAsync(
        ProxyInboundEndpoint inbound,
        string apiUrl,
        string secret,
        long expectedEpoch,
        RoutingTargetSpec target,
        CancellationToken ct)
    {
        using var targetCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        targetCts.CancelAfter(TargetProbeTimeout);
        var token = targetCts.Token;

        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(inbound.Host, inbound.Port, token).ConfigureAwait(false);
            if (tcp.Client.LocalEndPoint is not IPEndPoint localEndPoint || localEndPoint.Port <= 0)
            {
                return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: "local_port_unavailable");
            }

            var localPort = localEndPoint.Port;
            var networkStream = tcp.GetStream();

            var tunnelError = inbound.Kind == ProxyInboundKind.Http
                ? await EstablishHttpConnectTunnelAsync(networkStream, target.Host, target.Port, token).ConfigureAwait(false)
                : await EstablishSocks5TunnelAsync(networkStream, target.Host, target.Port, token).ConfigureAwait(false);

            if (tunnelError is not null)
            {
                return new RoutingProbeItem(target.Id, tunnelError.Status, Detail: tunnelError.Detail);
            }

            await using var ssl = new SslStream(
                networkStream,
                leaveInnerStreamOpen: true,
                _tlsCertValidator);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = target.Host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, token).ConfigureAwait(false);

            // Send a tiny HTTP/1.1 HEAD request so the connection stays active long enough for /connections lookup.
            var requestBytes = Encoding.ASCII.GetBytes(
                $"HEAD {target.Path} HTTP/1.1\r\nHost: {target.Host}\r\nUser-Agent: Dashboard-Probe/3\r\nConnection: keep-alive\r\n\r\n");
            await ssl.WriteAsync(requestBytes, token).ConfigureAwait(false);
            await ssl.FlushAsync(token).ConfigureAwait(false);

            var match = await PollForConnectionMatchAsync(
                apiUrl,
                secret,
                localPort,
                target.Host,
                expectedEpoch,
                token).ConfigureAwait(false);

            // Keep socket open briefly only if not yet matched; once matched, close immediately.
            if (match is null)
            {
                try { await Task.Delay(KeepAliveGraceDelay, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

                match = await QueryConnectionMatchOnceAsync(apiUrl, secret, localPort, target.Host, token).ConfigureAwait(false);
            }

            if (!IsEpochCurrent(expectedEpoch))
            {
                return new RoutingProbeItem(target.Id, StatusStaleEpoch);
            }

            if (match is null)
            {
                return new RoutingProbeItem(target.Id, StatusUnconfirmed, Detail: "connection_not_matched");
            }

            return new RoutingProbeItem(
                target.Id,
                StatusConfirmed,
                Outbound: match.Outbound,
                Chain: match.Chain,
                Rule: string.IsNullOrEmpty(match.Rule) ? null : match.Rule);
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
    }

    private async Task<ClashConnectionMatch?> PollForConnectionMatchAsync(
        string apiUrl,
        string secret,
        int localPort,
        string host,
        long expectedEpoch,
        CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + (long)ConnectionPollBudget.TotalMilliseconds;
        while (!ct.IsCancellationRequested)
        {
            if (!IsEpochCurrent(expectedEpoch)) return null;

            var match = await QueryConnectionMatchOnceAsync(apiUrl, secret, localPort, host, ct).ConfigureAwait(false);
            if (match is not null)
            {
                return match;
            }

            if (Environment.TickCount64 >= deadline)
            {
                break;
            }

            await Task.Delay(ConnectionPollInterval, ct).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<ClashConnectionMatch?> QueryConnectionMatchOnceAsync(
        string apiUrl,
        string secret,
        int localPort,
        string host,
        CancellationToken ct)
    {
        try
        {
            using var req = CreateApiRequest($"{apiUrl.TrimEnd('/')}/connections", secret);
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(ApiRequestTimeout);

            using var res = await _apiClient.SendAsync(req, attemptCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;

            var json = await res.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);
            return MatchConnectionBySourcePort(json, localPort, host);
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

    private sealed record TunnelFailure(string Status, string Detail);

    private static async Task<TunnelFailure?> EstablishHttpConnectTunnelAsync(
        Stream stream,
        string host,
        int port,
        CancellationToken ct)
    {
        var connectReq = Encoding.ASCII.GetBytes(
            $"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\nProxy-Connection: keep-alive\r\n\r\n");
        await stream.WriteAsync(connectReq, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var headerText = await ReadHttpResponseHeadersAsync(stream, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(headerText))
        {
            return new TunnelFailure(StatusUnconfirmed, "http_proxy_eof");
        }

        var lineEnd = headerText.IndexOf('\n');
        var statusLine = (lineEnd >= 0 ? headerText[..lineEnd] : headerText).Trim();
        var parts = statusLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var statusCode))
        {
            return new TunnelFailure(StatusUnconfirmed, "http_proxy_invalid_response");
        }

        if (statusCode == 407)
        {
            return new TunnelFailure(StatusProxyAuthRequired, "http_proxy_407");
        }

        if (statusCode is < 200 or >= 300)
        {
            return new TunnelFailure(StatusUnconfirmed, $"http_proxy_{statusCode}");
        }

        return null;
    }

    private static async Task<string> ReadHttpResponseHeadersAsync(Stream stream, CancellationToken ct)
    {
        const int maxHeaderBytes = 8192;
        var buffer = ArrayPool<byte>.Shared.Rent(maxHeaderBytes);
        try
        {
            var total = 0;
            while (total < maxHeaderBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, 1), ct).ConfigureAwait(false);
                if (read == 0) break;
                total += read;

                if (total >= 4
                    && buffer[total - 4] == '\r'
                    && buffer[total - 3] == '\n'
                    && buffer[total - 2] == '\r'
                    && buffer[total - 1] == '\n')
                {
                    break;
                }
            }

            return total == 0 ? "" : Encoding.ASCII.GetString(buffer, 0, total);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<TunnelFailure?> EstablishSocks5TunnelAsync(
        Stream stream,
        string host,
        int port,
        CancellationToken ct)
    {
        // Greeting: VER=5, NMETHODS=1, METHOD=0x00 (No Authentication)
        ReadOnlyMemory<byte> greeting = new byte[] { 0x05, 0x01, 0x00 };
        await stream.WriteAsync(greeting, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var methodReply = new byte[2];
        if (!await ReadExactAsync(stream, methodReply, ct).ConfigureAwait(false))
        {
            return new TunnelFailure(StatusUnconfirmed, "socks5_greeting_eof");
        }

        if (methodReply[0] != 0x05)
        {
            return new TunnelFailure(StatusUnconfirmed, "socks5_invalid_version");
        }

        if (methodReply[1] == 0xFF)
        {
            return new TunnelFailure(StatusProxyAuthRequired, "socks5_auth_required");
        }

        if (methodReply[1] != 0x00)
        {
            return new TunnelFailure(StatusProxyAuthRequired, $"socks5_method_{methodReply[1]}");
        }

        var hostBytes = Encoding.ASCII.GetBytes(host);
        if (hostBytes.Length is 0 or > 255)
        {
            return new TunnelFailure(StatusUnconfirmed, "socks5_host_invalid");
        }

        var request = new byte[4 + 1 + hostBytes.Length + 2];
        request[0] = 0x05; // VER
        request[1] = 0x01; // CONNECT
        request[2] = 0x00; // RSV
        request[3] = 0x03; // DOMAINNAME
        request[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(request, 5);
        request[^2] = (byte)(port >> 8);
        request[^1] = (byte)(port & 0xFF);

        await stream.WriteAsync(request, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var replyHead = new byte[4];
        if (!await ReadExactAsync(stream, replyHead, ct).ConfigureAwait(false))
        {
            return new TunnelFailure(StatusUnconfirmed, "socks5_connect_eof");
        }

        if (replyHead[0] != 0x05 || replyHead[1] != 0x00)
        {
            return new TunnelFailure(StatusUnconfirmed, $"socks5_rep_{replyHead[1]}");
        }

        var remaining = replyHead[3] switch
        {
            0x01 => 4 + 2, // IPv4 + port
            0x04 => 16 + 2, // IPv6 + port
            0x03 => -1, // Domain length-prefixed + port
            _ => -2
        };

        if (remaining == -2)
        {
            return new TunnelFailure(StatusUnconfirmed, "socks5_atyp_invalid");
        }

        if (remaining == -1)
        {
            var lenBuf = new byte[1];
            if (!await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false))
            {
                return new TunnelFailure(StatusUnconfirmed, "socks5_domain_eof");
            }

            remaining = lenBuf[0] + 2;
        }

        var addrTail = new byte[remaining];
        if (!await ReadExactAsync(stream, addrTail, ct).ConfigureAwait(false))
        {
            return new TunnelFailure(StatusUnconfirmed, "socks5_tail_eof");
        }

        return null;
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }

        return true;
    }

    private static HttpRequestMessage CreateApiRequest(string url, string secret)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(secret)
            && AuthenticationHeaderValue.TryParse("Bearer " + secret, out var auth))
        {
            req.Headers.Authorization = auth;
        }

        return req;
    }

    private static bool TryReadPort(JsonElement obj, string propertyName, out int port)
    {
        port = 0;
        if (!obj.TryGetProperty(propertyName, out var prop)) return false;
        return TryParsePortElement(prop, out port);
    }

    private static bool TryReadPortValue(JsonElement obj, string propertyName, out int port)
    {
        port = 0;
        if (!obj.TryGetProperty(propertyName, out var prop)) return false;
        return TryParsePortElement(prop, out port);
    }

    private static bool TryParsePortElement(JsonElement prop, out int port)
    {
        port = 0;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var numericPort))
        {
            if (numericPort is >= 1 and <= 65535)
            {
                port = numericPort;
                return true;
            }

            return false;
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

    private static bool IsDisabledInbound(JsonElement item)
    {
        if (item.TryGetProperty("disabled", out var disabledProp)
            && disabledProp.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        if (item.TryGetProperty("enabled", out var enabledProp)
            && enabledProp.ValueKind == JsonValueKind.False)
        {
            return true;
        }

        return false;
    }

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

        if (IPAddress.TryParse(trimmed, out var ip))
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any))
            {
                connectHost = ip.AddressFamily == AddressFamily.InterNetworkV6 ? "::1" : "127.0.0.1";
                return true;
            }

            if (ip.Equals(IPAddress.IPv6Any))
            {
                connectHost = "::1";
                return true;
            }
        }

        connectHost = "";
        return false;
    }

    private static string[] ReadChains(JsonElement conn)
    {
        if (!conn.TryGetProperty("chains", out var chainsProp) || chainsProp.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<string>(chainsProp.GetArrayLength());
        foreach (var item in chainsProp.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    list.Add(value);
                }
            }
        }

        return [.. list];
    }

    private static string FormatRule(JsonElement conn)
    {
        var rule = ReadStringProperty(conn, "rule");
        var payload = ReadStringProperty(conn, "rulePayload");
        if (string.IsNullOrEmpty(rule)) return "";
        return string.IsNullOrEmpty(payload) ? rule : $"{rule} ({payload})";
    }

    private static string ReadStringProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? ""
            : "";

    private static RoutingProbeResponse BuildUniformResponse(
        long runtimeEpoch,
        RoutingTargetSpec[] targets,
        string overallStatus,
        string itemStatus,
        string? detail = null) =>
        new(
            runtimeEpoch,
            overallStatus,
            targets.Select(t => new RoutingProbeItem(t.Id, itemStatus, Detail: detail)).ToArray());

    private bool IsEpochCurrent(long expectedEpoch) => _core.GetSnapshot().RuntimeEpoch == expectedEpoch;

    internal async Task<RoutingProbeItem> ProbeTargetDirectForTestAsync(
        ProxyInboundEndpoint inbound,
        string apiUrl,
        string secret,
        RoutingTargetSpec target,
        CancellationToken ct) =>
        await ProbeTargetAsync(inbound, apiUrl, secret, _core.GetSnapshot().RuntimeEpoch, target, ct).ConfigureAwait(false);

    private void OnCoreStateChanged(object? sender, EventArgs e)
    {
        var snap = _core.GetSnapshot();
        var shouldCancel = snap.Status != CoreRuntimeStatus.Running
            || !string.Equals(snap.ApiStatus, "ready", StringComparison.Ordinal);

        if (!shouldCancel)
        {
            lock (_batchLock)
            {
                shouldCancel = _activeBatchCts is not null && _activeBatchEpoch != snap.RuntimeEpoch;
            }
        }

        if (shouldCancel)
        {
            CancelActiveBatch();
        }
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
        if (_ownsApiClient)
        {
            _apiClient.Dispose();
        }
    }
}
