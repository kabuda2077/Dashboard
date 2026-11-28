using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dashboard;

internal static class HostBridgeJson
{
    public const int ProtocolVersion = 2;
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<CoreKind>(allowIntegerValues: false) }
    };
    public static string Serialize(object message) => JsonSerializer.Serialize(message, JsonOptions);
}

internal sealed record HostRequest
{
    public int ProtocolVersion { get; init; }
    public required string Type { get; init; }
    public string? RequestId { get; init; }
    public CoreKind? CoreType { get; init; }
    public long? ExpectedRevision { get; init; }
    public long? ExpectedRuntimeEpoch { get; init; }
    public CoreProfileEdit? Draft { get; init; }
    public string? Option { get; init; }
    public bool? Value { get; init; }
    public IReadOnlyDictionary<string, string>? Preferences { get; init; }
    public string? Edge { get; init; }
    public string? Name { get; init; }
    public double? DurationMs { get; init; }
    public IReadOnlyList<string>? TargetIds { get; init; }
    public IReadOnlyList<string>? IconUrls { get; init; }
    public NetworkDiagnosticsSnapshot? NetworkDiagnostics { get; init; }
}

internal static class HostCommandType
{
    public const string SaveProfile = "saveProfile";
    public const string Start = "start";
    public const string Restart = "restart";
    public const string SwitchCore = "switchCore";
    public const string Stop = "stop";
    public const string UpgradeCore = "upgradeCore";
    public const string CompleteSetup = "completeSetup";
    public const string SetDesktopOption = "setDesktopOption";
    public const string SaveDashboardPreferences = "saveDashboardPreferences";
    public const string RefreshCoreMetadata = "refreshCoreMetadata";
    public const string CacheProxyIcons = "cacheProxyIcons";
    public const string TestRouting = "testRouting";
    public const string GetNetworkDiagnostics = "getNetworkDiagnostics";
    public const string SetNetworkDiagnostics = "setNetworkDiagnostics";
    public const string Bootstrap = "bootstrap";
    public const string RequestState = "requestState";
    public const string ChooseCoreFile = "chooseCoreFile";
    public const string ChooseConfigFile = "chooseConfigFile";
    public const string OpenCoreLocation = "openCoreLocation";
    public const string OpenConfigLocation = "openConfigLocation";
    public const string CheckAppUpdate = "checkAppUpdate";
    public const string OpenAppRelease = "openAppRelease";
    public const string OpenCoreRepository = "openCoreRepository";
    public const string OpenCoreRelease = "openCoreRelease";
    public const string WindowDrag = "windowDrag";
    public const string WindowResize = "windowResize";
    public const string WindowToggleMaximize = "windowToggleMaximize";
    public const string WindowMinimize = "windowMinimize";
    public const string WindowClose = "windowClose";
    public const string RequestWindowState = "requestWindowState";
    public const string Performance = "performance";
    public const string PreferencesFlushed = "preferencesFlushed";
}

internal static class HostCommandStatus
{
    public const string Completed = "completed";
    public const string Rejected = "rejected";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public const string ElevationRequired = "elevationRequired";
}

