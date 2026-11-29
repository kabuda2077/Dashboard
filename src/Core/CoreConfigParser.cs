using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dashboard.Core;

internal sealed record ParsedCoreConfig(
    string ApiUrl,
    string Secret,
    bool? TunEnabled,
    string? ErrorCode);

internal static partial class CoreConfigParser
{
    private readonly record struct ConfigCacheKey(CoreKind Kind, string FullPath, long LastWriteTicksUtc, long Length);

    private static readonly Lock CacheLock = new();
    private static ConfigCacheKey? _cachedKey;
    private static ParsedCoreConfig? _cachedValue;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ParsedCoreConfig ParseFile(CoreKind kind, string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath))
        {
            return new ParsedCoreConfig("", "", null, "config_path_empty");
        }

        string fullPath;
        FileInfo info;
        try
        {
            fullPath = Path.GetFullPath(configPath);
            info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                return new ParsedCoreConfig("", "", null, "config_not_found");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new ParsedCoreConfig("", "", null, "config_read_failed");
        }

        var key = new ConfigCacheKey(kind, fullPath, info.LastWriteTimeUtc.Ticks, info.Length);
        lock (CacheLock)
        {
            if (_cachedKey == key && _cachedValue is not null)
            {
                return _cachedValue;
            }
        }

        try
        {
            var content = File.ReadAllText(fullPath);
            var parsed = kind == CoreKind.SingBox
                ? ParseSingBoxJson(content)
                : ParseMihomoYaml(content);

            lock (CacheLock)
            {
                _cachedKey = key;
                _cachedValue = parsed;
            }

            return parsed;
        }
        catch (IOException)
        {
            return new ParsedCoreConfig("", "", null, "config_read_failed");
        }
        catch (UnauthorizedAccessException)
        {
            return new ParsedCoreConfig("", "", null, "config_read_failed");
        }
    }

    public static ParsedCoreConfig ParseMihomoYaml(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return new ParsedCoreConfig("", "", false, "controller_missing");
        }

        string? rawController = null;
        string secret = "";
        var tunEnabled = false;
        var inTunBlock = false;
        int? tunChildIndent = null;

        foreach (var rawLine in yaml.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            var indent = CountLeadingSpaces(line);
            if (indent == 0)
            {
                inTunBlock = false;
                tunChildIndent = null;

                var controllerMatch = MihomoControllerRegex().Match(line);
                if (controllerMatch.Success)
                {
                    rawController = ParseYamlScalar(controllerMatch.Groups[1].Value);
                    continue;
                }

                var secretMatch = MihomoSecretRegex().Match(line);
                if (secretMatch.Success)
                {
                    secret = ParseYamlScalar(secretMatch.Groups[1].Value);
                    continue;
                }

                var tunMatch = MihomoTunRegex().Match(line);
                if (tunMatch.Success)
                {
                    var rest = ParseYamlScalar(tunMatch.Groups[1].Value);
                    if (rest.StartsWith('{'))
                    {
                        var inlineEnable = MihomoInlineEnableRegex().Match(rest);
                        if (inlineEnable.Success)
                        {
                            tunEnabled = ParseYamlBool(inlineEnable.Groups[1].Value);
                        }
                    }
                    else if (rest.Length == 0)
                    {
                        inTunBlock = true;
                    }
                }

                continue;
            }

            if (inTunBlock)
            {
                tunChildIndent ??= indent;
                if (indent == tunChildIndent)
                {
                    var enableMatch = MihomoEnableRegex().Match(trimmed);
                    if (enableMatch.Success)
                    {
                        tunEnabled = ParseYamlBool(ParseYamlScalar(enableMatch.Groups[1].Value));
                    }
                }
            }
        }

        var apiUrl = NormalizeControllerAddress(rawController);
        if (string.IsNullOrEmpty(apiUrl))
        {
            return new ParsedCoreConfig("", secret, tunEnabled, string.IsNullOrWhiteSpace(rawController) ? "controller_missing" : "controller_invalid");
        }

        return new ParsedCoreConfig(apiUrl, secret, tunEnabled, null);
    }

    public static ParsedCoreConfig ParseSingBoxJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ParsedCoreConfig("", "", null, "config_invalid");
        }

        try
        {
            using var doc = JsonDocument.Parse(json, JsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new ParsedCoreConfig("", "", null, "config_invalid");
            }

            var tunEnabled = ReadSingBoxTunEnabled(doc.RootElement);
            string? rawController = null;
            string secret = "";

            if (doc.RootElement.TryGetProperty("experimental", out var experimental)
                && experimental.ValueKind == JsonValueKind.Object
                && experimental.TryGetProperty("clash_api", out var clashApi)
                && clashApi.ValueKind == JsonValueKind.Object)
            {
                if (clashApi.TryGetProperty("external_controller", out var controllerProp)
                    && controllerProp.ValueKind == JsonValueKind.String)
                {
                    rawController = controllerProp.GetString();
                }

                if (clashApi.TryGetProperty("secret", out var secretProp)
                    && secretProp.ValueKind == JsonValueKind.String)
                {
                    secret = secretProp.GetString() ?? "";
                }
            }

            var apiUrl = NormalizeControllerAddress(rawController);
            if (string.IsNullOrEmpty(apiUrl))
            {
                return new ParsedCoreConfig(
                    "",
                    secret,
                    tunEnabled,
                    string.IsNullOrWhiteSpace(rawController) ? "controller_missing" : "controller_invalid");
            }

            return new ParsedCoreConfig(apiUrl, secret, tunEnabled, null);
        }
        catch (JsonException)
        {
            return new ParsedCoreConfig("", "", null, "config_invalid");
        }
    }

    internal static string NormalizeControllerAddress(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var value = raw.Trim();
        var scheme = "http";

        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            value = value[7..];
        }
        else if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "https";
            value = value[8..];
        }

        // Strip trailing path slashes if any.
        var slashIndex = value.IndexOf('/');
        if (slashIndex >= 0)
        {
            value = value[..slashIndex];
        }

        if (value.Length == 0) return "";

        string host;
        string portText;

        if (value[0] == ':')
        {
            host = "127.0.0.1";
            portText = value[1..];
        }
        else if (value[0] == '[')
        {
            var closeBracket = value.IndexOf(']');
            if (closeBracket < 0 || closeBracket + 1 >= value.Length || value[closeBracket + 1] != ':')
            {
                return "";
            }

            host = value[1..closeBracket];
            portText = value[(closeBracket + 2)..];
            if (host is "::" or "0:0:0:0:0:0:0:0")
            {
                host = "::1";
            }
        }
        else
        {
            var lastColon = value.LastIndexOf(':');
            if (lastColon <= 0 || lastColon == value.Length - 1)
            {
                return "";
            }

            host = value[..lastColon];
            portText = value[(lastColon + 1)..];
        }

        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            return "";
        }

        if (host is "0.0.0.0" or "*")
        {
            host = "127.0.0.1";
        }
        else if (host.Contains(':'))
        {
            host = $"[{host}]";
        }

        var candidate = $"{scheme}://{host}:{port}";
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0)
        {
            return "";
        }

        return $"{uri.Scheme}://{uri.Authority}";
    }

    private static string ParseYamlScalar(string raw)
    {
        var value = raw.Trim();
        if (value.Length == 0) return "";

        if (value[0] == '"')
        {
            var end = FindClosingDoubleQuote(value);
            if (end > 0)
            {
                return value[1..end].Replace("\\\"", "\"").Replace("\\\\", "\\");
            }

            return value.Trim('"');
        }

        if (value[0] == '\'')
        {
            var end = value.IndexOf('\'', 1);
            if (end > 0)
            {
                return value[1..end].Replace("''", "'");
            }

            return value.Trim('\'');
        }

        // Unquoted scalar: strip inline YAML comment preceded by whitespace.
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '#' && (i == 0 || char.IsWhiteSpace(value[i - 1])))
            {
                value = value[..i].TrimEnd();
                break;
            }
        }

        return value;
    }

    private static int FindClosingDoubleQuote(string value)
    {
        for (var i = 1; i < value.Length; i++)
        {
            if (value[i] == '\\')
            {
                i++;
                continue;
            }

            if (value[i] == '"') return i;
        }

        return -1;
    }

    private static bool? ReadSingBoxTunEnabled(JsonElement root)
    {
        if (!root.TryGetProperty("inbounds", out var inbounds)) return false;
        if (inbounds.ValueKind != JsonValueKind.Array) return null;

        var hasTun = false;
        foreach (var item in inbounds.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("type", out var typeProp)
                || typeProp.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(typeProp.GetString()))
            {
                return null;
            }

            var disabled = false;
            var enabled = true;
            if (item.TryGetProperty("disabled", out var disabledProp))
            {
                if (disabledProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                disabled = disabledProp.GetBoolean();
            }

            if (item.TryGetProperty("enabled", out var enabledProp))
            {
                if (enabledProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                enabled = enabledProp.GetBoolean();
            }

            hasTun |= string.Equals(typeProp.GetString(), "tun", StringComparison.Ordinal) && !disabled && enabled;
        }

        return hasTun;
    }

    private static int CountLeadingSpaces(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    private static bool ParseYamlBool(string value) =>
        value.Equals("true", StringComparison.OrdinalIgnoreCase)
        || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
        || value.Equals("on", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^external-controller\s*:\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex MihomoControllerRegex();

    [GeneratedRegex(@"^secret\s*:\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex MihomoSecretRegex();

    [GeneratedRegex(@"^tun\s*:\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex MihomoTunRegex();

    [GeneratedRegex(@"^enable\s*:\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex MihomoEnableRegex();

    [GeneratedRegex(@"(?:^|[{,\s])enable\s*:\s*([A-Za-z0-9_""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex MihomoInlineEnableRegex();
}
