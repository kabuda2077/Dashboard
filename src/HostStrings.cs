using System.Globalization;

namespace Dashboard;

internal static class HostStrings
{
    private static string _language = DetectSystemLanguage();

    public static string Language => Volatile.Read(ref _language);

    public static bool IsEnglish => string.Equals(Language, "en-US", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DetectSystemLanguage();
        var trimmed = value.Trim();
        return trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en-US" : "zh-CN";
    }

    public static void SetLanguage(string? value)
    {
        Volatile.Write(ref _language, NormalizeLanguage(value));
    }

    private static string DetectSystemLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh-CN"
            : "en-US";

    private static string Pick(string zh, string en) => IsEnglish ? en : zh;

    public static string TrayShowWindow => Pick("显示窗口", "Show Window");
    public static string TrayRestartCore => Pick("重启内核", "Restart Core");
    public static string TrayStopCore => Pick("停止内核", "Stop Core");
    public static string TrayExit => Pick("退出", "Exit");

    public static string SettingsLoadErrorTitle => Pick("Dashboard 设置需要恢复", "Dashboard Settings Recovery Required");
    public static string SettingsLoadErrorBody(string path, string detail) => Pick(
        $"设置文件无法读取，原文件已保留，程序没有恢复默认设置或覆盖它。\n\n路径：{path}\n\n请检查或修复文件后重新启动。\n\n详细信息：{detail}",
        $"The settings file could not be read. The original file has been preserved without overwriting.\n\nPath: {path}\n\nPlease inspect or repair the file and restart.\n\nDetails: {detail}");

    public static string UiCrashTitle => Pick("Dashboard 发生未处理异常", "Dashboard Unhandled Exception");
    public static string UiCrashBody(string crashLogPath) => Pick(
        $"Dashboard 界面线程发生未处理异常，详细信息已写入崩溃日志：\n\n{crashLogPath}\n\n程序将继续运行；如界面异常，请重启 Dashboard。后续同类异常将只写入日志，不再重复弹窗。",
        $"An unhandled exception occurred on the Dashboard UI thread. Details were written to:\n\n{crashLogPath}\n\nThe application will continue running; restart Dashboard if the UI misbehaves. Subsequent UI errors will only be logged.");

    public static string WebViewRuntimeMissingTitle => Pick("缺少 WebView2 运行时", "WebView2 Runtime Missing");
    public static string WebViewRuntimeMissingBody => Pick(
        "未检测到 Microsoft Edge WebView2 运行时。请安装 WebView2 Runtime 后重新启动 Dashboard。",
        "Microsoft Edge WebView2 Runtime was not found. Please install WebView2 Runtime and restart Dashboard.");

    public static string WebViewInitFailedTitle => Pick("WebView2 初始化失败", "WebView2 Initialization Failed");
    public static string WebViewInitFailedBody(string detail) => Pick(
        $"WebView2 初始化失败，Dashboard 暂时无法显示界面。\n\n详细错误：{detail}",
        $"WebView2 failed to initialize and Dashboard cannot render its UI.\n\nDetails: {detail}");

    public static string DashboardLoadFailedText => Pick(
        "Dashboard 页面加载失败，请重试或从托盘重新打开窗口。",
        "Dashboard failed to load. Please retry or reopen the window from the system tray.");
    public static string RetryButtonText => Pick("重试加载", "Retry");

    public static string ChooseConfigTitle => Pick("选择配置文件", "Select Config File");
    public static string ChooseCoreTitle(string coreName) => Pick($"选择 {coreName} 内核", $"Select {coreName} Core");
    public static string ExeFilter => Pick("可执行文件|*.exe|所有文件|*.*", "Executable|*.exe|All files|*.*");
    public static string YamlFilter => Pick("YAML 配置|*.yaml;*.yml|所有文件|*.*", "YAML config|*.yaml;*.yml|All files|*.*");
    public static string JsonFilter => Pick("JSON 配置|*.json|所有文件|*.*", "JSON config|*.json|All files|*.*");
}