internal static class HostResultCode
{
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";
    public const string ElevationRequired = "elevationRequired";
    public const string Closing = "closing";
    public const string Busy = "busy";
    public const string UnknownCommand = "unknownCommand";
    public const string InvalidInput = "invalidInput";
    public const string MissingDraft = "missingDraft";
    public const string StaleRevision = "staleRevision";
    public const string StaleRuntime = "staleRuntime";
    public const string StaleSession = "staleSession";
    public const string AlreadyRunning = "alreadyRunning";
    public const string WrongCore = "wrongCore";
    public const string ApiNotReady = "apiNotReady";
    public const string ApiNotManaged = "apiNotManaged";
    public const string RestartRequired = "restartRequired";
    public const string CredentialRecoveryRequired = "credentialRecoveryRequired";
    public const string OperationFailed = "operationFailed";
    public const string SaveFailed = "saveFailed";
    public const string ProcessStarted = "processStarted";
    public const string ProcessStartFailed = "processStartFailed";
    public const string Stopped = "stopped";
    public const string ProfileSaved = "profileSaved";
    public const string SetupCompleted = "setupCompleted";
    public const string PreferencesSaved = "preferencesSaved";
    public const string OptionSaved = "optionSaved";
    public const string FileSelected = "fileSelected";
    public const string IconsQueued = "iconsQueued";
    public const string RoutingTested = "routingTested";
    public const string RoutingProbeFailed = "routingProbeFailed";
    public const string NetworkDiagnosticsLoaded = "networkDiagnosticsLoaded";
    public const string NetworkDiagnosticsSaved = "networkDiagnosticsSaved";
    public const string AlreadyLatest = "alreadyLatest";
    public const string Upgraded = "upgraded";
    public const string UpgradeUnconfirmed = "upgradeUnconfirmed";
    public const string ManualCoreUpdate = "manualCoreUpdate";
    public const string UnknownCoreSource = "unknownCoreSource";
    public const string AutostartFailed = "autostartFailed";
    public const string AutostartNotSaved = "autostartNotSaved";
    public const string AutostartRollbackFailed = "autostartRollbackFailed";
    public const string AutostartElevationCancelled = "autostartElevationCancelled";
    public const string AutostartElevationFailed = "autostartElevationFailed";
    public const string AutostartOwnershipMismatch = "autostartOwnershipMismatch";
    public const string AutostartSchedulerFailed = "autostartSchedulerFailed";
    public const string AutostartSchedulerTimeout = "autostartSchedulerTimeout";
    public const string AutostartVerificationFailed = "autostartVerificationFailed";
    public const string PreferencesFlushPending = "preferencesFlushPending";
    public const string ExternalLinkOpenFailed = "externalLinkOpenFailed";
    public const string CorePathMissing = "corePathMissing";
    public const string ConfigPathMissing = "configPathMissing";
    public const string CoreFileMissingOpenedFolder = "coreFileMissingOpenedFolder";
    public const string ConfigFileMissingOpenedFolder = "configFileMissingOpenedFolder";
    public const string CoreLocationNotFound = "coreLocationNotFound";
    public const string ConfigLocationNotFound = "configLocationNotFound";
}

internal static class HostApiStatus
{
    public const string Idle = "idle";
    public const string Checking = "checking";
    public const string Ready = "ready";
    public const string Unreachable = "unreachable";
    public const string Unauthorized = "unauthorized";
}

internal static class HostOperationState
{
    public const string Idle = "idle";
}

internal static class CoreUpdateModeKind
{
    public const string Automatic = "automatic";
    public const string Manual = "manual";
    public const string Unknown = "unknown";
}

internal static class DesktopOptionName
{
    public const string StartCoreOnLaunch = "startCoreOnLaunch";
    public const string MinimizeToTray = "minimizeToTray";
    public const string LightweightMode = "lightweightMode";
    public const string Autostart = "autostart";
}

internal static class HostOutboundMessageType
{
    public const string CommandResult = "commandResult";
    public const string Bootstrap = "bootstrap";
    public const string State = "state";
    public const string RuntimeState = "runtimeState";
    public const string Notice = "notice";
    public const string WindowState = "windowState";
    public const string LogAppend = "logAppend";
    public const string IconCacheUpdated = "iconCacheUpdated";
    public const string AppUpdateResult = "appUpdateResult";
    public const string FlushPreferences = "flushPreferences";
}

internal sealed record CommandResult(string Status, string Code, string? Message = null,
    bool Saved = false, string? Path = null, IReadOnlyList<RoutingProbeResult>? Routing = null,
    NetworkDiagnosticsSnapshot? NetworkDiagnostics = null)
{
    public static CommandResult Completed(string code = HostResultCode.Completed, bool saved = false) =>
        new(HostCommandStatus.Completed, code, Saved: saved);
    public static CommandResult Rejected(string code) => new(HostCommandStatus.Rejected, code);
    public static CommandResult Failed(string code, string? message = null, bool saved = false) =>
        new(HostCommandStatus.Failed, code, message, saved);
    public static CommandResult Cancelled(bool saved = false) =>
        new(HostCommandStatus.Cancelled, HostResultCode.Cancelled, Saved: saved);
    public static CommandResult ElevationRequired(bool saved = false) =>
        new(HostCommandStatus.ElevationRequired, HostResultCode.ElevationRequired, Saved: saved);
}

internal sealed record HostReply(string RequestId, CommandResult Result, DashboardState State)
{
    public string Type { get; } = HostOutboundMessageType.CommandResult;
    public int ProtocolVersion { get; } = HostBridgeJson.ProtocolVersion;
}

