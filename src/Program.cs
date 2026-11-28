using Dashboard.Core;
using Dashboard.Diagnostics;
using Dashboard.Shell;

namespace Dashboard;

internal static class Program
{
    private static int _uiCrashNotified;

    [STAThread]
    private static void Main(string[] args)
    {
        var diagnosticLog = HasArg(args, "--diagnostic-log");
        var enableDevTools = HasArg(args, "--enable-devtools");

        HostLogger.Configure(diagnosticLog);

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => HandleUiException(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                HostLogger.Crash("appdomain", "Unhandled AppDomain exception.", ex);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            HostLogger.Error("task", "Unobserved task exception.", e.Exception);
        };

        try
        {
            ApplicationConfiguration.Initialize();

            SettingsStore settingsStore;
            try
            {
                settingsStore = new SettingsStore();
            }
            catch (AppSettingsLoadException ex)
            {
                HostLogger.Crash("settings", "Settings load failed; original file preserved.", ex);
                MessageBox.Show(
                    HostStrings.SettingsLoadErrorBody(ex.FilePath, ex.InnerException?.Message ?? ex.Message),
                    HostStrings.SettingsLoadErrorTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            HostStrings.SetLanguage(settingsStore.Current.Language);
            HostLogger.Info("startup", $"Dashboard V3 starting (language={HostStrings.Language}, devTools={enableDevTools}).");

            using var coreManager = new CoreManager(settingsStore);
            using var mainForm = new MainForm(settingsStore, coreManager, enableDevTools);
            Application.Run(mainForm);
        }
        catch (Exception ex)
        {
            HostLogger.Crash("startup", "Unhandled fatal exception.", ex);
        }
        finally
        {
            HostLogger.Shutdown(TimeSpan.FromSeconds(2));
        }
    }

    private static bool HasArg(string[] args, string flag) =>
        args.Any(arg => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase));

    private static void HandleUiException(Exception exception)
    {
        HostLogger.Crash("ui", "Unhandled UI thread exception.", exception);
        if (Interlocked.Exchange(ref _uiCrashNotified, 1) != 0 || !Environment.UserInteractive)
        {
            return;
        }

        try
        {
            MessageBox.Show(
                HostStrings.UiCrashBody(HostLogger.CrashLogPath),
                HostStrings.UiCrashTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Swallow secondary dialog errors.
        }
    }
}
