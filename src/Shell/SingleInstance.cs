using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Dashboard.Diagnostics;

namespace Dashboard.Shell;

internal sealed record SingleInstanceNames(string MutexName, string PipeName);

internal sealed class SingleInstance : IDisposable
{
    private const int ActivationTimeoutMs = 5000;

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly Action _activate;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _serverTask;
    private bool _disposed;

    private SingleInstance(Mutex mutex, string pipeName, Action activate)
    {
        _mutex = mutex;
        _pipeName = pipeName;
        _activate = activate;
        _serverTask = Task.Run(RunActivationServerAsync);
    }

    public static bool TryCreate(Action activate, bool waitForPreviousExit, out SingleInstance? instance) =>
        TryCreate(activate, waitForPreviousExit, GetNames(), out instance);

    internal static bool TryCreate(
        Action activate,
        bool waitForPreviousExit,
        SingleInstanceNames names,
        out SingleInstance? instance,
        Func<Mutex, int, bool>? waitForOwnership = null)
    {
        var mutex = CreateMutex(names.MutexName, out var createdNew);
        var ownsMutex = createdNew;
        if (!createdNew && waitForPreviousExit)
        {
            try
            {
                waitForOwnership ??= static (handle, timeout) => handle.WaitOne(timeout);
                ownsMutex = waitForOwnership(mutex, Timeout.Infinite);
            }
            catch (AbandonedMutexException)
            {
                ownsMutex = true;
            }
        }

        if (!ownsMutex)
        {
            mutex.Dispose();
            if (!SendActivation(names.PipeName))
            {
                HostLogger.Warn("single-instance", "Existing instance did not acknowledge activation.");
            }

            instance = null;
            return false;
        }

        instance = new SingleInstance(mutex, names.PipeName, activate);
        return true;
    }

    internal static SingleInstanceNames GetNames(string? sid = null)
    {
        sid ??= ElevationHandoff.GetCurrentUserSid();
        var suffix = sid.Replace('-', '.');
        return new SingleInstanceNames(
            $@"Local\Dashboard.SingleInstance.{suffix}",
            $"Dashboard.Activate.{suffix}");
    }

    private async Task RunActivationServerAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = CreatePipeServer(_pipeName);
                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true)
                {
                    AutoFlush = true
                };
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                budget.CancelAfter(ActivationTimeoutMs);

                var command = await ReadCommandAsync(reader, budget.Token).ConfigureAwait(false);
                if (string.Equals(command, "activate", StringComparison.Ordinal))
                {
                    try
                    {
                        _activate();
                        await writer.WriteLineAsync("ok").ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        HostLogger.Error("single-instance", "Activation callback failed.", ex);
                        await writer.WriteLineAsync("error").ConfigureAwait(false);
                    }
                }
                else
                {
                    await writer.WriteLineAsync("unknown").ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (_cts.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                HostLogger.Error("single-instance", "Activation pipe server failed.", ex);
                try { await Task.Delay(200, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    internal static async Task<string> ReadCommandAsync(StreamReader reader, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[1];
        while (await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) != 0)
        {
            if (buffer[0] == '\n') return text.ToString().TrimEnd('\r');
            if (text.Length >= 32) return "";
            text.Append(buffer[0]);
        }

        return "";
    }

    private static bool SendActivation(string pipeName)
    {
        try
        {
            using var budget = new CancellationTokenSource(ActivationTimeoutMs);
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.ConnectAsync(budget.Token).GetAwaiter().GetResult();
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            writer.WriteLine("activate");
            var response = reader.ReadLineAsync(budget.Token).AsTask().GetAwaiter().GetResult();
            return string.Equals(response, "ok", StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            HostLogger.Warn("single-instance", $"Failed to activate existing instance: {ex.Message}");
            return false;
        }
    }

    private static Mutex CreateMutex(string name, out bool createdNew)
    {
        var security = new MutexSecurity();
        foreach (var sid in GetAllowedSids())
        {
            security.AddAccessRule(new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow));
        }

        return MutexAcl.Create(true, name, out createdNew, security);
    }

    private static NamedPipeServerStream CreatePipeServer(string pipeName)
    {
        var security = new PipeSecurity();
        foreach (var sid in GetAllowedSids())
        {
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            4096,
            4096,
            security);
    }

    private static SecurityIdentifier[] GetAllowedSids() =>
    [
        new SecurityIdentifier(ElevationHandoff.GetCurrentUserSid()),
        new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
    ];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _serverTask.Wait(TimeSpan.FromSeconds(2)); }
        catch { }
        _cts.Dispose();
        try { _mutex.ReleaseMutex(); }
        catch (ApplicationException) { }
        _mutex.Dispose();
    }
}
