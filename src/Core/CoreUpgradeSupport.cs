using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dashboard.Diagnostics;

namespace Dashboard.Core;

internal static class CoreUpdateMode
{
    public const string Automatic = "automatic";
    public const string Manual = "manual";
    public const string Unknown = "unknown";
}

internal sealed partial record CoreUpdateSource(string Mode, string ReleaseUrl)
{
    public static CoreUpdateSource Unknown { get; } = new(CoreUpdateMode.Unknown, "");

    public static CoreUpdateSource Resolve(string output, CoreKind kind)
    {
        var version = VersionField(output, kind);
        if (version.Length == 0) return Unknown;

        if (kind == CoreKind.SingBox)
        {
            if (SingBoxRefindRegex().IsMatch(version))
            {
                return new(CoreUpdateMode.Manual, "https://github.com/reF1nd/sing-box-releases/releases");
            }

            return SingBoxSemVerRegex().IsMatch(version)
                ? new(CoreUpdateMode.Manual, "https://github.com/SagerNet/sing-box/releases")
                : Unknown;
        }

        if (version.StartsWith("TanakaLun-", StringComparison.OrdinalIgnoreCase))
        {
            return new(CoreUpdateMode.Manual, "https://github.com/TanakaLun/mihomo/releases");
        }

        if (version.StartsWith("alpha-smart", StringComparison.OrdinalIgnoreCase)
            || MihomoSmartPrefixRegex().IsMatch(output))
        {
            return new(CoreUpdateMode.Manual, "https://github.com/vernesong/mihomo/releases");
        }

        return OfficialMihomoVersionRegex().IsMatch(version)
            ? new(CoreUpdateMode.Automatic, "https://github.com/MetaCubeX/mihomo/releases")
            : Unknown;
    }

    public static string VersionField(string output, CoreKind kind)
    {
        if (string.IsNullOrWhiteSpace(output)) return "";
        var trimmed = output.Trim();
        var match = kind == CoreKind.SingBox
            ? SingBoxVersionLineRegex().Match(trimmed)
            : MihomoVersionLineRegex().Match(trimmed);

        if (match.Success) return match.Groups["version"].Value;
        return StandaloneTokenRegex().IsMatch(trimmed) ? trimmed : "";
    }

    public static string DisplayVersion(string output, CoreKind kind)
    {
        if (string.IsNullOrWhiteSpace(output)) return "";
        var match = DisplayVersionRegex().Match(output);
        if (match.Success) return match.Groups["version"].Value;
        return VersionField(output, kind);
    }

