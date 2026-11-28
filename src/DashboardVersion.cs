using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Dashboard;

internal static partial class DashboardVersion
{
    public static string Current { get; } = ReadCurrentVersion();

    internal static string NormalizeVersion(string value)
    {
        var match = VersionPattern().Match(value.Trim());
        if (!match.Success)
        {
            return "";
        }

        return $"{int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)}.{int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)}.{int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)}";
    }

    internal static int CompareVersions(string left, string right)
    {
        var leftVersion = ParseVersion(left);
        var rightVersion = ParseVersion(right);
        return leftVersion.CompareTo(rightVersion);
    }

    private static Version ParseVersion(string value)
    {
        var normalized = NormalizeVersion(value);
        return Version.TryParse(normalized, out var version)
            ? version
            : throw new FormatException($"无效版本号：{value}");
    }

    private static string ReadCurrentVersion()
    {
        var informationalVersion = typeof(DashboardVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        var normalized = NormalizeVersion(informationalVersion ?? "");
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            return normalized;
        }

        var version = typeof(DashboardVersion).Assembly.GetName().Version;
        return version is null
            ? "0.0.0"
            : $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
    }

    [GeneratedRegex(@"^[vV]?(\d+)\.(\d+)\.(\d+)(?:[-+].*)?$")]
    private static partial Regex VersionPattern();
}
