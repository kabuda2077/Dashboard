using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dashboard;

internal enum CoreKind
{
    Mihomo,
    SingBox
}

internal sealed record CoreProfile(string ExePath, string ConfigPath);

internal sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

internal sealed record AppSettings
{
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string ActiveCore { get; init; } = "mihomo";
    public CoreProfile Mihomo { get; init; } = new("", "");
    public CoreProfile SingBox { get; init; } = new("", "");
    public bool AutoStart { get; init; }
    public bool StartCoreOnLaunch { get; init; }
    public bool CloseToTray { get; init; } = true;
    public bool? OnboardingCompleted { get; init; }
    public string? Language { get; init; }
    public WindowPlacement? WindowPlacement { get; init; }

    public static string AppDirectory => Path.GetFullPath(AppContext.BaseDirectory);
    public static string ResourcesDirectory => Path.Combine(AppDirectory, "resources");
    public static string DashboardDirectory => Path.Combine(ResourcesDirectory, "dashboard");
    public static string WebViewDataDirectory => Path.Combine(ResourcesDirectory, "webview");
    public static string IconCacheDirectory => Path.Combine(ResourcesDirectory, "icons");
    public static string LogDirectory => Path.Combine(ResourcesDirectory, "logs");

    public CoreKind ActiveCoreKind => ParseCoreKind(ActiveCore);

    public bool NeedsOnboarding => OnboardingCompleted == false;

    public CoreProfile GetProfile(CoreKind kind) => kind == CoreKind.SingBox ? SingBox : Mihomo;

    public AppSettings WithProfile(CoreKind kind, CoreProfile profile) =>
        kind == CoreKind.SingBox ? this with { SingBox = profile } : this with { Mihomo = profile };

    public static CoreKind ParseCoreKind(string? value) =>
        string.Equals(value, "sing-box", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "singbox", StringComparison.OrdinalIgnoreCase)
            ? CoreKind.SingBox
            : CoreKind.Mihomo;

    public static string WireCoreKind(CoreKind kind) => kind == CoreKind.SingBox ? "sing-box" : "mihomo";

    public static AppSettings CreateDefault(string appDirectory)
    {
        var root = Path.GetFullPath(appDirectory);
        var defaultMihomoExe = Path.Combine(root, "mihomo.exe");
        var defaultMihomoConfig = Path.Combine(root, "config.yaml");
        var defaultSingBoxExe = Path.Combine(root, "sing-box.exe");
        var defaultSingBoxConfig = Path.Combine(root, "config.json");

        var mihomo = new CoreProfile(
            File.Exists(defaultMihomoExe) ? defaultMihomoExe : "",
            File.Exists(defaultMihomoConfig) ? defaultMihomoConfig : "");
        var singBox = new CoreProfile(
            File.Exists(defaultSingBoxExe) ? defaultSingBoxExe : "",
            File.Exists(defaultSingBoxConfig) ? defaultSingBoxConfig : "");
        var mihomoReady = !string.IsNullOrWhiteSpace(mihomo.ExePath) && !string.IsNullOrWhiteSpace(mihomo.ConfigPath);
        var singBoxReady = !string.IsNullOrWhiteSpace(singBox.ExePath) && !string.IsNullOrWhiteSpace(singBox.ConfigPath);

        return new AppSettings
        {
            SchemaVersion = CurrentSchemaVersion,
            ActiveCore = mihomoReady ? "mihomo" : (singBoxReady ? "sing-box" : "mihomo"),
            Mihomo = mihomo,
            SingBox = singBox,
            AutoStart = false,
            StartCoreOnLaunch = false,
            CloseToTray = true,
            OnboardingCompleted = mihomoReady || singBoxReady,
            Language = null,
            WindowPlacement = null
        };
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

internal sealed class AppSettingsLoadException(string filePath, Exception innerException)
    : Exception($"Failed to load settings from '{filePath}': {innerException.Message}", innerException)
{
    public string FilePath { get; } = filePath;
}

internal sealed class SettingsStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _lock = new();
    private readonly string _filePath;
    private AppSettings _current;

    public SettingsStore(string? appDirectory = null)
    {
        var directory = Path.GetFullPath(appDirectory ?? AppSettings.AppDirectory);
        _filePath = Path.Combine(directory, "settings.json");

        if (!File.Exists(_filePath))
        {
            _current = AppSettings.CreateDefault(directory);
            WriteAtomically(_filePath, JsonSerializer.Serialize(_current, AppSettingsJsonContext.Default.AppSettings));
            return;
        }

        try
        {
            var raw = File.ReadAllText(_filePath, Utf8NoBom);
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("Settings root must be a JSON object.");
            }

            if (doc.RootElement.TryGetProperty("schemaVersion", out var versionProp)
                && (versionProp.ValueKind != JsonValueKind.Number || versionProp.GetInt32() != AppSettings.CurrentSchemaVersion))
            {
                throw new JsonException($"Unsupported schemaVersion: {versionProp.GetRawText()}");
            }

            var loaded = JsonSerializer.Deserialize(raw, AppSettingsJsonContext.Default.AppSettings)
                ?? throw new JsonException("Deserialized settings was null.");

            _current = Sanitize(loaded);
        }
        catch (Exception ex)
        {
            // Never overwrite a damaged or incompatible settings file.
            throw new AppSettingsLoadException(_filePath, ex);
        }
    }

    public string FilePath => _filePath;

    public AppSettings Current
    {
        get
        {
            lock (_lock) return _current;
        }
    }

    public event EventHandler<AppSettings>? Changed;

    public AppSettings Update(Func<AppSettings, AppSettings> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        AppSettings next;
        lock (_lock)
        {
            next = Sanitize(mutator(_current));
            var json = JsonSerializer.Serialize(next, AppSettingsJsonContext.Default.AppSettings);
            WriteAtomically(_filePath, json);
            _current = next;
        }

        Changed?.Invoke(this, next);
        return next;
    }

    private static AppSettings Sanitize(AppSettings value) => value with
    {
        SchemaVersion = AppSettings.CurrentSchemaVersion,
        ActiveCore = AppSettings.WireCoreKind(value.ActiveCoreKind),
        Mihomo = new CoreProfile(NormalizePath(value.Mihomo?.ExePath), NormalizePath(value.Mihomo?.ConfigPath)),
        SingBox = new CoreProfile(NormalizePath(value.SingBox?.ExePath), NormalizePath(value.SingBox?.ConfigPath)),
        Language = string.IsNullOrWhiteSpace(value.Language) ? null : HostStrings.NormalizeLanguage(value.Language),
        WindowPlacement = SanitizePlacement(value.WindowPlacement)
    };

    private static string NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return value.Trim();
    }

    private static WindowPlacement? SanitizePlacement(WindowPlacement? placement)
    {
        if (placement is null || placement.Width <= 0 || placement.Height <= 0) return null;
        if (placement.X < -32768 || placement.X > 32768 || placement.Y < -32768 || placement.Y > 32768
            || placement.Width > 32768 || placement.Height > 32768)
        {
            return null;
        }

        return placement;
    }

    internal static void WriteAtomically(string path, string content)
    {
        var directory = Path.GetDirectoryName(path) ?? ".";
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, Utf8NoBom))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch { }
            }
        }
    }
}