    public static string ExtractBuildInfo(string output, string exePath)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(output))
        {
            var archMatch = PlatformArchRegex().Match(output);
            if (archMatch.Success)
            {
                var os = archMatch.Groups["os"].Value.ToLowerInvariant();
                var arch = archMatch.Groups["arch"].Value.ToLowerInvariant();
                parts.Add($"{os}/{arch}");
            }

            var goMatch = GoVersionRegex().Match(output);
            if (goMatch.Success)
            {
                parts.Add($"go{goMatch.Groups["ver"].Value}");
            }
        }

        if (parts.Count == 0 && !string.IsNullOrWhiteSpace(exePath))
        {
            try
            {
                var info = new FileInfo(exePath);
                if (info.Exists)
                {
                    parts.Add(info.LastWriteTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                }
            }
            catch { }
        }

        return string.Join(" · ", parts);
    }

    internal static string RepositoryUrlFor(string releaseUrl) => releaseUrl switch
    {
        "https://github.com/reF1nd/sing-box-releases/releases" => "https://github.com/reF1nd/sing-box",
        "" => "",
        _ when releaseUrl.EndsWith("/releases", StringComparison.OrdinalIgnoreCase) => releaseUrl[..^"/releases".Length],
        _ => releaseUrl
    };

    internal static string ExtractGitHubRepoSlug(string releaseUrl)
    {
        var match = GitHubReleaseRepoRegex().Match(releaseUrl);
        return match.Success ? match.Groups["repo"].Value : "";
    }

    [GeneratedRegex(@"(?:^|-)reF1nd(?:[.-]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SingBoxRefindRegex();

    [GeneratedRegex(@"^v?\d+\.\d+\.\d+(?:-(?:alpha|beta|rc)\.\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SingBoxSemVerRegex();

    [GeneratedRegex(@"\A\s*Mihomo Smart\s+", RegexOptions.IgnoreCase)]
    private static partial Regex MihomoSmartPrefixRegex();

    [GeneratedRegex(@"^(?:v\d+\.\d+\.\d+|(?:alpha|beta|meta)-[0-9a-f]{6,40})$", RegexOptions.IgnoreCase)]
    private static partial Regex OfficialMihomoVersionRegex();

    [GeneratedRegex(@"\Asing-box(?: version)?[ \t]+(?<version>\S+)(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SingBoxVersionLineRegex();

    [GeneratedRegex(@"\A(?:Mihomo(?: (?:Meta|Smart))?|Clash(?:\.Meta)?)[ \t]+(?<version>\S+)(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex MihomoVersionLineRegex();

    [GeneratedRegex(@"\A\S+\z")]
    private static partial Regex StandaloneTokenRegex();

    [GeneratedRegex(@"(?im)^(?:Mihomo (?:Meta |Smart )?|Clash(?:\.Meta)? |sing-box version )(?<version>\S+)")]
    private static partial Regex DisplayVersionRegex();

    [GeneratedRegex(@"\b(?<os>windows|linux|darwin)[/\s]+(?<arch>amd64|arm64|386|armv7)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PlatformArchRegex();

    [GeneratedRegex(@"\bgo(?<ver>\d+\.\d+(?:\.\d+)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex GoVersionRegex();

    [GeneratedRegex(@"^https://github\.com/(?<repo>[^/]+/[^/]+)/releases/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubReleaseRepoRegex();
}

internal static class CoreVersionReader
{
    internal const int MaxOutputCharactersPerStream = 16 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    public static async Task<string> ReadAsync(string exePath, CoreKind kind, CancellationToken ct = default)
    {
        var startInfo = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add(kind == CoreKind.SingBox ? "version" : "-v");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start core version probe.");
        return await ReadProcessAsync(process, ct, DefaultTimeout).ConfigureAwait(false);
    }

    internal static async Task<string> ReadProcessAsync(Process process, CancellationToken ct, TimeSpan? timeout = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(timeout ?? DefaultTimeout);

        var stdout = Task.Run(() => ReadLimitedAsync(process.StandardOutput, "stdout", budget));
        var stderr = Task.Run(() => ReadLimitedAsync(process.StandardError, "stderr", budget));
        var exit = process.WaitForExitAsync(budget.Token);
        var completion = Task.WhenAll(exit, stdout, stderr);

        try
        {
            await completion.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Version probe exited with code {process.ExitCode}.");
            }

            return $"{await stdout} {await stderr}".Trim();
        }
        catch
        {
            budget.Cancel();
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch { }

            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { }

            try { await completion.ConfigureAwait(false); }
            catch { }

            ct.ThrowIfCancellationRequested();
            if (completion.IsCanceled) throw new TimeoutException("Core version probe timed out.");
            throw;
        }
    }

    private static async Task<string> ReadLimitedAsync(
        StreamReader reader,
        string streamName,
        CancellationTokenSource budget)
    {
        var output = new StringBuilder();
        var buffer = new char[2048];
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), budget.Token).ConfigureAwait(false)) > 0)
            {
                if (count > MaxOutputCharactersPerStream - output.Length)
                {
                    throw new InvalidOperationException($"Version probe {streamName} exceeded {MaxOutputCharactersPerStream} characters.");
                }

                output.Append(buffer, 0, count);
            }

            return output.ToString();
        }
        catch
        {
            budget.Cancel();
            throw;
        }
    }
}

internal sealed record CoreUpdateCheckResult(string CurrentVersion, string LatestVersion, bool UpdateAvailable);

internal sealed record AppUpdateCheckResult(
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    bool UpdateAvailable);

internal static partial class CoreUpdateChecker
{
    internal const string DashboardReleasesUrl = "https://github.com/kabuda2077/Dashboard/releases";
    private const string DashboardReleasesApiUrl = "https://api.github.com/repos/kabuda2077/Dashboard/releases/latest";
    private const int MaxAttempts = 2;
    private static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(20);

    public static string GetCurrentAppVersion() =>
        Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?.Split('+', 2)[0]
        ?? "3.0.0";

    public static HttpClient CreateReleaseHttpClient(HttpMessageHandler? handler = null)
    {
        var version = GetCurrentAppVersion();
        var client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Dashboard", version));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<AppUpdateCheckResult> CheckAppReleaseAsync(
        HttpClient client,
        string? currentVersion = null,
        CancellationToken ct = default)
    {
        var installed = string.IsNullOrWhiteSpace(currentVersion)
            ? GetCurrentAppVersion()
            : currentVersion.Trim();
        using var document = await GetReleaseJsonAsync(client, DashboardReleasesApiUrl, ct).ConfigureAwait(false);
        var root = document.RootElement;
        var tag = ReadTagName(root);
        var available = tag.Length > 0 && CompareSemVer(tag, installed) > 0;
        var htmlUrl = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("html_url", out var urlProp)
            && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString() ?? ""
                : "";
        var releaseUrl = htmlUrl.StartsWith(DashboardReleasesUrl, StringComparison.OrdinalIgnoreCase)
            ? htmlUrl
            : DashboardReleasesUrl;

        return new(installed, tag, releaseUrl, available);
    }

    public static async Task<CoreUpdateCheckResult> CheckReleaseAsync(
        HttpClient client,
        string versionOutput,
        CoreKind kind,
        CancellationToken ct = default)
    {
        var source = CoreUpdateSource.Resolve(versionOutput, kind);
        var repo = CoreUpdateSource.ExtractGitHubRepoSlug(source.ReleaseUrl);
        if (source.Mode == CoreUpdateMode.Unknown || repo.Length == 0)
        {
            throw new InvalidOperationException("upgrade_unknown_source");
        }

        var version = CoreUpdateSource.VersionField(versionOutput, kind);
        if (source.Mode == CoreUpdateMode.Automatic)
        {
            var prerelease = !version.StartsWith('v') && !version.StartsWith('V');
            var installed = prerelease ? version[(version.IndexOf('-') + 1)..] : version[1..];
            var url = prerelease
                ? $"https://api.github.com/repos/{repo}/releases/tags/Prerelease-Alpha"
                : $"https://api.github.com/repos/{repo}/releases/latest";

            using var document = await GetReleaseJsonAsync(client, url, ct).ConfigureAwait(false);
            var root = document.RootElement;
            var tag = ReadTagName(root);
            var target = prerelease
                ? (ExtractRollingBuildVersion(root) is { Length: > 0 } build ? build : tag)
                : tag;
            var available = prerelease
                ? !ReleaseAssetsContainBuild(root, installed)
                : CompareSemVer(target, installed) > 0;
            return new(installed, target, available);
        }

        return await CheckManualReleaseAsync(client, repo, version, kind, ct).ConfigureAwait(false);
    }

    private static async Task<CoreUpdateCheckResult> CheckManualReleaseAsync(
        HttpClient client,
        string repo,
        string version,
        CoreKind kind,
        CancellationToken ct)
    {
        if (kind == CoreKind.SingBox
            && (string.Equals(repo, "SagerNet/sing-box", StringComparison.OrdinalIgnoreCase)
                || string.Equals(repo, "reF1nd/sing-box-releases", StringComparison.OrdinalIgnoreCase)))
        {
            var isPrerelease = SingBoxPrereleaseRegex().IsMatch(version);
            var url = isPrerelease
                ? $"https://api.github.com/repos/{repo}/releases?per_page=10"
                : $"https://api.github.com/repos/{repo}/releases/latest";
            using var doc = await GetReleaseJsonAsync(client, url, ct).ConfigureAwait(false);
            var release = PickLatestReleaseElement(doc.RootElement);
            var target = release.HasValue ? ReadTagName(release.Value) : "";
            var available = target.Length > 0 && CompareSemVer(target, version) > 0;
            return new(version, target, available);
        }

        // Third-party mihomo distributions (Mihomo Smart, TanakaLun mihomo):
        // Inspect recent non-draft core releases and compare by build hash or SemVer.
        var listUrl = $"https://api.github.com/repos/{repo}/releases?per_page=5";
        using var listDoc = await GetReleaseJsonAsync(client, listUrl, ct).ConfigureAwait(false);
        var requireMihomoAssets = string.Equals(repo, "vernesong/mihomo", StringComparison.OrdinalIgnoreCase);
        var latest = PickLatestReleaseElement(listDoc.RootElement, requireMihomoAssets);
        if (!latest.HasValue)
        {
            return new(version, "", false);
        }

        var tag = ReadTagName(latest.Value);
        var targetLabel = ExtractRollingBuildVersion(latest.Value) is { Length: > 0 } rollingBuild
            ? rollingBuild
            : tag;
        var shortHash = ExtractTrailingHexHash(version);
        if (shortHash.Length > 0 && HasAssets(latest.Value))
        {
            var containsCurrent = ReleaseAssetsContainBuild(latest.Value, shortHash)
                || (!ReleaseAssetsContainAnyBuildHash(latest.Value)
                    && ReleaseBodyContainsBuild(latest.Value, version, shortHash));
            return new(version, containsCurrent ? "" : targetLabel, !containsCurrent);
        }

        if (HasNumericSemVer(version) && HasNumericSemVer(tag))
        {
            var available = CompareSemVer(tag, version) > 0;
            return new(version, tag, available);
        }

        return new(version, "", false);
    }

    private static string ReadTagName(JsonElement release) =>
        release.ValueKind == JsonValueKind.Object
        && release.TryGetProperty("tag_name", out var tagProp)
        && tagProp.ValueKind == JsonValueKind.String
            ? tagProp.GetString() ?? ""
            : "";

    private static JsonElement? PickLatestReleaseElement(JsonElement root, bool requireMihomoAssets = false)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            return root;
        }

        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement? fallback = null;
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (item.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            fallback ??= item;
            if (!requireMihomoAssets || ReleaseHasMihomoBinaryAssets(item))
            {
                return item;
            }
        }

        return fallback;
    }

    private static bool ReleaseHasMihomoBinaryAssets(JsonElement release) =>
        release.TryGetProperty("assets", out var assets)
        && assets.ValueKind == JsonValueKind.Array
        && assets.EnumerateArray().Any(asset =>
            asset.TryGetProperty("name", out var name)
            && name.ValueKind == JsonValueKind.String
            && name.GetString()!.StartsWith("mihomo-", StringComparison.OrdinalIgnoreCase));

    private static bool HasAssets(JsonElement release) =>
        release.TryGetProperty("assets", out var assets)
        && assets.ValueKind == JsonValueKind.Array
        && assets.GetArrayLength() > 0;

    private static string ExtractTrailingHexHash(string version)
    {
        var dash = version.LastIndexOf('-');
        if (dash < 0 || dash >= version.Length - 1) return "";
        var suffix = version[(dash + 1)..];
        if (suffix.Length is < 6 or > 40) return "";
        foreach (var ch in suffix)
        {
            if (!Uri.IsHexDigit(ch)) return "";
        }

        return suffix;
    }

    private static bool HasNumericSemVer(string value)
    {
        var (numbers, _) = ParseSemVer(value);
        return numbers.Length >= 2 && numbers.Any(n => n > 0);
    }

    internal static int CompareSemVer(string left, string right)
    {
        var (leftNumbers, leftPre) = ParseSemVer(left);
        var (rightNumbers, rightPre) = ParseSemVer(right);

        var maxLen = Math.Max(leftNumbers.Length, rightNumbers.Length);
        for (var i = 0; i < maxLen; i++)
        {
            var l = i < leftNumbers.Length ? leftNumbers[i] : 0;
            var r = i < rightNumbers.Length ? rightNumbers[i] : 0;
            if (l != r) return l.CompareTo(r);
        }

        if (leftPre.Length == 0 && rightPre.Length == 0) return 0;
        if (leftPre.Length == 0) return 1;
        if (rightPre.Length == 0) return -1;
        return ComparePrerelease(leftPre, rightPre);
    }

    private static int ComparePrerelease(string leftPre, string rightPre)
    {
        var leftParts = leftPre.Split(['.', '-'], StringSplitOptions.RemoveEmptyEntries);
        var rightParts = rightPre.Split(['.', '-'], StringSplitOptions.RemoveEmptyEntries);
        var minLen = Math.Min(leftParts.Length, rightParts.Length);
        for (var i = 0; i < minLen; i++)
        {
            var leftIsNum = long.TryParse(leftParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var leftNum);
            var rightIsNum = long.TryParse(rightParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var rightNum);
            if (leftIsNum && rightIsNum)
            {
                if (leftNum != rightNum) return leftNum.CompareTo(rightNum);
                continue;
            }

            if (leftIsNum != rightIsNum)
            {
                return leftIsNum ? -1 : 1;
            }

            var cmp = string.Compare(leftParts[i], rightParts[i], StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static (int[] Numbers, string Prerelease) ParseSemVer(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var plusIndex = trimmed.IndexOf('+');
        if (plusIndex >= 0) trimmed = trimmed[..plusIndex];

        var dashIndex = trimmed.IndexOf('-');
        var corePart = dashIndex >= 0 ? trimmed[..dashIndex] : trimmed;
        var prerelease = dashIndex >= 0 ? trimmed[(dashIndex + 1)..] : "";

        // Handle prefixes like "TanakaLun-v1.19.0" by extracting the first numeric segment group.
        if (corePart.Length > 0 && !char.IsAsciiDigit(corePart[0]))
        {
            var digitStart = trimmed.IndexOfAny(['0', '1', '2', '3', '4', '5', '6', '7', '8', '9']);
            if (digitStart > 0)
            {
                trimmed = trimmed[digitStart..];
                dashIndex = trimmed.IndexOf('-');
                corePart = dashIndex >= 0 ? trimmed[..dashIndex] : trimmed;
                prerelease = dashIndex >= 0 ? trimmed[(dashIndex + 1)..] : "";
            }
        }

        // Treat bare trailing "-reF1nd" suffix as distribution marker rather than a prerelease tag,
        // so stable "v1.14.6-reF1nd" outranks prerelease "v1.14.6-alpha.1-reF1nd".
        if (string.Equals(prerelease, "reF1nd", StringComparison.OrdinalIgnoreCase))
        {
            prerelease = "";
        }
        else if (prerelease.EndsWith("-reF1nd", StringComparison.OrdinalIgnoreCase))
        {
            prerelease = prerelease[..^"-reF1nd".Length];
        }

        var segments = corePart.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var numbers = new int[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            _ = int.TryParse(segments[i], out numbers[i]);
        }

        return (numbers, prerelease);
    }

    private static bool ReleaseAssetsContainBuild(JsonElement release, string marker) =>
        marker.Length > 0
        && release.TryGetProperty("assets", out var assets)
        && assets.ValueKind == JsonValueKind.Array
        && assets.EnumerateArray().Any(asset =>
            asset.TryGetProperty("name", out var name)
            && name.ValueKind == JsonValueKind.String
            && name.GetString()!.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static bool ReleaseAssetsContainAnyBuildHash(JsonElement release) =>
        release.TryGetProperty("assets", out var assets)
        && assets.ValueKind == JsonValueKind.Array
        && assets.EnumerateArray().Any(asset =>
            asset.TryGetProperty("name", out var name)
            && name.ValueKind == JsonValueKind.String
            && RollingBuildInAssetRegex().IsMatch(name.GetString()!));

    private static bool ReleaseBodyContainsBuild(JsonElement release, string version, string shortHash)
    {
        if (!release.TryGetProperty("body", out var bodyProp) || bodyProp.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var body = bodyProp.GetString();
        if (string.IsNullOrWhiteSpace(body)) return false;

        return (version.Length > 0 && body.Contains(version, StringComparison.OrdinalIgnoreCase))
            || (shortHash.Length > 0 && body.Contains(shortHash, StringComparison.OrdinalIgnoreCase));
    }

    private static string ExtractRollingBuildVersion(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return "";
        }

        foreach (var asset in assets.EnumerateArray())
        {
            if (!asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) continue;
            var match = RollingBuildInAssetRegex().Match(name.GetString()!);
            if (match.Success)
            {
                return match.Groups["build"].Value;
            }
        }

        return "";
    }

    [GeneratedRegex(@"-(?:alpha|beta|rc)(?:[.-]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SingBoxPrereleaseRegex();

    [GeneratedRegex(@"(?:^|-)(?<build>(?:alpha-smart|alpha|beta|meta)-[0-9a-f]{6,40})(?:\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex RollingBuildInAssetRegex();

    private static async Task<JsonDocument> GetReleaseJsonAsync(
        HttpClient client,
        string requestUrl,
        CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(RequestBudget);

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                using var response = await client.GetAsync(
                    requestUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    budget.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false);
                return await JsonDocument.ParseAsync(stream, cancellationToken: budget.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < MaxAttempts && !budget.IsCancellationRequested && IsTransient(ex))
            {
                HostLogger.Diagnostic("upgrade", $"Release check attempt {attempt}/{MaxAttempts} failed: {ex.Message}");
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), budget.Token).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Failed to fetch release metadata.");
    }

    private static bool IsTransient(Exception ex)
    {
        if (ex is HttpRequestException { StatusCode: { } statusCode })
        {
            var code = (int)statusCode;
            return code is 408 or 429 || code >= 500;
        }

        return ex is HttpRequestException or IOException or JsonException;
    }
}

internal sealed record MihomoUpgradeResult(bool Ok, bool AlreadyLatest, string? ErrorCode, string? Detail);

internal static partial class MihomoUpgradeClient
{
    public static readonly TimeSpan UpgradeTimeout = TimeSpan.FromMinutes(10);

    public static async Task<MihomoUpgradeResult> UpgradeAsync(
        HttpClient client,
        string apiUrl,
        string secret,
        CancellationToken ct = default)
    {
        if (!TryBuildUpgradeUri(apiUrl, out var uri))
        {
            return new(false, false, "controller_invalid", apiUrl);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(UpgradeTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        if (!string.IsNullOrWhiteSpace(secret)
            && AuthenticationHeaderValue.TryParse("Bearer " + secret.Trim(), out var auth))
        {
            request.Headers.Authorization = auth;
        }

        HostLogger.Info("upgrade", $"Requesting mihomo self-upgrade via {uri}.");
        using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            HostLogger.Info("upgrade", $"mihomo self-upgrade request succeeded (HTTP {(int)response.StatusCode}).");
            return new(true, false, null, null);
        }

        var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        var detail = ExtractErrorMessage(body);
        if (IsAlreadyLatestMessage(detail))
        {
            var version = ExtractVersion(detail);
            HostLogger.Info("upgrade", $"mihomo is already latest ({version}).");
            return new(true, true, "upgrade_already_latest", version);
        }

        var statusCode = (int)response.StatusCode;
        var errorCode = statusCode switch
        {
            401 => "upgrade_unauthorized",
            403 => "upgrade_forbidden",
            404 => "upgrade_unsupported",
            _ => "upgrade_failed"
        };

        var diagnostic = string.IsNullOrWhiteSpace(detail)
            ? response.ReasonPhrase ?? $"HTTP {statusCode}"
            : detail;
        HostLogger.Warn("upgrade", $"mihomo upgrade API returned HTTP {statusCode}: {diagnostic}");
        return new(false, false, errorCode, diagnostic);
    }

    internal static bool TryBuildUpgradeUri(string apiUrl, out Uri? upgradeUri)
    {
        upgradeUri = null;
        if (!Uri.TryCreate(apiUrl?.Trim(), UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var builder = new UriBuilder(baseUri)
        {
            Path = $"{baseUri.AbsolutePath.TrimEnd('/')}/upgrade",
            Query = string.Empty,
            Fragment = string.Empty
        };
        upgradeUri = builder.Uri;
        return true;
    }

    internal static string ExtractErrorMessage(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody)) return "";
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString()?.Trim() ?? "";
            }
        }
        catch (JsonException) { }

        return responseBody.Trim();
    }

    private static bool IsAlreadyLatestMessage(string message) =>
        message.Contains("already using latest version", StringComparison.OrdinalIgnoreCase)
        || message.Contains("already the latest version", StringComparison.OrdinalIgnoreCase);

    private static string ExtractVersion(string message)
    {
        var match = VersionInMessageRegex().Match(message);
        return match.Success ? match.Groups["version"].Value : "";
    }

    [GeneratedRegex(@"(?:version\s+)?(?<version>v?\d+\.\d+\.\d+(?:[-+.][A-Za-z0-9.-]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionInMessageRegex();
}
