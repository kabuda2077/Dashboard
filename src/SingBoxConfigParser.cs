using System.Text.Json;

namespace Dashboard;

internal static class SingBoxConfigParser
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    internal static JsonDocument Parse(string json) => JsonDocument.Parse(json, ParseOptions);

    internal static bool? ReadTunEnabled(string configPath)
    {
        try
        {
            using var json = Parse(File.ReadAllText(configPath));
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!json.RootElement.TryGetProperty("inbounds", out var inbounds)) return false;
            if (inbounds.ValueKind != JsonValueKind.Array) return null;
            var hasTun = false;
            foreach (var item in inbounds.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(type.GetString())) return null;
                var disabled = false;
                var enabled = true;
                if (item.TryGetProperty("disabled", out var disabledValue))
                {
                    if (disabledValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                    disabled = disabledValue.GetBoolean();
                }
                if (item.TryGetProperty("enabled", out var enabledValue))
                {
                    if (enabledValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                    enabled = enabledValue.GetBoolean();
                }
                hasTun |= type.GetString() == "tun" && !disabled && enabled;
            }
            return hasTun;
        }
        catch { return null; }
    }
}
