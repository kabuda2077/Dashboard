using System.Text.Json;
using System.Text.Json.Serialization;
using Dashboard.Core;
using Dashboard.Diagnostics;

namespace Dashboard.Bridge;

internal sealed record BridgeRequest
{
    public string? Id { get; init; }
    public string Type { get; init; } = "";
    public string? Core { get; init; }
    public string? ExePath { get; init; }
    public string? ConfigPath { get; init; }
    public string? Option { get; init; }
    public bool? Value { get; init; }
    public string? Language { get; init; }
    public string? Target { get; init; }
    public string? Edge { get; init; }
}

internal sealed record CoreProfileDto(string ExePath, string ConfigPath);

internal sealed record HostStatePayload(
    string ActiveCore,
    CoreProfileDto Mihomo,
    CoreProfileDto SingBox,
    bool AutoStart,
    bool StartCoreOnLaunch,
    bool CloseToTray,
    string Language,
    string CoreStatus,
    string ApiStatus,
    string ApiUrl,
    string Secret,
    string CoreVersion,
    bool? SingBoxTunEnabled,
    string? ConfigError,
    long RuntimeEpoch,
    int? ProcessId,
    bool WindowMaximized,
    string Logs);

internal sealed record BridgeEventMessage(
    string Type,
    string? Id = null,
    bool? Ok = null,
    string? ErrorCode = null,
    string? Detail = null,
    string? Path = null,
    HostStatePayload? State = null,
    string? Chunk = null,
    bool? Maximized = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BridgeRequest))]
[JsonSerializable(typeof(BridgeEventMessage))]
[JsonSerializable(typeof(HostStatePayload))]
[JsonSerializable(typeof(CoreProfileDto))]
internal sealed partial class BridgeJsonContext : JsonSerializerContext;

internal sealed class WebBridge
{
    private readonly SettingsStore _settings;
    private readonly CoreManager _core;
    private readonly Func<bool> _isWindowMaximized;
    private readonly Action<string> _postJson;
    private readonly Func<CoreKind, bool, string?> _chooseFile;
    private readonly Action<CoreKind, bool> _openLocation;
    private readonly Action<string, string?> _windowCommand;
    private readonly Action<string> _languageChanged;

    public WebBridge(
        SettingsStore settings,
        CoreManager core,
        Func<bool> isWindowMaximized,
        Action<string> postJson,
        Func<CoreKind, bool, string?> chooseFile,
        Action<CoreKind, bool> openLocation,
        Action<string, string?> windowCommand,
        Action<string> languageChanged)
    {
        _settings = settings;
        _core = core;
        _isWindowMaximized = isWindowMaximized;
        _postJson = postJson;
        _chooseFile = chooseFile;
        _openLocation = openLocation;
        _windowCommand = windowCommand;
        _languageChanged = languageChanged;
    }

    public HostStatePayload BuildStatePayload(bool includeLogs = true)
    {
        var settings = _settings.Current;
        var runtime = _core.GetSnapshot();

        return new HostStatePayload(
            ActiveCore: AppSettings.WireCoreKind(runtime.ActiveCore),
            Mihomo: new CoreProfileDto(settings.Mihomo.ExePath, settings.Mihomo.ConfigPath),
            SingBox: new CoreProfileDto(settings.SingBox.ExePath, settings.SingBox.ConfigPath),
            AutoStart: settings.AutoStart,
            StartCoreOnLaunch: settings.StartCoreOnLaunch,
            CloseToTray: settings.CloseToTray,
            Language: HostStrings.Language,
            CoreStatus: runtime.Status switch
            {
                CoreRuntimeStatus.Starting => "starting",
                CoreRuntimeStatus.Running => "running",
                CoreRuntimeStatus.Stopping => "stopping",
                _ => "stopped"
            },
            ApiStatus: runtime.ApiStatus,
            ApiUrl: runtime.ApiUrl,
            Secret: runtime.Secret,
            CoreVersion: runtime.CoreVersion,
            SingBoxTunEnabled: runtime.SingBoxTunEnabled,
            ConfigError: runtime.ConfigError,
            RuntimeEpoch: runtime.RuntimeEpoch,
            ProcessId: runtime.ProcessId,
            WindowMaximized: _isWindowMaximized(),
            Logs: includeLogs ? _core.GetLogTail() : "");
    }

    public void PushState() => Post(new BridgeEventMessage("hostState", State: BuildStatePayload()));

    public void PushLogAppend(string chunk) => Post(new BridgeEventMessage("coreLog", Chunk: chunk));

    public void PushWindowState(bool maximized) => Post(new BridgeEventMessage("windowState", Maximized: maximized));

