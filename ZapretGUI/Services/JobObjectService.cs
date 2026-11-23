using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZapretGUI.Services;

/// <summary>
/// Service that encapsulates Windows Job Object with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE.
/// When the hosting application terminates, Windows kernel automatically terminates all child processes.
/// Pure Win32 P/Invoke, no third-party NuGet dependencies.
/// </summary>
public sealed class JobObjectService : IDisposable
{
    private static readonly Lazy<JobObjectService> _instance = new(() => new JobObjectService());
    public static JobObjectService Instance => _instance.Value;

    private IntPtr _jobHandle = IntPtr.Zero;
    private bool _disposed = false;

    public JobObjectService()
    {
        InitializeJobObject();
    }

    private void InitializeJobObject()
    {
        try
        {
            _jobHandle = CreateJobObject(IntPtr.Zero, null);
            if (_jobHandle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                Debug.WriteLine($"[JobObject] Failed to create Job Object: {err}");
                return;
            }

            var extendedInfo = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };

            int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr pExtendedInfo = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(extendedInfo, pExtendedInfo, false);
                if (!SetInformationJobObject(_jobHandle, JobObjectInfoType.ExtendedLimitInformation, pExtendedInfo, (uint)length))
                {
                    int err = Marshal.GetLastWin32Error();
                    Debug.WriteLine($"[JobObject] SetInformationJobObject failed: {err}");
                }
                else
                {
                    Debug.WriteLine("[JobObject] Job Object successfully initialized with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pExtendedInfo);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[JobObject] Initialization exception: {ex.Message}");
        }
    }

    /// <summary>
    /// Assigns a running process to the Job Object.
    /// </summary>
    public bool AssignProcess(Process? process)
    {
        if (process == null || _jobHandle == IntPtr.Zero) return false;
        try
        {
            if (process.HasExited) return false;
            bool success = AssignProcessToJobObject(_jobHandle, process.Handle);
            if (!success)
            {
                int err = Marshal.GetLastWin32Error();
                Debug.WriteLine($"[JobObject] Failed to assign process {process.Id} to job: {err}");
                return false;
            }
            Debug.WriteLine($"[JobObject] Successfully assigned process {process.ProcessName} (PID: {process.Id}) to Job Object.");
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[JobObject] AssignProcess error: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Assigns a process handle directly to the Job Object.
    /// </summary>
    public bool AssignProcess(IntPtr processHandle)
    {
        if (processHandle == IntPtr.Zero || _jobHandle == IntPtr.Zero) return false;
        try
        {
            return AssignProcessToJobObject(_jobHandle, processHandle);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_jobHandle != IntPtr.Zero)
            {
                CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
        }
        GC.SuppressFinalize(this);
    }

    ~JobObjectService()
    {
        Dispose();
    }

    #region Win32 P/Invoke

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        JobObjectInfoType JobObjectInformationClass,
        IntPtr lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private enum JobObjectInfoType
    {
        ExtendedLimitInformation = 9
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryLimit;
        public UIntPtr PeakJobMemoryLimit;
    }

    #endregion
}
