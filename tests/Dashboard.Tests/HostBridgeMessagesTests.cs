using System.Text.Json;

namespace Dashboard.Tests;

public sealed class HostBridgeMessagesTests
{
    private static readonly string FixturesDirectory = Path.Combine(TestDirectory.RepositoryRoot, "tests", "fixtures", "bridge-v2");
    private const string UpdateFixturesEnvVar = "DASHBOARD_UPDATE_BRIDGE_FIXTURES";

    private static void AssertOrUpdateFixture(string fileName, string actualJson)
    {
        var path = Path.Combine(FixturesDirectory, fileName);
        if (string.Equals(Environment.GetEnvironmentVariable(UpdateFixturesEnvVar), "1", StringComparison.Ordinal))
        {
            Directory.CreateDirectory(FixturesDirectory);
            File.WriteAllText(path, actualJson + Environment.NewLine);
            return;
        }

        Assert.True(
            File.Exists(path),
            $"Committed bridge fixture is missing: {path}. Regenerate with {UpdateFixturesEnvVar}=1 dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter FullyQualifiedName~HostBridgeMessagesTests");
        var expectedJson = File.ReadAllText(path).TrimEnd('\r', '\n');
        Assert.True(
            string.Equals(expectedJson, actualJson, StringComparison.Ordinal),
            $"Committed bridge fixture '{fileName}' does not match current HostBridgeJson output. Regenerate with {UpdateFixturesEnvVar}=1 dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter FullyQualifiedName~HostBridgeMessagesTests");
    }

