using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Dashboard.Core;

internal sealed partial class CoreProcessJob : IDisposable
{
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const int JobObjectBasicProcessIdList = 3;
    private const int JobObjectExtendedLimitInformation = 9;
    private const int ErrorMoreData = 234;

    private readonly SafeFileHandle _handle;
    private bool _disposed;

    public unsafe CoreProcessJob()
    {
        var rawHandle = CreateJobObjectW(IntPtr.Zero, null);
        if (rawHandle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        _handle = new SafeFileHandle(rawHandle, ownsHandle: true);
        var limits = new JobObjectExtendedLimitInfo
        {
            Basic = new JobObjectBasicLimitInfo
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        if (!SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, &limits, sizeof(JobObjectExtendedLimitInfo)))
        {
            var error = new Win32Exception(Marshal.GetLastPInvokeError());
            _handle.Dispose();
            throw error;
        }
    }

    public void Add(Process process)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!AssignProcessToJobObject(_handle, process.SafeHandle))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    public Process? FindRestartedCore(string executablePath, int previousPid)
    {
        if (_disposed || string.IsNullOrWhiteSpace(executablePath)) return null;

        var fullTarget = Path.GetFullPath(executablePath);
        foreach (var id in QueryProcessIds())
        {
            if (id == previousPid) continue;

            Process process;
            try { process = Process.GetProcessById(id); }
            catch (ArgumentException) { continue; }

            var retained = false;
            try
            {
                if (!process.HasExited
                    && string.Equals(process.MainModule?.FileName, fullTarget, StringComparison.OrdinalIgnoreCase))
                {
                    retained = true;
                    return process;
                }
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
            finally
            {
                if (!retained) process.Dispose();
            }
        }

        return null;
    }

    internal int[] QueryProcessIds()
    {
        if (_disposed) return [];

        var capacity = 16;
        while (true)
        {
            var size = 8 + capacity * IntPtr.Size;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryInformationJobObject(_handle, JobObjectBasicProcessIdList, buffer, size, IntPtr.Zero))
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error != ErrorMoreData) throw new Win32Exception(error);
                    capacity = Math.Max(capacity * 2, Marshal.ReadInt32(buffer));
                    continue;
                }

                var count = Marshal.ReadInt32(buffer, 4);
                if (count <= 0) return [];
                var ids = new int[count];
                for (var i = 0; i < count; i++)
                {
                    ids[i] = checked((int)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size));
                }

                return ids;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInfo
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInfo
    {
        public JobObjectBasicLimitInfo Basic;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetInformationJobObject(
        SafeFileHandle hJob,
        int jobObjectInformationClass,
        JobObjectExtendedLimitInfo* lpJobObjectInformation,
        int cbJobObjectInformationLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle hJob, SafeProcessHandle hProcess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(
        SafeFileHandle hJob,
        int jobObjectInformationClass,
        IntPtr lpJobObjectInformation,
        int cbJobObjectInformationLength,
        IntPtr lpReturnLength);
}
