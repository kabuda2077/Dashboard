namespace Dashboard;

internal sealed record AppUpdateResult(
    string CurrentVersion,
    string LatestVersion,
    bool UpdateAvailable);

internal static class AppUpdateChecker
{
    internal const string LatestReleaseApiUrl = "https://api.github.com/repos/kabuda2077/Dashboard/releases/latest";
    internal const string ReleasesPageUrl = "https://github.com/kabuda2077/Dashboard/releases/latest";

    public static async Task<AppUpdateResult> CheckAsync(
        string currentVersion,
        HttpClient? client = null,
        CancellationToken cancellationToken = default)
    {
        client ??= CoreUpgradeSupport.SharedClient;
        using var document = await CoreUpgradeSupport.GetReleaseJsonAsync(
            client, LatestReleaseApiUrl, cancellationToken).ConfigureAwait(false);
        var tagName = document.RootElement.TryGetProperty("tag_name", out var tagProperty)
            ? tagProperty.GetString() ?? ""
            : "";
        var latestVersion = DashboardVersion.NormalizeVersion(tagName);
        var normalizedCurrent = DashboardVersion.NormalizeVersion(currentVersion);
        if (string.IsNullOrWhiteSpace(latestVersion))
        {
            throw new InvalidDataException("GitHub Release 没有有效的版本号。");
        }

        if (string.IsNullOrWhiteSpace(normalizedCurrent))
        {
            throw new InvalidDataException("当前 Dashboard 版本号无效。");
        }

        return new AppUpdateResult(
            normalizedCurrent,
            latestVersion,
            DashboardVersion.CompareVersions(latestVersion, normalizedCurrent) > 0);
    }
}
