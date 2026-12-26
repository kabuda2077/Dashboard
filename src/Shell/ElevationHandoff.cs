using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Dashboard.Shell;

internal sealed record LaunchOptions(
    bool DiagnosticLog,
    bool EnableDevTools,
    bool StartMinimized,
    bool StartCore,
    bool ElevatedRestart,
    string? ManageAutostartOperation,
    string? ExpectedUserSid,
    string? ElevationHandoffPipe,
    string? ActiveCore = null)
{
    public const string DiagnosticLogFlag = "--diagnostic-log";
    public const string EnableDevToolsFlag = "--enable-devtools";
    public const string ManageAutostartFlag = "--manage-autostart";
    public const string ExpectedUserSidFlag = "--expected-user-sid";
    public const string MinimizedFlag = "--minimized";
    public const string ScheduledStartFlag = "--scheduled-start";
    public const string StartCoreFlag = "--start-core";
    public const string ElevatedRestartFlag = "--elevated-restart";
    public const string ElevationHandoffFlag = "--elevation-handoff";
    public const string ActiveCoreFlag = "--active-core";

    public static LaunchOptions Parse(string[] args)
    {
        return new LaunchOptions(
            DiagnosticLog: HasFlag(args, DiagnosticLogFlag),
            EnableDevTools: HasFlag(args, EnableDevToolsFlag),
            StartMinimized: HasFlag(args, MinimizedFlag) || HasFlag(args, ScheduledStartFlag),
            StartCore: HasFlag(args, StartCoreFlag),
            ElevatedRestart: HasFlag(args, ElevatedRestartFlag),
            ManageAutostartOperation: GetOptionValue(args, ManageAutostartFlag),
            ExpectedUserSid: GetOptionValue(args, ExpectedUserSidFlag),
            ElevationHandoffPipe: GetOptionValue(args, ElevationHandoffFlag),
            ActiveCore: GetOptionValue(args, ActiveCoreFlag));
    }

    public static bool HasFlag(string[] args, string flag) =>
        args.Any(arg => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase));

    public static string? GetOptionValue(string[] args, string flag)
    {
        var index = Array.FindIndex(args, arg => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return null;
        return index + 1 < args.Length ? args[index + 1] : "";
    }
}

internal sealed class ElevationHandoffException(string errorCode, string message) : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
}

internal sealed class ElevationHandoff : IDisposable
{
    private readonly NamedPipeServerStream _server;

    internal ElevationHandoff(string? userSid = null)
    {
        UserSid = userSid ?? GetCurrentUserSid();
        PipeName = "Dashboard.Elevation." + Guid.NewGuid().ToString("N");

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(UserSid),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        _server = NamedPipeServerStreamAcl.Create(
            PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            4096,
            4096,
            security);
    }

    internal string PipeName { get; }
    internal string UserSid { get; }

    public static string GetCurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("Unable to resolve current user SID.");
    }

    public static bool IsRunningAsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static void ValidateSameUser(string expectedSid, string actualSid)
    {
        if (string.IsNullOrWhiteSpace(expectedSid)
            || !string.Equals(expectedSid, actualSid, StringComparison.Ordinal))
        {
            throw new ElevationHandoffException("elevation_account_mismatch", HostStrings.ElevationAccountMismatchBody);
        }
    }

    internal static string[] BuildRelaunchArguments(
        bool startCore,
        bool startMinimized,
        bool diagnosticLog,
        bool enableDevTools,
        string userSid,
        string pipeName,
        string? activeCore = null)
    {
        var args = new List<string>(12) { LaunchOptions.ElevatedRestartFlag };
        if (startCore) args.Add(LaunchOptions.StartCoreFlag);
        if (startMinimized) args.Add(LaunchOptions.MinimizedFlag);
        if (diagnosticLog) args.Add(LaunchOptions.DiagnosticLogFlag);
        if (enableDevTools) args.Add(LaunchOptions.EnableDevToolsFlag);
        if (!string.IsNullOrWhiteSpace(activeCore))
        {
            args.Add(LaunchOptions.ActiveCoreFlag);
            args.Add(activeCore);
        }
        args.Add(LaunchOptions.ExpectedUserSidFlag);
        args.Add(userSid);
        args.Add(LaunchOptions.ElevationHandoffFlag);
        args.Add(pipeName);
        return [.. args];
    }

    internal async Task WaitForReadyAsync(Task replacementExit, Func<int?>? getExitCode = null)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var connected = _server.WaitForConnectionAsync(budget.Token);
        try
        {
            if (await Task.WhenAny(connected, replacementExit).ConfigureAwait(false) == replacementExit)
            {
                var exitCode = getExitCode?.Invoke();
                var code = exitCode is null or 3 ? "elevation_account_mismatch" : "elevation_failed";
                throw new ElevationHandoffException(code, HostStrings.ElevationHandoffRejectedBody);
            }

            await connected.ConfigureAwait(false);
            using var reader = new StreamReader(_server, Encoding.UTF8, leaveOpen: true);
            if (await reader.ReadLineAsync(budget.Token).ConfigureAwait(false) != "ready")
            {
                throw new ElevationHandoffException("elevation_failed", HostStrings.ElevationHandoffRejectedBody);
            }

            // Once readiness is read, acknowledge without another cancellation point
            // so the child can safely proceed to wait on the single-instance mutex.
            using var writer = new StreamWriter(_server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            writer.WriteLine("accepted");
        }
        finally
        {
            budget.Cancel();
            try { await connected.ConfigureAwait(false); }
            catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
        }
    }

    internal static void ConfirmReplacement(string expectedSid, string pipeName, TimeSpan? connectionTimeout = null)
    {
        ValidateSameUser(expectedSid, GetCurrentUserSid());
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using (var budget = new CancellationTokenSource(connectionTimeout ?? TimeSpan.FromSeconds(15)))
        {
            client.ConnectAsync(budget.Token).GetAwaiter().GetResult();
        }

        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        writer.WriteLine("ready");
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadLine() != "accepted")
        {
            throw new ElevationHandoffException("elevation_failed", HostStrings.ElevationHandoffRejectedBody);
        }
    }

    internal static async Task<(bool Ok, string? ErrorCode, string? Detail)> RelaunchElevatedAsync(
        bool startCore,
        bool startMinimized,
        bool diagnosticLog,
        bool enableDevTools,
        string? activeCore = null)
    {
        using var handoff = new ElevationHandoff();
        var arguments = BuildRelaunchArguments(
            startCore,
            startMinimized,
            diagnosticLog,
            enableDevTools,
            handoff.UserSid,
            handoff.PipeName,
            activeCore);

        try
        {
            using var replacement = Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", arguments))
            {
                WorkingDirectory = AppSettings.AppDirectory,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (replacement is null)
            {
                return (false, "elevation_failed", null);
            }

            await handoff.WaitForReadyAsync(
                replacement.WaitForExitAsync(),
                () =>
                {
                    try { return replacement.HasExited ? replacement.ExitCode : null; }
                    catch { return null; }
                }).ConfigureAwait(false);
            return (true, null, null);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "elevation_cancelled", null);
        }
        catch (ElevationHandoffException ex)
        {
            return (false, ex.ErrorCode, null);
        }
        catch (Exception ex)
        {
            return (false, "elevation_failed", ex.Message);
        }
    }

    public void Dispose() => _server.Dispose();
}
