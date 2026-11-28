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

        var missing = RoutingProbe.MatchConnectionBySourcePort(json, 59999, "github.com");
        Assert.Null(missing);
    }

    [Fact]
    public async Task ProbeAsyncRejectsStaleEpochAndStoppedCore()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dashboard-routing-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settings = new SettingsStore(tempDir);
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
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch { }
        }
    }

    [Fact]
    public async Task ProbeTargetEndToEndMatchesLoopbackTlsConnectionBySourcePort()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dashboard-routing-loopback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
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

            var settings = new SettingsStore(tempDir);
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
            try { Directory.Delete(tempDir, recursive: true); }
            catch { }
        }
    }

    [Fact]
    public async Task ProbeTargetClassifiesHttp407AndSocks5AuthRejection()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dashboard-routing-auth-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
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
            var settings = new SettingsStore(tempDir);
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
            try { Directory.Delete(tempDir, recursive: true); }
            catch { }
        }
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
