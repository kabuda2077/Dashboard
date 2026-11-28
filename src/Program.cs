using System.Diagnostics;

namespace Dashboard;

internal static class Program
{
    private static int _uiCrashNotified;

    [STAThread]
    private static void Main(string[] args)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var diagnosticLogging = args.Any(arg =>
            string.Equals(arg, LaunchArguments.DiagnosticLog, StringComparison.OrdinalIgnoreCase));
        HostOperationLogger.Configure(diagnosticLogging);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => HandleUiThreadException(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception)
            {
                ReportCrash(exception);
            }
        };
        TaskScheduler.UnobservedTaskException += LogUnobservedTaskException;

        try
        {
            ApplicationConfiguration.Initialize();

            var autostartOperationIndex = Array.FindIndex(
                args,
                arg => string.Equals(arg, LaunchArguments.ManageAutostart, StringComparison.OrdinalIgnoreCase));
            if (autostartOperationIndex >= 0)
            {
                var operation = autostartOperationIndex + 1 < args.Length
                    ? args[autostartOperationIndex + 1]
                    : "";
                var sidIndex = Array.FindIndex(args, arg => string.Equals(arg, LaunchArguments.ExpectedUserSid, StringComparison.OrdinalIgnoreCase));
                var expectedSid = sidIndex < 0 ? null : sidIndex + 1 < args.Length ? args[sidIndex + 1] : "";
                Environment.ExitCode = AutostartManager.RunManagementCommand(operation, expectedSid);
                return;
            }

            var startMinimized = args.Any(arg =>
                string.Equals(arg, LaunchArguments.Minimized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, LaunchArguments.ScheduledStart, StringComparison.OrdinalIgnoreCase));
            var startCore = args.Any(arg => string.Equals(arg, LaunchArguments.StartCore, StringComparison.OrdinalIgnoreCase));
            var enableDevTools = args.Any(arg => string.Equals(arg, LaunchArguments.EnableDevTools, StringComparison.OrdinalIgnoreCase));
            var elevatedRestart = args.Any(arg => string.Equals(arg, LaunchArguments.ElevatedRestart, StringComparison.OrdinalIgnoreCase));
            var handoffIndex = Array.FindIndex(args, arg => string.Equals(arg, LaunchArguments.ElevationHandoff, StringComparison.OrdinalIgnoreCase));
            if (handoffIndex >= 0)
            {
                var expectedSidIndex = Array.FindIndex(args, arg => string.Equals(arg, LaunchArguments.ExpectedUserSid, StringComparison.OrdinalIgnoreCase));
                if (!elevatedRestart || handoffIndex + 1 >= args.Length || expectedSidIndex < 0 || expectedSidIndex + 1 >= args.Length)
                    throw new ArgumentException("管理员接力参数不完整。");
                ElevationHandoff.ConfirmReplacement(args[expectedSidIndex + 1], args[handoffIndex + 1]);
            }
            DashboardApplicationContext? context = null;
            var activationPending = 0;
            if (!SingleInstance.TryCreate(
                    () =>
                    {
                        var currentContext = context;
                        if (currentContext is null)
                        {
                            Interlocked.Exchange(ref activationPending, 1);
                            return;
                        }

                        currentContext.ActivateMainWindow();
                    },
                    waitForPreviousExit: elevatedRestart,
                    out var singleInstance))
            {
                return;
            }

            using (singleInstance!)
            {
                WebViewContentUpdate webViewContentUpdate;
                try
                {
                    webViewContentUpdate = WebViewDataMaintenance.PlanForCurrentContent(AppSettings.AppDirectory);
                    webViewContentUpdate.PrepareUserDataDirectory();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    HostOperationLogger.Critical("webview", "WebView update preparation failed; startup cancelled.", exception);
                    MessageBox.Show(exception.Message, "Dashboard 更新准备失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                using var applicationContext = new DashboardApplicationContext(
                    startMinimized,
                    startCore,
                    webViewContentUpdate,
                    enableDevTools);
                context = applicationContext;
                if (Interlocked.Exchange(ref activationPending, 0) != 0)
                {
                    applicationContext.ActivateMainWindow();
                }
                HostOperationLogger.Diagnostic("performance", $"host:applicationContextCreated durationMs={Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0}");
                Application.Run(applicationContext);
            }
        }
        catch (AppSettingsLoadException exception)
        {
            HostOperationLogger.Critical("settings", "Settings could not be loaded; original retained.", exception);
            MessageBox.Show(
                "设置文件无法读取或不是新版格式，原文件已保留，程序没有恢复默认设置或覆盖它。\n\n"
                    + "请检查文件或使用全新目录重新配置；此版本不迁移旧格式。不要删除唯一副本。\n\n"
                    + exception.Message,
                "Dashboard 设置需要恢复",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch (DashboardOriginUnavailableException exception)
        {
            HostOperationLogger.Critical("startup", exception.Message, exception);
            MessageBox.Show(
                exception.Message,
                "Dashboard 本地端口不可用",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch (Exception exception)
        {
            ReportCrash(exception);
        }
        finally
        {
            HostOperationLogger.Shutdown(TimeSpan.FromSeconds(2));
        }
    }

    // Raised on the finalizer thread for a faulted task nobody awaited. Log only:
    // the exception stays unobserved and nothing else about the task changes.
    internal static void LogUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        HostOperationLogger.Error("host", "Unobserved background task exception.", e.Exception);

    internal static string CrashLogPath => Path.Combine(AppSettings.LogDirectory, "crash.log");

    internal static void HandleUiThreadException(Exception exception) =>
        HandleUiThreadException(exception, ref _uiCrashNotified, ShowUiCrashDialog);

    internal static bool HandleUiThreadException(
        Exception exception,
        ref int notifiedFlag,
        Action<string, string>? notify)
    {
        ReportCrash(exception);
        if (Interlocked.Exchange(ref notifiedFlag, 1) != 0)
        {
            return false;
        }

        if (notify is null || !Environment.UserInteractive)
        {
            return false;
        }

        try
        {
            notify(BuildUiCrashNoticeText(CrashLogPath), "Dashboard 发生未处理异常");
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string BuildUiCrashNoticeText(string crashLogPath) =>
        "Dashboard 界面线程发生未处理异常，详细信息已写入崩溃日志：\n\n"
            + crashLogPath
            + "\n\n程序将继续运行；如界面异常，请重启 Dashboard。后续同类异常将只写入日志，不再重复弹窗。";

    private static void ShowUiCrashDialog(string text, string caption) =>
        MessageBox.Show(text, caption, MessageBoxButtons.OK, MessageBoxIcon.Error);

    private static void ReportCrash(Exception exception) =>
        HostOperationLogger.Critical("crash", "Unhandled application exception.", exception);
}
