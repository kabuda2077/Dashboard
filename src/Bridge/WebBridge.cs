using System.Text.Json;
using System.Text.Json.Serialization;
using Dashboard.Core;
using Dashboard.Diagnostics;
using Dashboard.Shell;

namespace Dashboard.Bridge;

internal sealed record BridgeRequest
{
    public string? Id { get; init; }
    public string Type { get; init; } = "";
    public string? Core { get; init; }
    public string? ExePath { get; init; }
    public string? ConfigPath { get; init; }
    public bool? Persist { get; init; }
    public bool? StartCoreOnLaunch { get; init; }
    public string? Option { get; init; }
    public bool? Value { get; init; }
    public bool? Manual { get; init; }
    public string? Language { get; init; }
    public string? Target { get; init; }
    public string? Edge { get; init; }
    public string[]? TargetIds { get; init; }
    public string[]? Urls { get; init; }
    public long? ExpectedRuntimeEpoch { get; init; }
}

internal sealed record CoreProfileDto(string ExePath, string ConfigPath);

internal sealed record ConfigPreviewDto(
    string ApiUrl,
    bool HasSecret,
    bool? TunEnabled,
    string? ErrorCode);

internal sealed record HostStatePayload(
    string ActiveCore,
    CoreProfileDto Mihomo,
    CoreProfileDto SingBox,
    bool AutoStart,
    bool AutoStartUpdating,
    bool StartCoreOnLaunch,
    bool CloseToTray,
    bool NeedsOnboarding,
    string Language,
    bool LanguageConfigured,
    string CoreStatus,
    string ApiStatus,
    string ApiUrl,
    string Secret,
    string CoreVersion,
    bool? TunEnabled,
    string? ConfigError,
    long RuntimeEpoch,
    int? ProcessId,
    string CoreUpdateMode,
    string CoreReleaseUrl,
    bool CoreUpdateAvailable,
    bool CoreUpdateChecked,
    bool CoreUpdateChecking,
    string LatestCoreVersion,
    string CoreBuildInfo,
    bool CoreUpgrading,
    bool AppUpdateAvailable,
    bool AppUpdateChecking,
    string LatestAppVersion,
    string AppReleaseUrl,
    bool WindowMaximized,
    bool IsAdministrator,
    string? Logs);

internal sealed record BridgeEventMessage(
    string Type,
    string? Id = null,
    bool? Ok = null,
    string? ErrorCode = null,
    string? Detail = null,
    string? Path = null,
    HostStatePayload? State = null,
    ConfigPreviewDto? ConfigPreview = null,
    RoutingProbeResponse? Routing = null,
    Dictionary<string, string>? Icons = null,
    string[]? Failed = null,
    bool? Replace = null,
    string? Chunk = null,
    bool? Maximized = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BridgeRequest))]
