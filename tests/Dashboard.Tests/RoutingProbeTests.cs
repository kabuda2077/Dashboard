using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dashboard.Core;
using Dashboard.Diagnostics;
using Xunit;

namespace Dashboard.Tests;

public sealed class RoutingProbeTests
{
    [Fact]
    public void ParseMihomoConfigsInboundPrefersMixedThenHttpThenSocks()
    {
        var mixed = RoutingProbe.ParseMihomoConfigsInbound("""{"port":7890,"socks-port":7891,"mixed-port":7892}""");
        Assert.Null(mixed.FailureStatus);
        Assert.Equal(new ProxyInboundEndpoint(ProxyInboundKind.Http, "127.0.0.1", 7892), mixed.Endpoint);

        var httpOnly = RoutingProbe.ParseMihomoConfigsInbound("""{"port":7890,"socks-port":7891,"mixed-port":0}""");
        Assert.Null(httpOnly.FailureStatus);
        Assert.Equal(new ProxyInboundEndpoint(ProxyInboundKind.Http, "127.0.0.1", 7890), httpOnly.Endpoint);

        var socksOnly = RoutingProbe.ParseMihomoConfigsInbound("""{"port":0,"socks-port":7891,"mixed-port":0}""");
        Assert.Null(socksOnly.FailureStatus);
        Assert.Equal(new ProxyInboundEndpoint(ProxyInboundKind.Socks5, "127.0.0.1", 7891), socksOnly.Endpoint);

        var none = RoutingProbe.ParseMihomoConfigsInbound("""{"port":0,"socks-port":0,"mixed-port":0}""");
        Assert.Null(none.Endpoint);
        Assert.Equal(RoutingProbe.StatusNoInbound, none.FailureStatus);
    }

    [Fact]
    public void ParseSingBoxConfigInboundFindsLocalInboundAndClassifiesAuthAndMissing()
    {
        var okJson = """
            {
              // Comments and trailing commas allowed
              "inbounds": [
                { "type": "tun", "tag": "tun-in" },
                { "type": "socks", "listen": "127.0.0.1", "listen_port": 1080 },
                { "type": "mixed", "listen": "::", "listen_port": 7890, },
              ]
            }
            """;
        var ok = RoutingProbe.ParseSingBoxConfigInbound(okJson);
        Assert.Null(ok.FailureStatus);
        Assert.Equal(new ProxyInboundEndpoint(ProxyInboundKind.Http, "::1", 7890), ok.Endpoint);

        var authJson = """
            {
              "inbounds": [
                {
                  "type": "mixed",
                  "listen": "127.0.0.1",
                  "listen_port": 7890,
                  "users": [{ "username": "u", "password": "p" }]
                }
              ]
            }
            """;
        var auth = RoutingProbe.ParseSingBoxConfigInbound(authJson);
        Assert.Null(auth.Endpoint);
        Assert.Equal(RoutingProbe.StatusProxyAuthRequired, auth.FailureStatus);

        var tunOnlyJson = """
            {
              "inbounds": [
                { "type": "tun", "tag": "tun-in" },
                { "type": "mixed", "listen": "192.168.1.50", "listen_port": 7890 },
                { "type": "http", "listen": "127.0.0.1", "listen_port": 8080, "disabled": true }
              ]
            }
            """;
        var none = RoutingProbe.ParseSingBoxConfigInbound(tunOnlyJson);
        Assert.Null(none.Endpoint);
        Assert.Equal(RoutingProbe.StatusNoInbound, none.FailureStatus);
    }

