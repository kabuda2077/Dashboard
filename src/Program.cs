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
        var options = LaunchOptions.Parse(args);
        HostLogger.Configure(options.DiagnosticLog);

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

            if (options.ManageAutostartOperation is not null)
            {
                Environment.ExitCode = AutostartManager.RunManagementCommand(
                    options.ManageAutostartOperation,
                    options.ExpectedUserSid);
                return;
            }

            if (options.ElevationHandoffPipe is not null)
            {
                if (!options.ElevatedRestart
                    || string.IsNullOrWhiteSpace(options.ElevationHandoffPipe)
                    || string.IsNullOrWhiteSpace(options.ExpectedUserSid))
                {
                    HostLogger.Warn("elevation", "Incomplete elevation handoff arguments; aborting replacement.");
                    Environment.ExitCode = 2;
                    return;
                }

                try
                {
                    ElevationHandoff.ConfirmReplacement(options.ExpectedUserSid, options.ElevationHandoffPipe);
                }
                catch (ElevationHandoffException ex)
                {
                    HostLogger.Warn("elevation", $"Elevation handoff rejected ({ex.ErrorCode}): {ex.Message}");
                    Environment.ExitCode = 3;
                    return;
                }
            }

            MainForm? activeForm = null;
            var activationPending = 0;

            if (!SingleInstance.TryCreate(
                    () =>
                    {
                        var form = Volatile.Read(ref activeForm);
                        if (form is null)
                        {
                            Interlocked.Exchange(ref activationPending, 1);
                            return;
                        }

                        form.ShowFromTray();
                    },
                    waitForPreviousExit: options.ElevatedRestart,
                    out var singleInstance))
            {
                return;
            }

            using (singleInstance!)
            {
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
                if (options.ElevatedRestart
                    && !string.IsNullOrWhiteSpace(options.ElevationHandoffPipe)
                    && TryParseExplicitCoreKind(options.ActiveCore, out var handoffCore)
                    && settingsStore.Current.ActiveCoreKind != handoffCore)
                {
                    settingsStore.Update(s => s with { ActiveCore = AppSettings.WireCoreKind(handoffCore) });
                }

                HostLogger.Info(
                    "startup",
                    $"Dashboard V3 starting (language={HostStrings.Language}, admin={ElevationHandoff.IsRunningAsAdministrator()}, minimized={options.StartMinimized}, devTools={options.EnableDevTools}).");

                using var coreManager = new CoreManager(settingsStore);
                using var mainForm = new MainForm(settingsStore, coreManager, options);
                Volatile.Write(ref activeForm, mainForm);
                if (Interlocked.Exchange(ref activationPending, 0) != 0)
                {
                    mainForm.ShowFromTray();
                }

                Application.Run(mainForm);
            }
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

    private static bool TryParseExplicitCoreKind(string? value, out CoreKind kind)
    {
        if (string.Equals(value, "mihomo", StringComparison.OrdinalIgnoreCase))
        {
            kind = CoreKind.Mihomo;
            return true;
        }

        if (string.Equals(value, "sing-box", StringComparison.OrdinalIgnoreCase))
        {
            kind = CoreKind.SingBox;
            return true;
        }

        kind = default;
        return false;
    }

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
