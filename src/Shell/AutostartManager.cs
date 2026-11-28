using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Dashboard.Diagnostics;

namespace Dashboard.Shell;

internal sealed record AutostartTaskDefinition(bool Exists, string? Xml = null, string? Error = null);

internal sealed record AutostartTaskStatus(bool Exists, bool IsValid, string Message);

internal sealed record AutostartOperationResult(bool Success, string? ErrorCode, string? Detail = null)
{
    public static AutostartOperationResult Ok() => new(true, null);
    public static AutostartOperationResult Fail(string errorCode, string? detail = null) => new(false, errorCode, detail);
}

internal static class AutostartManager
{
    internal const string TaskName = @"\Dashboard\Autostart";
    internal const string ScheduledArguments = LaunchOptions.MinimizedFlag + " " + LaunchOptions.ScheduledStartFlag;
    private const int SuccessExitCode = 0;
    private const int FailureExitCode = 2;
    private const int AccountMismatchExitCode = 3;

    public static int RunManagementCommand(string operation, string? expectedUserSid)
    {
        try
        {
            if (expectedUserSid is not null
                && !string.Equals(expectedUserSid, ElevationHandoff.GetCurrentUserSid(), StringComparison.Ordinal))
            {
                HostLogger.Warn("autostart", "Autostart elevation changed Windows user; aborted.");
                return AccountMismatchExitCode;
            }

            var result = operation.ToLowerInvariant() switch
            {
                "install" => InstallTask(),
                "remove" => RemoveTask(),
                _ => AutostartOperationResult.Fail("invalid_argument", operation)
            };

            LogResult(operation, result);
            return result.Success ? SuccessExitCode : FailureExitCode;
        }
        catch (Exception ex)
        {
            HostLogger.Error("autostart", $"Autostart management command '{operation}' failed.", ex);
            return FailureExitCode;
        }
    }

    public static Task<AutostartOperationResult> SetEnabledAsync(bool enabled) => Task.Run(async () =>
    {
        var sid = ElevationHandoff.GetCurrentUserSid();
        var account = WindowsIdentity.GetCurrent().Name;
        var before = ReadTaskDefinition();
        var ownership = CheckOwnership(before, Application.ExecutablePath, AppSettings.AppDirectory, sid, account);
        if (!ownership.Success)
        {
            LogResult(enabled ? "install" : "remove", ownership);
            return ownership;
        }

        if (!enabled && !before.Exists)
        {
            return AutostartOperationResult.Ok();
        }

        var operation = enabled ? "install" : "remove";
        var result = await RunElevatedOperationAsync(operation).ConfigureAwait(false);
        if (!result.Success)
        {
            LogResult(operation, result);
            return result;
        }

        var after = ReadTaskDefinition();
        if (after.Error is not null)
        {
            var failure = AutostartOperationResult.Fail("autostart_verification_failed", after.Error);
            LogResult("verify", failure);
            return failure;
        }

        return FinalizeOperation(
            enabled,
            result,
            enabled ? EvaluateStatus(after, Application.ExecutablePath, AppSettings.AppDirectory, sid, account) : null,
            !enabled && after.Exists);
    });

    public static AutostartTaskStatus QueryStatus() =>
        EvaluateStatus(
            ReadTaskDefinition(),
            Application.ExecutablePath,
            AppSettings.AppDirectory,
            ElevationHandoff.GetCurrentUserSid(),
            WindowsIdentity.GetCurrent().Name);

    internal static AutostartTaskStatus EvaluateStatus(
        AutostartTaskDefinition task,
        string executablePath,
        string workingDirectory,
        string userSid,
        string? userAccount = null)
    {
        if (task.Error is not null) return new AutostartTaskStatus(false, false, task.Error);
        if (!task.Exists) return new AutostartTaskStatus(false, false, "No autostart task exists.");
        return VerifyTaskXml(task.Xml ?? "", executablePath, workingDirectory, userSid, userAccount);
    }