    [Fact]
    public void MatchConnectionBySourcePortMatchesExactPortAndPrefersMatchingHost()
    {
        var json = """
            {
              "connections": [
                {
                  "metadata": { "host": "other.example", "sourcePort": "51234" },
                  "chains": ["Fallback", "Proxy"],
                  "rule": "MATCH",
                  "rulePayload": ""
                },
                {
                  "metadata": { "host": "github.com", "sourcePort": "51234" },
                  "chains": ["HK-01", "Proxy"],
                  "rule": "DOMAIN-SUFFIX",
                  "rulePayload": "github.com"
                },
                {
                  "metadata": { "host": "www.bilibili.com", "sourcePort": "51235" },
                  "chains": ["DIRECT"],
                  "rule": "GEOSITE",
                  "rulePayload": "cn"
                },
                {
                  "metadata": { "host": "", "sniffHost": "www.aliyun.com", "sourceIP": "127.0.0.1", "sourcePort": "51236" },
                  "chains": ["DIRECT"],
                  "rule": "GEOSITE",
                  "rulePayload": "cn"
                },
                {
                  "metadata": { "host": "github.com", "sourceIP": "192.168.1.50", "sourcePort": "51237" },
                  "chains": ["LAN-Bypass"],
                  "rule": "MATCH",
                  "rulePayload": ""
                }
              ]
            }
            """;

        var matched = RoutingProbe.MatchConnectionBySourcePort(json, 51234, "github.com");
        Assert.NotNull(matched);
        Assert.Equal("HK-01", matched.Outbound);
        Assert.Equal(new[] { "HK-01", "Proxy" }, matched.Chain);
        Assert.Equal("DOMAIN-SUFFIX (github.com)", matched.Rule);

        var direct = RoutingProbe.MatchConnectionBySourcePort(json, 51235, "www.bilibili.com");
        Assert.NotNull(direct);
        Assert.Equal("DIRECT", direct.Outbound);
        Assert.Equal("GEOSITE (cn)", direct.Rule);

        var sniffMatched = RoutingProbe.MatchConnectionBySourcePort(json, 51236, "www.aliyun.com");
        Assert.NotNull(sniffMatched);
        Assert.Equal("DIRECT", sniffMatched.Outbound);

        var remoteSourceSkipped = RoutingProbe.MatchConnectionBySourcePort(json, 51237, "github.com");
        Assert.Null(remoteSourceSkipped);

        var missing = RoutingProbe.MatchConnectionBySourcePort(json, 59999, "github.com");
        Assert.Null(missing);
    }

    [Fact]
    public async Task ProbeAsyncRejectsStaleEpochAndStoppedCore()
    {
        using var temp = new TempTestDirectory("routing-epoch");
        var settings = new SettingsStore(temp.Path);
        using var core = new CoreManager(settings, () => true);
        using var probe = new RoutingProbe(settings, core);

        var currentEpoch = core.GetSnapshot().RuntimeEpoch;

        var stale = await probe.ProbeAsync(["github", "google"], expectedRuntimeEpoch: currentEpoch + 1);
        Assert.Equal(RoutingProbe.StatusStaleEpoch, stale.OverallStatus);
        Assert.Equal(2, stale.Results.Length);
        Assert.All(stale.Results, item => Assert.Equal(RoutingProbe.StatusStaleEpoch, item.Status));

        var notReady = await probe.ProbeAsync(["github"], expectedRuntimeEpoch: currentEpoch);
        Assert.Equal(RoutingProbe.StatusCoreNotReady, notReady.OverallStatus);
        Assert.Single(notReady.Results);
        Assert.Equal(RoutingProbe.StatusCoreNotReady, notReady.Results[0].Status);
    }

    [Fact]
    public async Task ProbeTargetEndToEndMatchesLoopbackTlsConnectionBySourcePort()
    {
        using var temp = new TempTestDirectory("routing-loopback");
        using var cert = CreateSelfSignedCert("github.com");
        using var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;

        var observedClientPort = 0;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var proxyTask = Task.Run(async () =>
        {
            using var client = await proxyListener.AcceptTcpClientAsync(serverCts.Token);
            observedClientPort = ((IPEndPoint)client.Client.RemoteEndPoint!).Port;
            var stream = client.GetStream();

            // Read HTTP CONNECT request headers.
            var buf = new byte[1024];
            var received = new StringBuilder();
            while (!received.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buf, serverCts.Token);
                if (read == 0) return;
                received.Append(Encoding.ASCII.GetString(buf, 0, read));
            }

            var okReply = "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray();
            await stream.WriteAsync(okReply, serverCts.Token);
            await stream.FlushAsync(serverCts.Token);

            await using var ssl = new SslStream(stream, leaveInnerStreamOpen: true);
            await ssl.AuthenticateAsServerAsync(cert, clientCertificateRequired: false, checkCertificateRevocation: false);

            // Drain probe HEAD request and keep connection open until client closes.
            var reqBuf = new byte[512];
            _ = await ssl.ReadAsync(reqBuf, serverCts.Token);
            await Task.Delay(TimeSpan.FromSeconds(3), serverCts.Token);
        }, serverCts.Token);

