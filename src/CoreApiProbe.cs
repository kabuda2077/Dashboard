using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dashboard;

internal sealed record CoreApiStatus(string Status, string Version, bool IsManaged = false);

internal static class CoreApiProbe
{
    internal static async Task<CoreApiStatus> ProbeManagedAsync(string apiUrl, string secret, int processId,
        TimeSpan requestTimeout, TimeSpan totalTimeout, TimeSpan retryDelay, CancellationToken cancellationToken, Func<int, bool>? ownsProcess = null,
        TimeSpan? configStabilityWindow = null, CoreKind coreKind = CoreKind.Mihomo)
    {
        using var connection = new CoreApiConnection(processId, ownsProcess, requireOwnership: false);
        var result = await ProbeAsync(connection.Client, apiUrl, secret, requestTimeout, totalTimeout, retryDelay, cancellationToken, configStabilityWindow, coreKind).ConfigureAwait(false);
        return result with { IsManaged = result.Status == HostApiStatus.Ready && connection.IsManaged };
    }

    internal static async Task<CoreApiStatus> ProbeAsync(HttpClient client, string apiUrl, string secret,
        TimeSpan requestTimeout, TimeSpan totalTimeout, TimeSpan retryDelay, CancellationToken cancellationToken,
        TimeSpan? configStabilityWindow = null, CoreKind coreKind = CoreKind.Mihomo)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(totalTimeout);
        // The API has no initialization-complete signal: snapshot stability is a bounded heuristic.
        // A settled tun.enable=false (or no tun object) is valid; readiness never requires it to become true.
        var stabilityWindow = configStabilityWindow ?? TimeSpan.FromSeconds(1);
        var pollDelay = retryDelay > TimeSpan.Zero ? retryDelay : TimeSpan.FromMilliseconds(100);
        string? version = null;
        JsonObject? previousConfig = null;
        long stableSince = 0;
        try
        {
            while (true)
            {
                budget.Token.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{apiUrl.TrimEnd('/')}/{(version is null ? "version" : "configs")}");
                if (!string.IsNullOrEmpty(secret))
                {
                    if (!AuthenticationHeaderValue.TryParse("Bearer " + secret, out var authorization)) return new(HostApiStatus.Unauthorized, "");
                    request.Headers.Authorization = authorization;
                }
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                attempt.CancelAfter(requestTimeout);
                JsonObject? config = null;
                try
                {
                    using var response = await client.SendAsync(request, attempt.Token).ConfigureAwait(false);
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                        return new(HostApiStatus.Unauthorized, "");
                    if (response.IsSuccessStatusCode)
                    {
                        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(attempt.Token).ConfigureAwait(false));
                        budget.Token.ThrowIfCancellationRequested();
                        if (version is null)
                        {
                            if (json.RootElement.ValueKind == JsonValueKind.Object
                                && json.RootElement.TryGetProperty("version", out var value)
                                && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                            {
                                version = value.GetString()!;
                                continue;
                            }
                        }
                        else config = RuntimeConfigSnapshot(json.RootElement, coreKind);
                    }
                }
                catch (HttpRequestException) { }
                catch (JsonException) { }
                catch (OperationCanceledException) when (!budget.IsCancellationRequested) { }
                if (config is not null)
                {
                    if (previousConfig is not null && JsonNode.DeepEquals(previousConfig, config))
                    {
                        // Only a later successful observation can complete the monotonic stability window.
                        if (Stopwatch.GetElapsedTime(stableSince) >= stabilityWindow)
                            return new(HostApiStatus.Ready, version!);
                    }
                    else stableSince = Stopwatch.GetTimestamp();
                }
                previousConfig = config; // Failed or malformed samples break continuity.
                await Task.Delay(pollDelay, budget.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(HostApiStatus.Unreachable, ""); }
    }

    private static JsonObject? RuntimeConfigSnapshot(JsonElement root, CoreKind coreKind)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("mode", out var mode) || mode.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(mode.GetString()))
            return null;
        // sing-box may omit allow-lan from its Clash API response; validate it whenever supplied.
        var hasAllowLan = root.TryGetProperty("allow-lan", out var allowLan);
        if (hasAllowLan ? allowLan.ValueKind is not (JsonValueKind.True or JsonValueKind.False) : coreKind != CoreKind.SingBox)
            return null;
        // sing-box reports tun:null when it exposes no tun settings; Mihomo must supply an object if present.
        if (root.TryGetProperty("tun", out var tun)
            && !(coreKind == CoreKind.SingBox && tun.ValueKind == JsonValueKind.Null)
            && (tun.ValueKind != JsonValueKind.Object
                || (tun.TryGetProperty("enable", out var enabled) && enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))))
            return null;

        // Compare runtime settings, ignoring unrelated metadata (including versions and secrets).
        // DeepEquals also ignores object property order, including within tun settings.
        var snapshot = new JsonObject();
        foreach (var name in new[] { "mode", "allow-lan", "ipv6", "port", "socks-port", "redir-port", "tproxy-port", "mixed-port", "tun" })
            if (root.TryGetProperty(name, out var value)) snapshot[name] = JsonNode.Parse(value.GetRawText());
        return snapshot;
    }
}