internal sealed record BootstrapReply(string RequestId, DashboardState State,
    IReadOnlyDictionary<string, string> Preferences)
{
    public string Type { get; } = HostOutboundMessageType.Bootstrap;
    public int ProtocolVersion { get; } = HostBridgeJson.ProtocolVersion;
}

internal sealed record CoreProfileState(long Revision, string ExePath, string ConfigPath,
    string ApiUrl, string Secret, bool SecretDecryptionFailed);

internal record DashboardRuntimeState
{
    public bool IsRunning { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public int? ProcessId { get; init; }
    public CoreKind CoreType { get; init; }
    public long RuntimeEpoch { get; init; }
    public long NetworkRevision { get; init; }
    public string CoreTitle { get; init; } = "";
    public string CoreVersion { get; init; } = "";
    public string CoreUpdateMode { get; init; } = CoreUpdateModeKind.Unknown;
    public string CoreReleaseUrl { get; init; } = "";
    public string ApiStatus { get; init; } = HostApiStatus.Idle;
    public bool ApiIsManaged { get; init; }
    public string ApiUrl { get; init; } = "";
    public string Secret { get; init; } = "";
    public bool SecretDecryptionFailed { get; init; }
    public string Operation { get; init; } = HostOperationState.Idle;
    public bool RequiresRestart { get; init; }
    public bool CanUpgradeCore { get; init; }
    public bool IsCoreUpgrading => Operation == HostCommandType.UpgradeCore;
    public bool IsCoreSwitching => Operation == HostCommandType.SwitchCore;
    public bool IsWindowMaximized { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public bool? ReadOnlyTunEnabled { get; init; }
}

internal sealed record DashboardState
{
    public DashboardRuntimeState Runtime { get; init; } = new();
    public IReadOnlyDictionary<string, CoreProfileState> Profiles { get; init; } = new Dictionary<string, CoreProfileState>();
    public DesktopOptions DesktopOptions { get; init; } = new();
    public bool SetupCompleted { get; init; }
    public bool IsAutostartUpdating { get; init; }
    public string AppVersion { get; init; } = "";
    public string LatestAppVersion { get; init; } = "";
    public bool IsAppUpdateChecking { get; init; }
    public bool AppUpdateAvailable { get; init; }
    public string LatestCoreVersion { get; init; } = "";
    public bool IsCoreUpdateChecking { get; init; }
    public bool CoreUpdateAvailable { get; init; }
    public string LogText { get; init; } = "";
    public long DroppedLogEntries { get; init; }
    public long LogWriteFailures { get; init; }
    public IReadOnlyDictionary<string, string> IconCacheMap { get; init; } = new Dictionary<string, string>();
}

internal static class HostOutboundMessage
{
    public static object StateMessage(DashboardState state) =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.State, state };
    public static object Runtime(DashboardRuntimeState runtimeState) =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.RuntimeState, runtimeState };
    public static object Notice(string message, string severity = "info", string code = "notice") =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.Notice, message, severity, code };
    public static object Notice(HostNotice notice) =>
        new
        {
            protocolVersion = HostBridgeJson.ProtocolVersion,
            type = HostOutboundMessageType.Notice,
            message = notice.Message ?? "",
            severity = notice.Severity,
            code = notice.Code
        };
    public static object WindowState(bool isMaximized) =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.WindowState, isMaximized };
    public static object LogAppend(string logText) =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.LogAppend, logText };
    public static object IconCacheUpdated(IReadOnlyDictionary<string, string> iconCacheMap) =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.IconCacheUpdated, iconCacheMap };
    public static object AppUpdateResult(string result, bool manual, string? currentVersion = null, string? latestVersion = null) =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.AppUpdateResult, result, manual, currentVersion, latestVersion };
    public static object FlushPreferences(string requestId) =>
        new { protocolVersion = HostBridgeJson.ProtocolVersion, type = HostOutboundMessageType.FlushPreferences, requestId };
}

internal sealed record HostNotice(string Code, string? Message = null, string Severity = "info");

internal static class AppUpdateResultKind
{
    public const string Available = "available";
    public const string UpToDate = "upToDate";
    public const string Failed = "failed";
    public const string Busy = "busy";
}