    internal static AutostartOperationResult CheckOwnership(
        AutostartTaskDefinition task,
        string executablePath,
        string workingDirectory,
        string userSid,
        string? userAccount = null)
    {
        if (task.Error is not null)
        {
            return AutostartOperationResult.Fail("autostart_scheduler_failed", task.Error);
        }

        if (!task.Exists)
        {
            return AutostartOperationResult.Ok();
        }

        try
        {
            var root = XDocument.Parse(task.Xml ?? "").Root ?? throw new FormatException("Missing task root.");
            XNamespace ns = root.Name.Namespace;
            var principals = root.Element(ns + "Principals")?.Elements(ns + "Principal").ToArray() ?? [];
            var actions = root.Element(ns + "Actions")?.Elements().ToArray() ?? [];
            var logons = root.Element(ns + "Triggers")?.Elements(ns + "LogonTrigger").ToArray() ?? [];

            if (principals.Length == 1
                && UserIdMatches(principals[0].Element(ns + "UserId")?.Value, userSid, userAccount)
                && actions.Length == 1
                && actions[0].Name == ns + "Exec"
                && PathsEqual(actions[0].Element(ns + "Command")?.Value, executablePath)
                && PathsEqual(actions[0].Element(ns + "WorkingDirectory")?.Value, workingDirectory)
                && logons.All(trigger => UserIdMatches(trigger.Element(ns + "UserId")?.Value, userSid, userAccount)))
            {
                return AutostartOperationResult.Ok();
            }
        }
        catch (Exception)
        {
            // Malformed or unexpected task XML is treated as unowned and never overwritten.
        }

        return AutostartOperationResult.Fail("autostart_ownership_mismatch");
    }

    internal static AutostartOperationResult ChangeOwnedTask(
        bool enabled,
        Func<AutostartTaskDefinition> query,
        Func<bool, AutostartOperationResult> mutate,
        string executablePath,
        string workingDirectory,
        string userSid,
        string? userAccount = null)
    {
        var before = query();
        var ownership = CheckOwnership(before, executablePath, workingDirectory, userSid, userAccount);
        if (!ownership.Success) return ownership;
        if (!enabled && !before.Exists) return AutostartOperationResult.Ok();

        var changed = mutate(before.Exists);
        if (!changed.Success) return changed;

        var after = query();
        if (after.Error is not null)
        {
            return AutostartOperationResult.Fail("autostart_verification_failed", after.Error);
        }

        return FinalizeOperation(
            enabled,
            changed,
            enabled ? EvaluateStatus(after, executablePath, workingDirectory, userSid, userAccount) : null,
            !enabled && after.Exists);
    }

