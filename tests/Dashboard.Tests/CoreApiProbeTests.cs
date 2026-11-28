using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Dashboard.Tests;

public sealed class CoreApiProbeTests
{
    private const string Version = "{\"version\":\"v2.0.0\"}";
    private const string Config = "{\"mode\":\"rule\",\"allow-lan\":false,\"tun\":{\"enable\":false}}";
    private const string SingBoxRuntimeConfig = """
        {"port":0,"socks-port":0,"redir-port":0,"tproxy-port":0,"mixed-port":0,"allow-lan":true,"bind-address":"*","mode":"rule","mode-list":["rule"],"modes":["rule"],"log-level":"info","ipv6":false,"tun":null}
        """;

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task RetriesTransientTimeoutAndReturnsApiVersionAfterTwoConfigObservations()
    {
        var versionCalls = 0;
        var configCalls = 0;
        using var client = new HttpClient(new Handler(async (request, token) =>
        {
            Assert.Equal("Bearer test", request.Headers.Authorization!.ToString());
            if (request.RequestUri!.AbsolutePath == "/version")
            {
                if (++versionCalls == 1) await Task.Delay(Timeout.Infinite, token);
                return Json(Version);
            }
            Assert.Equal("/configs", request.RequestUri.AbsolutePath);
            configCalls++;
            return Json(Config);
        }));
        var result = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "test", TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(5), TimeSpan.Zero, default, TimeSpan.Zero);
        Assert.Equal(new CoreApiStatus("ready", "v2.0.0"), result);
        Assert.Equal(2, versionCalls);
        Assert.Equal(2, configCalls);
    }

    [Fact]
    public async Task EarlyDisabledTunMustStabilizeAgainAfterInitializationChangesIt()
    {
        var configs = 0;
        long enabledAt = 0;
        var enabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.Equal("Bearer test", request.Headers.Authorization!.ToString());
            if (request.RequestUri!.AbsolutePath == "/version") return Task.FromResult(Json(Version));
            if (++configs <= 2) return Task.FromResult(Json(Config));
            if (configs == 3)
            {
                enabledAt = Stopwatch.GetTimestamp();
                enabled.SetResult();
            }
            return Task.FromResult(Json(Config.Replace("\"enable\":false", "\"enable\":true")));
        }));
        var probe = CoreApiProbe.ProbeAsync(client, "http://localhost:1", "test", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100), default);
        await enabled.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.False(probe.IsCompleted);
        Assert.Equal(new CoreApiStatus("ready", "v2.0.0"), await probe);
        Assert.True(Stopwatch.GetElapsedTime(enabledAt) >= TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StableDisabledOrAbsentTunIsReadyDespiteChangingMetadata(bool includeTun)
    {
        var configs = 0;
        var elapsed = Stopwatch.StartNew();
        using var client = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/version") return Task.FromResult(Json(Version));
            configs++;
            var tun = includeTun ? (configs % 2 == 0 ? ",\"tun\":{\"enable\":false,\"stack\":\"mixed\"}" : ",\"tun\":{\"stack\":\"mixed\",\"enable\":false}") : "";
            return Task.FromResult(Json($"{{\"mode\":\"rule\",\"allow-lan\":false,\"secret\":\"{configs}\",\"version\":\"{configs}\"{tun}}}"));
        }));
        var result = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(20), default, TimeSpan.FromMilliseconds(60));
        Assert.Equal(new CoreApiStatus("ready", "v2.0.0"), result);
        Assert.True(configs >= 2);
        Assert.True(elapsed.Elapsed >= TimeSpan.FromMilliseconds(60));
    }

    [Theory]
    [InlineData(CoreKind.SingBox, "{\"mode\":\"rule\"}", true)]
    [InlineData(CoreKind.Mihomo, "{\"mode\":\"rule\"}", false)]
    [InlineData(CoreKind.SingBox, "{\"mode\":\"rule\",\"allow-lan\":false}", true)]
    [InlineData(CoreKind.SingBox, "{\"mode\":\"rule\",\"allow-lan\":\"false\"}", false)]
    [InlineData(CoreKind.SingBox, "{\"allow-lan\":false}", false)]
    [InlineData(CoreKind.SingBox, "{\"mode\":\"rule\",\"tun\":{\"enable\":\"false\"}}", false)]
    [InlineData(CoreKind.SingBox, "{\"mode\":\"rule\",\"tun\":false}", false)]
    [InlineData(CoreKind.SingBox, SingBoxRuntimeConfig, true)]
    [InlineData(CoreKind.Mihomo, SingBoxRuntimeConfig, false)]
    public async Task RuntimeConfigValidationUsesTheSelectedCoreKind(CoreKind coreKind, string body, bool ready)
    {
        var configs = 0;
        long firstConfigAt = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/version") return Task.FromResult(Json(Version));
            if (++configs == 1) firstConfigAt = Stopwatch.GetTimestamp();
            return Task.FromResult(Json(body));
        }));
        var result = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(180), TimeSpan.FromMilliseconds(10), default,
            configStabilityWindow: TimeSpan.FromMilliseconds(30), coreKind: coreKind);
        Assert.Equal(ready ? new CoreApiStatus("ready", "v2.0.0") : new CoreApiStatus("unreachable", ""), result);
        Assert.True(configs >= 2);
        if (ready) Assert.True(Stopwatch.GetElapsedTime(firstConfigAt) >= TimeSpan.FromMilliseconds(30));
    }

    [Theory]
    [InlineData(false, CoreKind.Mihomo)]
    [InlineData(true, CoreKind.Mihomo)]
    [InlineData(false, CoreKind.SingBox)]
    public async Task ManagedProbeChecksTheConnectedProcessEvenWhenTheResponseCloses(bool ipv6, CoreKind coreKind)
    {
        var address = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        using var listener = new TcpListener(address, 0);
        listener.Start();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var requests = new List<string>();
        var serve = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var socket = await listener.AcceptTcpClientAsync(budget.Token);
                    await using var stream = socket.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    var request = await reader.ReadLineAsync(budget.Token);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(budget.Token))) { }
                    var path = request!.Split(' ')[1];
                    requests.Add(path);
                    var body = path == "/version" ? Version : coreKind == CoreKind.SingBox ? "{\"mode\":\"rule\"}" : Config;
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"), budget.Token);
                }
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
        });
        var url = new UriBuilder("http", address.ToString(), ((IPEndPoint)listener.LocalEndpoint).Port).Uri.AbsoluteUri;
        CoreApiStatus result;
        try
        {
            result = await CoreApiProbe.ProbeManagedAsync(url, "", Environment.ProcessId, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(20), budget.Token, configStabilityWindow: TimeSpan.FromMilliseconds(60), coreKind: coreKind);
        }
        finally
        {
            budget.Cancel();
            await serve;
        }
        Assert.Equal(new CoreApiStatus("ready", "v2.0.0", true), result);
        Assert.Equal("/version", requests[0]);
        Assert.True(requests.Count(path => path == "/configs") >= 2);
    }

    [Theory]
    [InlineData("/version", HttpStatusCode.Unauthorized)]
    [InlineData("/version", HttpStatusCode.Forbidden)]
    [InlineData("/configs", HttpStatusCode.Unauthorized)]
    [InlineData("/configs", HttpStatusCode.Forbidden)]
    public async Task BadCredentialsAtEitherStageAreNotRetried(string rejectPath, HttpStatusCode rejection)
    {
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            Assert.Equal("Bearer test", request.Headers.Authorization!.ToString());
            return Task.FromResult(request.RequestUri!.AbsolutePath == rejectPath ? new HttpResponseMessage(rejection) : Json(Version));
        }));
        var result = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "test", TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30), TimeSpan.Zero, default);
        Assert.Equal(new CoreApiStatus("unauthorized", ""), result);
        Assert.Equal(rejectPath == "/version" ? 1 : 2, calls);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("{\"version\":0}")]
    [InlineData("{\"version\":\"\"}")]
    public async Task UnexpectedVersionJsonShapesProduceAFiniteFailure(string body)
    {
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.Equal("/version", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(body));
        }));
        var status = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(1), default);
        Assert.Equal(new CoreApiStatus("unreachable", ""), status);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("changing")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"mode\":\"rule\"}")]
    [InlineData("{\"mode\":\" \",\"allow-lan\":false}")]
    [InlineData("{\"mode\":0,\"allow-lan\":false}")]
    [InlineData("{\"mode\":\"rule\",\"allow-lan\":\"false\"}")]
    [InlineData("{\"mode\":\"rule\",\"allow-lan\":false,\"tun\":{\"enable\":\"false\"}}")]
    public async Task UnavailableMalformedOrChangingConfigsNeverBecomeReady(string body)
    {
        var configs = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/version") return Task.FromResult(Json(Version));
            configs++;
            return Task.FromResult(body switch
            {
                "unavailable" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                "changing" => Json($"{{\"mode\":\"rule\",\"allow-lan\":false,\"mixed-port\":{configs}}}"),
                _ => Json(body)
            });
        }));
        var result = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(10), default, TimeSpan.FromMilliseconds(30));
        Assert.Equal(new CoreApiStatus("unreachable", ""), result);
        Assert.True(configs >= 2);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("malformed")]
    [InlineData("timeout")]
    public async Task FailedConfigSampleRestartsTheFullStabilityWindow(string failure)
    {
        var configs = 0;
        long recoveredAt = 0;
        using var client = new HttpClient(new Handler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/version") return Json(Version);
            if (++configs == 2)
            {
                if (failure == "timeout") await Task.Delay(Timeout.Infinite, token);
                return failure == "unavailable" ? new(HttpStatusCode.ServiceUnavailable) : Json("{}");
            }
            if (configs == 3) recoveredAt = Stopwatch.GetTimestamp();
            return Json(Config);
        }));
        var result = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(40), default, TimeSpan.FromMilliseconds(60));
        Assert.Equal(new CoreApiStatus("ready", "v2.0.0"), result);
        Assert.True(configs >= 4);
        Assert.True(Stopwatch.GetElapsedTime(recoveredAt) >= TimeSpan.FromMilliseconds(60));
    }

    [Fact]
    public async Task InvalidHeaderCredentialDoesNotThrowOrLeakItsValue()
    {
        using var client = new HttpClient(new Handler((_, _) => throw new InvalidOperationException("must not send")));
        var status = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "secret\r\nvalue", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.Zero, default);
        Assert.Equal(new CoreApiStatus("unauthorized", ""), status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BudgetAndExternalCancellationRemainDifferentAtEitherStage(bool versionReady)
    {
        using var client = new HttpClient(new Handler(async (request, token) =>
        {
            if (versionReady && request.RequestUri!.AbsolutePath == "/version") return Json(Version);
            await Task.Delay(Timeout.Infinite, token);
            return new(HttpStatusCode.OK);
        }));
        var result = await CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(60), TimeSpan.Zero, default);
        Assert.Equal(new CoreApiStatus("unreachable", ""), result);
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(60));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30), TimeSpan.Zero, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CoreApiProbe.ProbeAsync(client, "http://localhost:1", "", TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30), TimeSpan.Zero, cancelled.Token));
    }
}