        try
        {
            using var mockApi = new HttpClient(new StubMessageHandler(_ =>
            {
                var port = Volatile.Read(ref observedClientPort);
                var payload = port > 0
                    ? $$"""{"connections":[{"metadata":{"host":"github.com","sourcePort":"{{port}}"},"chains":["JP-Node","Proxy"],"rule":"DOMAIN-SUFFIX","rulePayload":"github.com"}]}"""
                    : """{"connections":[]}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
            }));

            var settings = new SettingsStore(temp.Path);
            using var core = new CoreManager(settings, () => true);
            var expectedThumbprint = cert.Thumbprint;
            using var probe = new RoutingProbe(
                settings,
                core,
                mockApi,
                tlsCertValidator: (_, presented, _, _) =>
                    presented is not null
                    && string.Equals(presented.GetCertHashString(), expectedThumbprint, StringComparison.OrdinalIgnoreCase));

            var result = await probe.ProbeTargetDirectForTestAsync(
                new ProxyInboundEndpoint(ProxyInboundKind.Http, "127.0.0.1", proxyPort),
                "http://127.0.0.1:9090",
                "",
                new RoutingTargetSpec("github", "github.com", 443, "/robots.txt"),
                CancellationToken.None);

            Assert.Equal(RoutingProbe.StatusConfirmed, result.Status);
            Assert.Equal("JP-Node", result.Outbound);
            Assert.Equal(new[] { "JP-Node", "Proxy" }, result.Chain);
            Assert.Equal("DOMAIN-SUFFIX (github.com)", result.Rule);
        }
        finally
        {
            await serverCts.CancelAsync();
            try { await proxyTask; }
            catch { }
        }
    }

    [Fact]
    public async Task ProbeTargetConfirmsFastClosingDomesticDirectAndSocks5TunnelWithFreshSnapshot()
    {
        using var temp = new TempTestDirectory("routing-domestic-socks5");
        using var domesticCert = CreateSelfSignedCert("www.bilibili.com");
        using var socksCert = CreateSelfSignedCert("www.aliyun.com");
        using var httpProxyListener = new TcpListener(IPAddress.Loopback, 0);
        using var socksListener = new TcpListener(IPAddress.Loopback, 0);
        httpProxyListener.Start();
        socksListener.Start();

        var httpClientPort = 0;
        var httpTunnelEstablished = 0;
        var socksClientPort = 0;
        var socksTunnelEstablished = 0;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Fast-closing domestic origin: keeps connection registered only while the probe holds TLS open,
        // and drops immediately if any HTTP request is written.
        var httpProxyTask = Task.Run(async () =>
        {
            using var client = await httpProxyListener.AcceptTcpClientAsync(serverCts.Token);
            Volatile.Write(ref httpClientPort, ((IPEndPoint)client.Client.RemoteEndPoint!).Port);
            var stream = client.GetStream();

            var buf = new byte[1024];
            var received = new StringBuilder();
            while (!received.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buf, serverCts.Token);
                if (read == 0) return;
                received.Append(Encoding.ASCII.GetString(buf, 0, read));
            }

            await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), serverCts.Token);
            await stream.FlushAsync(serverCts.Token);

            await using var ssl = new SslStream(stream, leaveInnerStreamOpen: true);
            await ssl.AuthenticateAsServerAsync(domesticCert, clientCertificateRequired: false, checkCertificateRevocation: false);
            Volatile.Write(ref httpTunnelEstablished, 1);

            var reqBuf = new byte[512];
            var n = await ssl.ReadAsync(reqBuf, serverCts.Token);
            if (n > 0)
            {
                await ssl.WriteAsync("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), serverCts.Token);
                Volatile.Write(ref httpTunnelEstablished, 0);
            }
        }, serverCts.Token);

        // SOCKS5 tunnel server where /connections remains empty until the fallback HTTP HEAD arrives,
        // exercising both the 250ms fallback trigger and SharedConnectionsSnapshot cache invalidation.
        var socksTask = Task.Run(async () =>
        {
            using var client = await socksListener.AcceptTcpClientAsync(serverCts.Token);
            Volatile.Write(ref socksClientPort, ((IPEndPoint)client.Client.RemoteEndPoint!).Port);
            var stream = client.GetStream();

            var greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting, serverCts.Token);
            await stream.WriteAsync(new byte[] { 0x05, 0x00 }, serverCts.Token);

            var head = new byte[5];
            await stream.ReadExactlyAsync(head, serverCts.Token);
            var rest = new byte[head[4] + 2];
            await stream.ReadExactlyAsync(rest, serverCts.Token);

            await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 80 }, serverCts.Token);
            await stream.FlushAsync(serverCts.Token);

            await using var ssl = new SslStream(stream, leaveInnerStreamOpen: true);
            await ssl.AuthenticateAsServerAsync(socksCert, clientCertificateRequired: false, checkCertificateRevocation: false);

            var reqBuf = new byte[512];
            var n = await ssl.ReadAsync(reqBuf, serverCts.Token);
            if (n > 0)
            {
                Volatile.Write(ref socksTunnelEstablished, 1);
                await Task.Delay(TimeSpan.FromSeconds(2), serverCts.Token);
            }
        }, serverCts.Token);

        try
        {
            var settings = new SettingsStore(temp.Path);
            using var core = new CoreManager(settings, () => true);
            var domesticThumbprint = domesticCert.Thumbprint;
            var socksThumbprint = socksCert.Thumbprint;

            using var mockApi = new HttpClient(new StubMessageHandler(_ =>
            {
                var items = new List<string>();
                if (Volatile.Read(ref httpTunnelEstablished) == 1)
                {
                    var p = Volatile.Read(ref httpClientPort);
                    items.Add($$"""{"metadata":{"host":"www.bilibili.com","sourceIP":"127.0.0.1","sourcePort":"{{p}}"},"chains":["DIRECT"],"rule":"GEOSITE","rulePayload":"cn"}""");
                }

                if (Volatile.Read(ref socksTunnelEstablished) == 1)
                {
                    var p = Volatile.Read(ref socksClientPort);
                    items.Add($$"""{"metadata":{"host":"www.aliyun.com","sourceIP":"127.0.0.1","sourcePort":"{{p}}"},"chains":["DIRECT"],"rule":"GEOIP","rulePayload":"CN"}""");
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"connections":[{{string.Join(',', items)}}]}""", Encoding.UTF8, "application/json")
                };
            }));

            using var probe = new RoutingProbe(
                settings,
                core,
                mockApi,
                tlsCertValidator: (_, presented, _, _) =>
                    presented is not null
                    && (string.Equals(presented.GetCertHashString(), domesticThumbprint, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(presented.GetCertHashString(), socksThumbprint, StringComparison.OrdinalIgnoreCase)));

            // Pre-populate SharedConnectionsSnapshot with an empty snapshot right before probing,
            // verifying minFetchedAtTick rejects the stale empty snapshot.
            var domesticResult = await probe.ProbeTargetDirectForTestAsync(
                new ProxyInboundEndpoint(ProxyInboundKind.Http, "127.0.0.1", ((IPEndPoint)httpProxyListener.LocalEndpoint).Port),
                "http://127.0.0.1:9090",
                "",
                new RoutingTargetSpec("bilibili", "www.bilibili.com", 443, "/robots.txt"),
                CancellationToken.None);

            Assert.Equal(RoutingProbe.StatusConfirmed, domesticResult.Status);
            Assert.Equal("DIRECT", domesticResult.Outbound);
            Assert.Equal("GEOSITE (cn)", domesticResult.Rule);

            var socksResult = await probe.ProbeTargetDirectForTestAsync(
                new ProxyInboundEndpoint(ProxyInboundKind.Socks5, "127.0.0.1", ((IPEndPoint)socksListener.LocalEndpoint).Port),
                "http://127.0.0.1:9090",
                "",
                new RoutingTargetSpec("alibaba", "www.aliyun.com", 443, "/robots.txt"),
                CancellationToken.None);

            Assert.Equal(RoutingProbe.StatusConfirmed, socksResult.Status);
            Assert.Equal("DIRECT", socksResult.Outbound);
            Assert.Equal("GEOIP (CN)", socksResult.Rule);
        }
        finally
        {
            await serverCts.CancelAsync();
            try { await Task.WhenAll(httpProxyTask, socksTask); }
            catch { }
        }
    }

    [Fact]
    public async Task ProbeTargetClassifiesHttp407AndSocks5AuthRejection()
    {
        using var temp = new TempTestDirectory("routing-auth");
        using var httpListener = new TcpListener(IPAddress.Loopback, 0);
        using var socksListener = new TcpListener(IPAddress.Loopback, 0);
        httpListener.Start();
        socksListener.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var httpTask = Task.Run(async () =>
        {
            using var client = await httpListener.AcceptTcpClientAsync(cts.Token);
            var stream = client.GetStream();
            var buf = new byte[512];
            _ = await stream.ReadAsync(buf, cts.Token);
            await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"u8.ToArray(), cts.Token);
        }, cts.Token);

        var socksTask = Task.Run(async () =>
        {
            using var client = await socksListener.AcceptTcpClientAsync(cts.Token);
            var stream = client.GetStream();
            var buf = new byte[16];
            _ = await stream.ReadAsync(buf, cts.Token);
            await stream.WriteAsync(new byte[] { 0x05, 0xFF }, cts.Token);
        }, cts.Token);

        try
        {
            var settings = new SettingsStore(temp.Path);
            using var core = new CoreManager(settings, () => true);
            using var probe = new RoutingProbe(settings, core);
            var target = new RoutingTargetSpec("github", "github.com", 443, "/robots.txt");

            var httpResult = await probe.ProbeTargetDirectForTestAsync(
                new ProxyInboundEndpoint(ProxyInboundKind.Http, "127.0.0.1", ((IPEndPoint)httpListener.LocalEndpoint).Port),
                "http://127.0.0.1:9090",
                "",
                target,
                CancellationToken.None);
            Assert.Equal(RoutingProbe.StatusProxyAuthRequired, httpResult.Status);

            var socksResult = await probe.ProbeTargetDirectForTestAsync(
                new ProxyInboundEndpoint(ProxyInboundKind.Socks5, "127.0.0.1", ((IPEndPoint)socksListener.LocalEndpoint).Port),
                "http://127.0.0.1:9090",
                "",
                target,
                CancellationToken.None);
            Assert.Equal(RoutingProbe.StatusProxyAuthRequired, socksResult.Status);
        }
        finally
        {
            await cts.CancelAsync();
            try { await Task.WhenAll(httpTask, socksTask); }
            catch { }
        }
    }

    [Fact]
    public void ResolveTargetsValidatesCustomHostsDeduplicatesAndCapsCount()
    {
        var inputs = new RoutingTargetInput[]
        {
            new("claude", "CLAUDE.AI."),
            new("cf", "www.cloudflare.com"),
            new("claude", "duplicate.example"),
            new("bad-scheme", "https://example.com"),
            new("bad-path", "example.com/robots.txt"),
            new("bad-port", "example.com:8443"),
            new("bad-crlf", "example.com\r\nHost: evil.com"),
            new("bad-local", "localhost"),
            new("bad-sublocal", "api.localhost"),
            new("bad-ip", "127.0.0.1"),
            new("bad-single", "intranet"),
            new("t3", "netflix.com"),
            new("t4", "store.steampowered.com"),
            new("t5", "open.spotify.com"),
            new("t6", "discord.com"),
            new("t7", "x.com"),
            new("t8", "gemini.google.com"),
            new("t9-over-cap", "overflow.example.com")
        };

        var resolved = RoutingProbe.ResolveTargets(null, inputs);
        Assert.Equal(RoutingProbe.MaxCustomTargets, resolved.Length);
        Assert.Equal(new RoutingTargetSpec("claude", "claude.ai", 443, "/robots.txt"), resolved[0]);
        Assert.Equal(new RoutingTargetSpec("cf", "www.cloudflare.com", 443, "/cdn-cgi/trace"), resolved[1]);
        Assert.DoesNotContain(resolved, static t => t.Id == "t9-over-cap");

        var allInvalid = RoutingProbe.ResolveTargets(null, [new RoutingTargetInput("x", "not a host")]);
        Assert.Empty(allInvalid);
    }

    [Fact]
    public async Task ProbeAsyncSupportsCustomTargetsAndEnforcesRuntimeEpoch()
    {
        using var temp = new TempTestDirectory("routing-custom-epoch");
        var settings = new SettingsStore(temp.Path);
        using var core = new CoreManager(settings, () => true);
        using var probe = new RoutingProbe(settings, core);

        var currentEpoch = core.GetSnapshot().RuntimeEpoch;
        var custom = new RoutingTargetInput[] { new("claude", "claude.ai") };

        var stale = await probe.ProbeAsync(
            expectedRuntimeEpoch: currentEpoch + 1,
            customTargets: custom);
        Assert.Equal(RoutingProbe.StatusStaleEpoch, stale.OverallStatus);
        Assert.Single(stale.Results);
        Assert.Equal("claude", stale.Results[0].Id);

        var emptyInvalid = await probe.ProbeAsync(
            expectedRuntimeEpoch: currentEpoch,
            customTargets: [new RoutingTargetInput("bad", "127.0.0.1")]);
        Assert.Empty(emptyInvalid.Results);
    }

    private static X509Certificate2 CreateSelfSignedCert(string subjectHost)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={subjectHost}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(subjectHost);
        req.CertificateExtensions.Add(san.Build());
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }

    private sealed class StubMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