    internal static string BuildTaskXml(string executablePath, string workingDirectory, string userSid)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(ns + "Task",
                new XAttribute("version", "1.4"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Description", "Start Dashboard silently after user logon.")),
                new XElement(ns + "Triggers",
                    new XElement(ns + "LogonTrigger",
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "UserId", userSid),
                        new XElement(ns + "Delay", "PT5S"))),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", userSid),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "true"),
                    new XElement(ns + "StartWhenAvailable", "true"),
                    new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(ns + "IdleSettings",
                        new XElement(ns + "StopOnIdleEnd", "false"),
                        new XElement(ns + "RestartOnIdle", "false")),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Priority", "7")),
                new XElement(ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", executablePath),
                        new XElement(ns + "Arguments", ScheduledArguments),
                        new XElement(ns + "WorkingDirectory", workingDirectory)))));

        return document.ToString(SaveOptions.DisableFormatting);
    }

    internal static AutostartTaskStatus VerifyTaskXml(
        string xml,
        string executablePath,
        string workingDirectory,
        string userSid,
        string? userAccount = null)
    {
        try
        {
            var root = XDocument.Parse(xml).Root;
            if (root is null)
            {
                return new AutostartTaskStatus(true, false, "Task XML has no root element.");
            }

            XNamespace ns = root.Name.Namespace;
            var exec = root.Element(ns + "Actions")?.Element(ns + "Exec");
            var principal = root.Element(ns + "Principals")?.Element(ns + "Principal");
            var trigger = root.Element(ns + "Triggers")?.Element(ns + "LogonTrigger");
            var settings = root.Element(ns + "Settings");

            (bool Ok, string Message)[] checks =
            [
                (PathsEqual(exec?.Element(ns + "Command")?.Value, executablePath), "Executable path mismatch."),
                (string.Equals(exec?.Element(ns + "Arguments")?.Value?.Trim(), ScheduledArguments, StringComparison.Ordinal), "Arguments mismatch."),
                (PathsEqual(exec?.Element(ns + "WorkingDirectory")?.Value, workingDirectory), "Working directory mismatch."),
                (UserIdMatches(principal?.Element(ns + "UserId")?.Value, userSid, userAccount), "Principal user mismatch."),
                (string.Equals(principal?.Element(ns + "LogonType")?.Value, "InteractiveToken", StringComparison.OrdinalIgnoreCase), "LogonType mismatch."),
                (string.Equals(principal?.Element(ns + "RunLevel")?.Value, "HighestAvailable", StringComparison.OrdinalIgnoreCase), "RunLevel mismatch."),
                (UserIdMatches(trigger?.Element(ns + "UserId")?.Value, userSid, userAccount), "Trigger user mismatch."),
                (string.Equals(trigger?.Element(ns + "Delay")?.Value, "PT5S", StringComparison.OrdinalIgnoreCase), "Trigger delay mismatch."),
                (ReadBool(trigger?.Element(ns + "Enabled"), defaultValue: true), "Trigger disabled."),
                (string.Equals(settings?.Element(ns + "MultipleInstancesPolicy")?.Value, "IgnoreNew", StringComparison.OrdinalIgnoreCase), "MultipleInstancesPolicy mismatch."),
                (ReadBool(settings?.Element(ns + "StartWhenAvailable")), "StartWhenAvailable disabled."),
                (!ReadBool(settings?.Element(ns + "DisallowStartIfOnBatteries")), "Blocked on battery."),
                (!ReadBool(settings?.Element(ns + "StopIfGoingOnBatteries")), "Stops on battery."),
                (ReadBool(settings?.Element(ns + "Enabled"), defaultValue: true), "Task disabled."),
                (string.Equals(settings?.Element(ns + "ExecutionTimeLimit")?.Value, "PT0S", StringComparison.OrdinalIgnoreCase), "ExecutionTimeLimit mismatch.")
            ];

            var failed = checks.FirstOrDefault(c => !c.Ok).Message;
            return failed is null
                ? new AutostartTaskStatus(true, true, "Scheduled task is valid.")
                : new AutostartTaskStatus(true, false, failed);
        }
        catch (Exception ex)
        {
            return new AutostartTaskStatus(true, false, $"Invalid task XML: {ex.Message}");
        }
    }

    internal static AutostartOperationResult FinalizeOperation(
        bool enabled,
        AutostartOperationResult operationResult,
        AutostartTaskStatus? verification,
        bool taskExistsAfterRemoval)
    {
        if (!operationResult.Success)
        {
            LogResult(enabled ? "install" : "remove", operationResult);
            return operationResult;
        }

        if (enabled && verification?.IsValid != true)
        {
            var failed = AutostartOperationResult.Fail("autostart_verification_failed", verification?.Message);
            LogResult("verify", failed);
            return failed;
        }

        if (!enabled && taskExistsAfterRemoval)
        {
            var failed = AutostartOperationResult.Fail("autostart_verification_failed", "Task still exists after removal.");
            LogResult("verify-remove", failed);
            return failed;
        }

        return operationResult;
    }

    private static AutostartOperationResult InstallTask()
    {
        var sid = ElevationHandoff.GetCurrentUserSid();
        var account = WindowsIdentity.GetCurrent().Name;
        var tempPath = Path.Combine(Path.GetTempPath(), $"dashboard-autostart-{Guid.NewGuid():N}.xml");

        try
        {
            var xml = BuildTaskXml(Application.ExecutablePath, AppSettings.AppDirectory, sid);
            File.WriteAllText(tempPath, xml, Encoding.Unicode);

            return ChangeOwnedTask(
                enabled: true,
                ReadTaskDefinition,
                replaceOwned =>
                {
                    var arguments = new List<string> { "/Create", "/TN", TaskName, "/XML", tempPath };
                    if (replaceOwned) arguments.Add("/F");
                    var create = RunSchtasks(arguments);
                    return create.ExitCode == 0
                        ? AutostartOperationResult.Ok()
                        : AutostartOperationResult.Fail(
                            create.TimedOut ? "autostart_scheduler_timeout" : "autostart_scheduler_failed",
                            create.ErrorText);
                },
                Application.ExecutablePath,
                AppSettings.AppDirectory,
                sid,
                account);
        }
        finally
        {
            try { File.Delete(tempPath); }
            catch { }
        }
    }

    private static AutostartOperationResult RemoveTask()
    {
        var sid = ElevationHandoff.GetCurrentUserSid();
        var account = WindowsIdentity.GetCurrent().Name;

        return ChangeOwnedTask(
            enabled: false,
            ReadTaskDefinition,
            _ =>
            {
                var remove = RunSchtasks(["/Delete", "/TN", TaskName, "/F"]);
                return remove.ExitCode == 0
                    ? AutostartOperationResult.Ok()
                    : AutostartOperationResult.Fail(
                        remove.TimedOut ? "autostart_scheduler_timeout" : "autostart_scheduler_failed",
                        remove.ErrorText);
            },
            Application.ExecutablePath,
            AppSettings.AppDirectory,
            sid,
            account);
    }

    private static async Task<AutostartOperationResult> RunElevatedOperationAsync(string operation)
    {
        if (ElevationHandoff.IsRunningAsAdministrator())
        {
            return await Task.Run(() => operation == "install" ? InstallTask() : RemoveTask()).ConfigureAwait(false);
        }

        try
        {
            var arguments = $"{LaunchOptions.ManageAutostartFlag} {operation} {LaunchOptions.ExpectedUserSidFlag} {ElevationHandoff.GetCurrentUserSid()}";
            using var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, arguments)
            {
                WorkingDirectory = AppSettings.AppDirectory,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (process is null)
            {
                return AutostartOperationResult.Fail("autostart_elevation_failed");
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode switch
            {
                SuccessExitCode => AutostartOperationResult.Ok(),
                AccountMismatchExitCode => AutostartOperationResult.Fail("elevation_account_mismatch"),
                _ => AutostartOperationResult.Fail("autostart_elevation_failed", $"exit={process.ExitCode}")
            };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return AutostartOperationResult.Fail("autostart_elevation_cancelled");
        }
        catch (Exception ex)
        {
            return AutostartOperationResult.Fail("autostart_elevation_failed", ex.Message);
        }
    }

    private static AutostartTaskDefinition ReadTaskDefinition()
    {
        object? service = null;
        object? folder = null;
        object? task = null;
        var queryingTask = false;

        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service")
                ?? throw new InvalidOperationException("Task Scheduler is unavailable.");
            service = Activator.CreateInstance(type)!;
            ((dynamic)service).Connect();
            folder = ((dynamic)service).GetFolder(@"\");
            queryingTask = true;
            task = ((dynamic)folder).GetTask(TaskName);
            return new AutostartTaskDefinition(true, (string)((dynamic)task).Xml);
        }
        catch (Exception ex) when (queryingTask && unchecked((uint)ex.GetBaseException().HResult) is 0x80070002 or 0x80070003)
        {
            return new AutostartTaskDefinition(false);
        }
        catch (Exception ex)
        {
            return new AutostartTaskDefinition(false, Error: ex.Message);
        }
        finally
        {
            foreach (var comObj in new[] { task, folder, service })
            {
                if (comObj is not null && Marshal.IsComObject(comObj))
                {
                    Marshal.FinalReleaseComObject(comObj);
                }
            }
        }
    }

    private static SchtasksResult RunSchtasks(IEnumerable<string> arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo("schtasks.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true
                }
            };

            foreach (var arg in arguments)
            {
                process.StartInfo.ArgumentList.Add(arg);
            }

            process.Start();
            process.StandardInput.Close();

            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var stdout = process.StandardOutput.ReadToEndAsync(budget.Token);
            var stderr = process.StandardError.ReadToEndAsync(budget.Token);
            try
            {
                process.WaitForExitAsync(budget.Token).GetAwaiter().GetResult();
                Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
                return new SchtasksResult(process.ExitCode, stdout.Result, stderr.Result);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch { }
                return new SchtasksResult(-1, "", "Task Scheduler command timed out.", TimedOut: true);
            }
        }
        catch (Exception ex)
        {
            return new SchtasksResult(-1, "", ex.Message);
        }
    }

    private static bool ReadBool(XElement? element, bool defaultValue = false) =>
        element is null ? defaultValue : bool.TryParse(element.Value, out var value) && value;

    private static bool UserIdMatches(string? actual, string userSid, string? userAccount) =>
        string.Equals(actual, userSid, StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrWhiteSpace(userAccount)
            && string.Equals(actual, userAccount, StringComparison.OrdinalIgnoreCase));

    private static bool PathsEqual(string? left, string right)
    {
        if (string.IsNullOrWhiteSpace(left)) return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(left.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void LogResult(string operation, AutostartOperationResult result)
    {
        if (result.Success)
        {
            HostLogger.Info("autostart", $"Autostart {operation} succeeded.");
        }
        else
        {
            HostLogger.Warn("autostart", $"Autostart {operation} failed ({result.ErrorCode}): {result.Detail}");
        }
    }

    private sealed record SchtasksResult(int ExitCode, string Stdout, string Stderr, bool TimedOut = false)
    {
        public string ErrorText => string.IsNullOrWhiteSpace(Stderr) ? Stdout.Trim() : Stderr.Trim();
    }
}