    public async Task HandleMessageAsync(string rawJson)
    {
        BridgeRequest? request;
        try
        {
            request = JsonSerializer.Deserialize(rawJson, BridgeJsonContext.Default.BridgeRequest);
        }
        catch (JsonException ex)
        {
            HostLogger.Warn("bridge", $"Invalid bridge JSON: {ex.Message}");
            return;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Type))
        {
            return;
        }

        try
        {
            switch (request.Type)
            {
                case "getState":
                    Reply(request.Id, true, state: BuildStatePayload());
                    break;

                case "saveProfile":
                    HandleSaveProfile(request);
                    break;

                case "setOption":
                    HandleSetOption(request);
                    break;

                case "setLanguage":
                    HandleSetLanguage(request);
                    break;

                case "startCore":
                    {
                        var (ok, code, detail) = await _core.StartAsync();
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "stopCore":
                    {
                        var (ok, code, detail) = await _core.StopAsync();
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "restartCore":
                    {
                        var (ok, code, detail) = await _core.RestartAsync();
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "switchCore":
                    {
                        var target = AppSettings.ParseCoreKind(request.Core);
                        var (ok, code, detail) = await _core.SwitchCoreAsync(target);
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "clearCoreLogs":
                    _core.ClearLogs();
                    Reply(request.Id, true, state: BuildStatePayload());
                    break;

                case "chooseFile":
                    {
                        var kind = AppSettings.ParseCoreKind(request.Core);
                        var isConfig = string.Equals(request.Target, "config", StringComparison.OrdinalIgnoreCase);
                        var picked = _chooseFile(kind, isConfig);
                        if (!string.IsNullOrEmpty(picked))
                        {
                            _settings.Update(s =>
                            {
                                var profile = s.GetProfile(kind);
                                var updated = isConfig
                                    ? profile with { ConfigPath = picked }
                                    : profile with { ExePath = picked };
                                return s.WithProfile(kind, updated);
                            });
                        }

                        Reply(request.Id, true, path: picked, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "openLocation":
                    {
                        var kind = AppSettings.ParseCoreKind(request.Core);
                        var isConfig = string.Equals(request.Target, "config", StringComparison.OrdinalIgnoreCase);
                        _openLocation(kind, isConfig);
                        Reply(request.Id, true);
                        break;
                    }

                case "windowDrag":
                case "windowResize":
                case "windowMinimize":
                case "windowToggleMaximize":
                case "windowClose":
                    _windowCommand(request.Type, request.Edge);
                    if (!string.IsNullOrEmpty(request.Id)) Reply(request.Id, true);
                    break;

                default:
                    Reply(request.Id, false, "unknown_command", request.Type);
                    break;
            }
        }
        catch (Exception ex)
        {
            HostLogger.Error("bridge", $"Bridge command '{request.Type}' failed.", ex);
            Reply(request.Id, false, "command_failed", ex.Message);
        }
    }

    private void HandleSaveProfile(BridgeRequest request)
    {
        var kind = AppSettings.ParseCoreKind(request.Core);
        _settings.Update(s =>
        {
            var current = s.GetProfile(kind);
            var updated = new CoreProfile(
                request.ExePath ?? current.ExePath,
                request.ConfigPath ?? current.ConfigPath);
            return s.WithProfile(kind, updated);
        });
        Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
    }

    private void HandleSetOption(BridgeRequest request)
    {
        if (request.Value is null || string.IsNullOrWhiteSpace(request.Option))
        {
            Reply(request.Id, false, "invalid_argument");
            return;
        }

        var value = request.Value.Value;
        switch (request.Option)
        {
            case "startCoreOnLaunch":
                _settings.Update(s => s with { StartCoreOnLaunch = value });
                break;
            case "closeToTray":
                _settings.Update(s => s with { CloseToTray = value });
                break;
            case "autoStart":
                _settings.Update(s => s with { AutoStart = value });
                break;
            default:
                Reply(request.Id, false, "unknown_option", request.Option);
                return;
        }

        Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
    }

    private void HandleSetLanguage(BridgeRequest request)
    {
        var normalized = HostStrings.NormalizeLanguage(request.Language);
        HostStrings.SetLanguage(normalized);
        _settings.Update(s => s with { Language = normalized });
        _languageChanged(normalized);
        Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
    }

    private void Reply(
        string? id,
        bool ok,
        string? errorCode = null,
        string? detail = null,
        string? path = null,
        HostStatePayload? state = null)
    {
        if (string.IsNullOrEmpty(id)) return;
        Post(new BridgeEventMessage("response", Id: id, Ok: ok, ErrorCode: errorCode, Detail: detail, Path: path, State: state));
    }

    private void Post(BridgeEventMessage message)
    {
        _postJson(JsonSerializer.Serialize(message, BridgeJsonContext.Default.BridgeEventMessage));
    }
}
