using System.Runtime.InteropServices;

namespace PlayerDlna.AirPlay;

internal enum BonjourServiceState
{
    Missing,
    Running,
    Stopped,
    Unknown
}

internal static class BonjourServiceStatus
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ErrorServiceDoesNotExist = 1060;
    private const uint ServiceStopped = 0x00000001;
    private const uint ServiceRunning = 0x00000004;

    private static readonly string[] ServiceNames =
    [
        "Bonjour Service",
        "mDNSResponder"
    ];

    public static BonjourServiceState GetState()
    {
        var scmHandle = OpenSCManagerW(null, null, ScManagerConnect);
        if (scmHandle == IntPtr.Zero)
            return BonjourServiceState.Unknown;

        try
        {
            foreach (var serviceName in ServiceNames)
            {
                var serviceHandle = OpenServiceW(scmHandle, serviceName, ServiceQueryStatus);
                if (serviceHandle == IntPtr.Zero)
                {
                    if (Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist)
                        continue;

                    return BonjourServiceState.Unknown;
                }

                try
                {
                    if (!QueryServiceStatus(serviceHandle, out var status))
                        return BonjourServiceState.Unknown;

                    return status.dwCurrentState switch
                    {
                        ServiceRunning => BonjourServiceState.Running,
                        ServiceStopped => BonjourServiceState.Stopped,
                        _ => BonjourServiceState.Unknown
                    };
                }
                finally
                {
                    CloseServiceHandle(serviceHandle);
                }
            }

            return BonjourServiceState.Missing;
        }
        finally
        {
            CloseServiceHandle(scmHandle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr hService, out ServiceStatus lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);
}