[JsonSerializable(typeof(BridgeEventMessage))]
[JsonSerializable(typeof(HostStatePayload))]
[JsonSerializable(typeof(CoreProfileDto))]
[JsonSerializable(typeof(ConfigPreviewDto))]
[JsonSerializable(typeof(RoutingProbeResponse))]
[JsonSerializable(typeof(RoutingProbeItem))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class BridgeJsonContext : JsonSerializerContext;

internal sealed record WebBridgeHostCallbacks
{
    public Func<bool> IsWindowMaximized { get; init; } = static () => false;
    public Func<bool> IsAutoStartUpdating { get; init; } = static () => false;
    public required Action<string> PostJson { get; init; }
    public Func<CoreKind, bool, string?> ChooseFile { get; init; } = static (_, _) => null;
    public Action<CoreKind, bool> OpenLocation { get; init; } = static (_, _) => { };
    public Action<string> OpenExternalUrl { get; init; } = static _ => { };
    public Action<string, string?> WindowCommand { get; init; } = static (_, _) => { };
    public Action<string> LanguageChanged { get; init; } = static _ => { };
    public Action<bool> ThemeChanged { get; init; } = static _ => { };
    public Func<bool, Task<(bool Ok, string? ErrorCode, string? Detail)>> SetAutoStart { get; init; } =
        static _ => Task.FromResult<(bool, string?, string?)>((true, null, null));
    public Func<bool, CoreKind?, Task<(bool Ok, string? ErrorCode, string? Detail)>> RelaunchElevated { get; init; } =
        static (_, _) => Task.FromResult<(bool, string?, string?)>((false, "elevation_cancelled", null));
}

internal sealed class WebBridge
{
    private readonly SettingsStore _settings;
    private readonly CoreManager _core;
    private readonly RoutingProbe _routingProbe;
    private readonly IconCacheService? _iconCache;
    private readonly WebBridgeHostCallbacks _callbacks;

    public WebBridge(
        SettingsStore settings,
        CoreManager core,
        RoutingProbe routingProbe,
        WebBridgeHostCallbacks callbacks,
        IconCacheService? iconCache = null)
    {
        _settings = settings;
        _core = core;
        _routingProbe = routingProbe;
        _callbacks = callbacks;
        _iconCache = iconCache;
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
            AutoStartUpdating: _callbacks.IsAutoStartUpdating(),
            StartCoreOnLaunch: settings.StartCoreOnLaunch,
            CloseToTray: settings.CloseToTray,
            NeedsOnboarding: settings.NeedsOnboarding,
            Language: HostStrings.Language,
            LanguageConfigured: !string.IsNullOrWhiteSpace(settings.Language),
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
            TunEnabled: runtime.TunEnabled,
            ConfigError: runtime.ConfigError,
            RuntimeEpoch: runtime.RuntimeEpoch,
            ProcessId: runtime.ProcessId,
            CoreUpdateMode: runtime.CoreUpdateMode,
            CoreReleaseUrl: runtime.CoreReleaseUrl,
            CoreUpdateAvailable: runtime.CoreUpdateAvailable,
            CoreUpdateChecked: runtime.CoreUpdateChecked,
            CoreUpdateChecking: runtime.CoreUpdateChecking,
            LatestCoreVersion: runtime.LatestCoreVersion,
            CoreBuildInfo: runtime.CoreBuildInfo,
            CoreUpgrading: runtime.CoreUpgrading,
            AppUpdateAvailable: runtime.AppUpdateAvailable,
            AppUpdateChecking: runtime.AppUpdateChecking,
            LatestAppVersion: runtime.LatestAppVersion,
            AppReleaseUrl: runtime.AppReleaseUrl,
            WindowMaximized: _callbacks.IsWindowMaximized(),
            IsAdministrator: ElevationHandoff.IsRunningAsAdministrator(),
            Logs: includeLogs ? _core.GetLogTail() : null);
    }

    public void PushState(bool includeLogs = false) =>
        Post(new BridgeEventMessage("hostState", State: BuildStatePayload(includeLogs)));

    public void PushLogAppend(string chunk) => Post(new BridgeEventMessage("coreLog", Chunk: chunk));

    public void PushWindowState(bool maximized) => Post(new BridgeEventMessage("windowState", Maximized: maximized));

    public void PushPrepareReveal() => Post(new BridgeEventMessage("prepareReveal"));

    public void PushRevealApp() => Post(new BridgeEventMessage("revealApp"));

    public void PushIconCacheSnapshot()
    {
        if (_iconCache is null) return;
        Post(new BridgeEventMessage("iconCache", Icons: _iconCache.GetCachedSnapshot(), Replace: true));
    }

    public void PushIconCacheUpdate(Dictionary<string, string>? icons, string[]? failed)
    {
        if ((icons is null || icons.Count == 0) && (failed is null || failed.Length == 0)) return;
        Post(new BridgeEventMessage("iconCache", Icons: icons, Failed: failed, Replace: false));
    }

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
                    await HandleSetOptionAsync(request);
                    break;

                case "setLanguage":
                    HandleSetLanguage(request);
                    break;

                case "setTheme":
                    _callbacks.ThemeChanged(request.Value == true);
                    Reply(request.Id, true);
                    break;

                case "startCore":
                    await HandleCoreStartActionAsync(request.Id, () => _core.StartAsync());
                    break;

                case "stopCore":
                    {
                        var (ok, code, detail) = await _core.StopAsync();
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "restartCore":
                    await HandleCoreStartActionAsync(request.Id, () => _core.RestartAsync());
                    break;

                case "switchCore":
                    {
                        var target = AppSettings.ParseCoreKind(request.Core);
                        await HandleCoreStartActionAsync(request.Id, () => _core.SwitchCoreAsync(target), target);
                        break;
                    }

                case "upgradeCore":
                    {
                        var (ok, code, detail) = await _core.UpgradeCoreAsync();
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "checkCoreUpdate":
                    {
                        var (ok, code, detail) = await _core.CheckCoreUpdateAsync(request.Manual == true);
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "checkAppUpdate":
                    {
                        var (ok, code, detail) = await _core.CheckAppUpdateAsync(request.Manual == true);
                        Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                        break;
                    }

                case "openAppRelease":
                    {
                        var releaseUrl = _core.GetSnapshot().AppReleaseUrl;
                        var targetUrl = !string.IsNullOrWhiteSpace(releaseUrl)
                            && releaseUrl.StartsWith(CoreUpdateChecker.DashboardReleasesUrl, StringComparison.OrdinalIgnoreCase)
                                ? releaseUrl
                                : CoreUpdateChecker.DashboardReleasesUrl;
                        _callbacks.OpenExternalUrl(targetUrl);
                        Reply(request.Id, true);
                        break;
                    }

                case "openCoreRelease":
                    {
                        var releaseUrl = _core.GetSnapshot().CoreReleaseUrl;
                        if (!string.IsNullOrWhiteSpace(releaseUrl)
                            && releaseUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                        {
                            _callbacks.OpenExternalUrl(releaseUrl);
                            Reply(request.Id, true);
                        }
                        else
                        {
                            Reply(request.Id, false, "upgrade_unknown_source");
                        }
                        break;
                    }

                case "openCoreRepository":
                    {
                        var repoUrl = CoreUpdateSource.RepositoryUrlFor(_core.GetSnapshot().CoreReleaseUrl);
                        if (!string.IsNullOrWhiteSpace(repoUrl)
                            && repoUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                        {
                            _callbacks.OpenExternalUrl(repoUrl);
                            Reply(request.Id, true);
                        }
                        else
                        {
                            Reply(request.Id, false, "upgrade_unknown_source");
                        }
                        break;
                    }

                case "relaunchElevated":
                    await HandleRelaunchElevatedAsync(request.Id);
                    break;

                case "clearCoreLogs":
                    _core.ClearLogs();
                    Reply(request.Id, true, state: BuildStatePayload());
                    break;

                case "testRouting":
                    {
                        var result = await _routingProbe.ProbeAsync(
                            request.TargetIds,
                            request.ExpectedRuntimeEpoch);
                        Reply(request.Id, true, routing: result);
                        break;
                    }

                case "getIconCache":
                    {
                        var snapshot = _iconCache?.GetCachedSnapshot() ?? new Dictionary<string, string>(StringComparer.Ordinal);
                        Reply(request.Id, true, icons: snapshot);
                        break;
                    }

                case "cacheIcons":
                    {
                        var result = _iconCache?.QueueEnsureCached(request.Urls)
                            ?? new IconCacheEnsureResult(new Dictionary<string, string>(StringComparer.Ordinal), []);
                        Reply(request.Id, true, icons: result.Icons, failed: result.FailedUrls.Length > 0 ? result.FailedUrls : null);
                        break;
                    }

                case "chooseFile":
                    {
                        var kind = AppSettings.ParseCoreKind(request.Core);
                        var isConfig = string.Equals(request.Target, "config", StringComparison.OrdinalIgnoreCase);
                        var picked = _callbacks.ChooseFile(kind, isConfig);
                        if (!string.IsNullOrEmpty(picked) && request.Persist != false)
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

                case "previewConfig":
                    {
                        var kind = AppSettings.ParseCoreKind(request.Core);
                        var parsed = CoreConfigParser.ParseFile(kind, request.ConfigPath);
                        Reply(
                            request.Id,
                            true,
                            configPreview: new ConfigPreviewDto(
                                parsed.ApiUrl,
                                !string.IsNullOrEmpty(parsed.Secret),
                                parsed.TunEnabled,
                                parsed.ErrorCode));
                        break;
                    }

                case "completeOnboarding":
                    await HandleCompleteOnboardingAsync(request);
                    break;

                case "dismissOnboarding":
                    _settings.Update(s => s with { OnboardingCompleted = true });
                    Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
                    break;

                case "openLocation":
                    {
                        var kind = AppSettings.ParseCoreKind(request.Core);
                        var isConfig = string.Equals(request.Target, "config", StringComparison.OrdinalIgnoreCase);
                        _callbacks.OpenLocation(kind, isConfig);
                        Reply(request.Id, true);
                        break;
                    }

                case "windowDrag":
                case "windowResize":
                case "windowMinimize":
                case "windowToggleMaximize":
                case "windowClose":
                case "windowReady":
                case "paintReady":
                    _callbacks.WindowCommand(request.Type, request.Edge);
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

    private async Task HandleCoreStartActionAsync(
        string? requestId,
        Func<Task<(bool Ok, string? ErrorCode, string? Detail)>> action,
        CoreKind? targetCore = null)
    {
        var (ok, code, detail) = await action();
        if (!ok && string.Equals(code, "elevation_required", StringComparison.Ordinal))
        {
            await ReplyRelaunchElevatedAsync(requestId, startCore: true, targetCore);
            return;
        }

        Reply(requestId, ok, code, detail, state: BuildStatePayload(includeLogs: false));
    }

    private async Task HandleRelaunchElevatedAsync(string? requestId)
    {
        if (ElevationHandoff.IsRunningAsAdministrator())
        {
            Reply(requestId, true, state: BuildStatePayload(includeLogs: false));
            return;
        }

        await ReplyRelaunchElevatedAsync(requestId, startCore: _core.IsRunning);
    }

    private async Task ReplyRelaunchElevatedAsync(string? requestId, bool startCore, CoreKind? targetCore = null)
    {
        var elevated = await _callbacks.RelaunchElevated(startCore, targetCore);
        if (elevated.Ok)
        {
            Reply(requestId, true, errorCode: "elevation_relaunching", state: BuildStatePayload(includeLogs: false));
            return;
        }

        Reply(requestId, false, elevated.ErrorCode, elevated.Detail, state: BuildStatePayload(includeLogs: false));
    }

    private async Task HandleCompleteOnboardingAsync(BridgeRequest request)
    {
        var kind = AppSettings.ParseCoreKind(request.Core);
        var exePath = (request.ExePath ?? "").Trim();
        var configPath = (request.ConfigPath ?? "").Trim();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            Reply(request.Id, false, "core_exe_missing", state: BuildStatePayload(includeLogs: false));
            return;
        }

        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            Reply(request.Id, false, "core_config_missing", state: BuildStatePayload(includeLogs: false));
            return;
        }

        _settings.Update(s =>
        {
            var next = s.WithProfile(kind, new CoreProfile(exePath, configPath)) with
            {
                ActiveCore = AppSettings.WireCoreKind(kind),
                StartCoreOnLaunch = request.StartCoreOnLaunch ?? s.StartCoreOnLaunch
            };
            return next;
        });

        var (ok, code, detail) = await _core.StartAsync();
        if (ok)
        {
            _settings.Update(s => s with { OnboardingCompleted = true });
            Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
            return;
        }

        if (string.Equals(code, "elevation_required", StringComparison.Ordinal))
        {
            var previousOnboarding = _settings.Current.OnboardingCompleted;
            _settings.Update(s => s with { OnboardingCompleted = true });
            var elevated = await _callbacks.RelaunchElevated(true, null);
            if (elevated.Ok)
            {
                Reply(request.Id, true, errorCode: "elevation_relaunching", state: BuildStatePayload(includeLogs: false));
                return;
            }

            _settings.Update(s => s with { OnboardingCompleted = previousOnboarding });
            Reply(request.Id, false, elevated.ErrorCode, elevated.Detail, state: BuildStatePayload(includeLogs: false));
            return;
        }

        Reply(request.Id, false, code, detail, state: BuildStatePayload(includeLogs: false));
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

    private async Task HandleSetOptionAsync(BridgeRequest request)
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
                Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
                break;

            case "closeToTray":
                _settings.Update(s => s with { CloseToTray = value });
                Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
                break;

            case "autoStart":
                {
                    var (ok, code, detail) = await _callbacks.SetAutoStart(value);
                    Reply(request.Id, ok, code, detail, state: BuildStatePayload(includeLogs: false));
                    break;
                }

            default:
                Reply(request.Id, false, "unknown_option", request.Option);
                break;
        }
    }

    private void HandleSetLanguage(BridgeRequest request)
    {
        var normalized = HostStrings.NormalizeLanguage(request.Language);
        HostStrings.SetLanguage(normalized);
        _settings.Update(s => s with { Language = normalized });
        _callbacks.LanguageChanged(normalized);
        Reply(request.Id, true, state: BuildStatePayload(includeLogs: false));
    }

    private void Reply(
        string? id,
        bool ok,
        string? errorCode = null,
        string? detail = null,
        string? path = null,
        HostStatePayload? state = null,
        ConfigPreviewDto? configPreview = null,
        RoutingProbeResponse? routing = null,
        Dictionary<string, string>? icons = null,
        string[]? failed = null)
    {
        if (string.IsNullOrEmpty(id)) return;
        Post(new BridgeEventMessage(
            "response",
            Id: id,
            Ok: ok,
            ErrorCode: errorCode,
            Detail: detail,
            Path: path,
            State: state,
            ConfigPreview: configPreview,
            Routing: routing,
            Icons: icons,
            Failed: failed));
    }

    private void Post(BridgeEventMessage message)
    {
        _callbacks.PostJson(JsonSerializer.Serialize(message, BridgeJsonContext.Default.BridgeEventMessage));
    }
}