    [Fact]
    public void BootstrapHasRequiredEmptyPreferencesAndExplicitNullableRuntimeFields()
    {
        var state = new DashboardState
        {
            Runtime = new() { CoreType = CoreKind.Mihomo, ProcessId = null, ApiUrl = "http://127.0.0.1:9090" },
            Profiles = Enum.GetValues<CoreKind>().ToDictionary(AppSettings.WireKind, kind =>
                new CoreProfileState(0, $"C:/Dashboard/{AppSettings.WireKind(kind)}.exe", "C:/Dashboard/config", "http://127.0.0.1:9090", "", false)),
            AppVersion = "2.0.0"
        };
        var json = HostBridgeJson.Serialize(new BootstrapReply("fixture-bootstrap", state, new Dictionary<string, string>()));
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("protocolVersion").GetInt32());
        Assert.Equal(JsonValueKind.Object, root.GetProperty("preferences").ValueKind);
        Assert.Empty(root.GetProperty("preferences").EnumerateObject());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("state").GetProperty("runtime").GetProperty("processId").ValueKind);
        Assert.Equal("mihomo", root.GetProperty("state").GetProperty("runtime").GetProperty("coreType").GetString());
        Assert.False(root.GetProperty("state").GetProperty("runtime").GetProperty("apiIsManaged").GetBoolean());
        Assert.Equal("unknown", root.GetProperty("state").GetProperty("runtime").GetProperty("coreUpdateMode").GetString());
        Assert.Equal("", root.GetProperty("state").GetProperty("runtime").GetProperty("coreReleaseUrl").GetString());
        // Frontend tests read the committed fixtures produced by the real C# serializer;
        // this verifies they match current output and fails with regeneration instructions if drifted.
        AssertOrUpdateFixture("bootstrap.json", json);
        AssertOrUpdateFixture("stopped.json", HostBridgeJson.Serialize(HostOutboundMessage.Runtime(new() { CoreType = CoreKind.Mihomo, ProcessId = null, RuntimeEpoch = 2 })));
    }

    [Fact]
    public void RoutingReplyUsesProductionSerializerAndOmitsUnknownAndDirectNodeFields()
    {
        var state = new DashboardState
        {
            Profiles = Enum.GetValues<CoreKind>().ToDictionary(AppSettings.WireKind, kind =>
                new CoreProfileState(0, $"C:/Dashboard/{AppSettings.WireKind(kind)}.exe", "C:/Dashboard/config", "http://127.0.0.1:9090", "", false)),
            Runtime = new()
            {
                CoreType = CoreKind.Mihomo,
                IsRunning = true,
                ProcessId = 12345,
                RuntimeEpoch = 1,
                ApiStatus = "ready",
                ApiIsManaged = true,
                ApiUrl = "http://127.0.0.1:9090"
            }
        };
        RoutingProbeResult[] rows = [
            new("alibaba", "matched", Direct: true),
            new("youtube", "matched", Node: "observed-leaf", Direct: false),
            new("google", "unconfirmed", Reason: "connectionNotConfirmed"),
            new("telegram", "unavailable", Reason: "noProxyInbound"),
            new("cloudflare", "failed", Reason: "tlsValidationFailed"),
            new("chatgpt", "matched", Node: "another-leaf", Direct: false),
            new("bilibili", "matched", Node: "observed-leaf", Direct: false),
            new("github", "unconfirmed", Reason: "connectionNotConfirmed")
        ];
        var json = HostBridgeJson.Serialize(new HostReply("fixture-routing", new("completed", "routingTested", Routing: rows), state));
        using var document = JsonDocument.Parse(json);
        var result = document.RootElement.GetProperty("result");
        Assert.Equal("routingTested", result.GetProperty("code").GetString());
        var routing = result.GetProperty("routing");
        Assert.Equal(8, routing.GetArrayLength());
        Assert.False(routing[0].TryGetProperty("node", out _));
        Assert.True(routing[0].GetProperty("direct").GetBoolean());
        Assert.Equal("observed-leaf", routing[1].GetProperty("node").GetString());
        Assert.False(routing[1].GetProperty("direct").GetBoolean());
        Assert.False(routing[2].TryGetProperty("direct", out _));
        AssertOrUpdateFixture("routing.json", json);
        AssertOrUpdateFixture("routing-single.json", HostBridgeJson.Serialize(
            new HostReply("fixture-routing-single", new("completed", "routingTested", Routing: [rows[7]]), state)));
        const double testedAt = 1780272000000;
        var snapshot = new NetworkDiagnosticsSnapshot("{\"mode\":\"rule\",\"selector\":\"leaf\"}",
            [new("tencent", [0, 10, 20, 30, 60000], testedAt - 1000, Invalidated: true)],
            rows.Select(row => new DiagnosticRoutingSnapshot(row.Id, row, testedAt - 1000, Invalidated: row.Id == "github")).ToArray());
        var cachedJson = HostBridgeJson.Serialize(new HostReply("fixture-network-diagnostics",
            new("completed", "networkDiagnosticsLoaded", NetworkDiagnostics: snapshot), state));
        using var cached = JsonDocument.Parse(cachedJson);
        var payload = cached.RootElement.GetProperty("result").GetProperty("networkDiagnostics");
        Assert.Equal(snapshot.PathKey, payload.GetProperty("pathKey").GetString());
        Assert.Equal(5, payload.GetProperty("latency")[0].GetProperty("samples").GetArrayLength());
        Assert.Equal(testedAt - 1000, payload.GetProperty("routing")[0].GetProperty("testedAt").GetDouble());
        Assert.Equal("matched", payload.GetProperty("routing")[0].GetProperty("result").GetProperty("status").GetString());
        Assert.True(payload.GetProperty("latency")[0].GetProperty("invalidated").GetBoolean());
        Assert.True(payload.GetProperty("routing")[7].GetProperty("invalidated").GetBoolean());
        Assert.False(payload.GetProperty("routing")[0].GetProperty("invalidated").GetBoolean());
        Assert.False(cached.RootElement.GetProperty("state").TryGetProperty("networkDiagnostics", out _));
        Assert.Equal(0, cached.RootElement.GetProperty("state").GetProperty("runtime").GetProperty("networkRevision").GetInt64());
        AssertOrUpdateFixture("network-diagnostics.json", cachedJson);
        AssertOrUpdateFixture("network-diagnostics-empty.json", HostBridgeJson.Serialize(
            new HostReply("fixture-network-diagnostics-empty", new("completed", "networkDiagnosticsLoaded"), state)));
        AssertOrUpdateFixture("diagnostic-targets.json", JsonSerializer.Serialize(new
        {
            latencyIds = NetworkDiagnosticsSnapshots.LatencyIds.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            routingIds = RoutingProbe.Targets.Select(target => target.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray()
        }));
    }

    [Fact]
    public void IncrementalPayloadDoesNotCarryProfilesOrCredentialsFromOtherCore()
    {
        using var json = JsonDocument.Parse(HostBridgeJson.Serialize(HostOutboundMessage.LogAppend("line")));
        Assert.Equal("logAppend", json.RootElement.GetProperty("type").GetString());
        Assert.False(json.RootElement.TryGetProperty("state", out _));
        Assert.False(json.RootElement.TryGetProperty("profiles", out _));
    }
}
