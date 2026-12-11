// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ParrotTweak.Interop;

namespace ParrotTweak.Optimization;

public sealed class ServiceOptimizer(BackupManager backupManager)
{
    public int? GetStartType(string serviceName)
    {
        nint scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
        if (scm != nint.Zero)
        {
            try
            {
                nint svc = NativeMethods.OpenService(scm, serviceName, NativeMethods.SERVICE_QUERY_CONFIG);
                if (svc != nint.Zero)
                {
                    try
                    {
                        NativeMethods.QueryServiceConfig(svc, nint.Zero, 0, out uint needed);
                        if (needed > 0)
                        {
                            nint buf = Marshal.AllocHGlobal((int)needed);
                            try
                            {
                                if (NativeMethods.QueryServiceConfig(svc, buf, needed, out _))
                                {
                                    var cfg = Marshal.PtrToStructure<NativeMethods.QUERY_SERVICE_CONFIG>(buf);
                                    return (int)cfg.dwStartType;
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(buf);
                            }
                        }
                    }
                    finally
                    {
                        NativeMethods.CloseServiceHandle(svc);
                    }
                }
            }
            finally
            {
                NativeMethods.CloseServiceHandle(scm);
            }
        }

        // Fallback via Registry Services key
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", writable: false);
        return key?.GetValue("Start") is int start ? start : null;
    }

    public bool IsServiceDisabled(string serviceName)
    {
        int? start = GetStartType(serviceName);
        return start is null || start == (int)NativeMethods.SERVICE_DISABLED;
    }

    public (bool Success, bool RebootRequired, string Message) SetStartType(
        string serviceName,
        uint targetStartType,
        bool stopIfDisabled = true,
        bool startIfEnabled = false)
    {
        int? current = GetStartType(serviceName);
        if (current is null)
            return (true, false, $"[Skipped] Service '{serviceName}' is not present on this Windows edition.");

        backupManager.RecordServiceStartType(serviceName, current.Value);

        bool changedViaScm = false;
        nint scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
        if (scm != nint.Zero)
        {
            try
            {
                uint access = NativeMethods.SERVICE_CHANGE_CONFIG | NativeMethods.SERVICE_QUERY_STATUS
                            | (stopIfDisabled ? NativeMethods.SERVICE_STOP : 0)
                            | (startIfEnabled ? NativeMethods.SERVICE_START : 0);
                nint svc = NativeMethods.OpenService(scm, serviceName, access);
                if (svc != nint.Zero)
                {
                    try
                    {
                        changedViaScm = NativeMethods.ChangeServiceConfig(
                            svc,
                            NativeMethods.SERVICE_NO_CHANGE,
                            targetStartType,
                            NativeMethods.SERVICE_NO_CHANGE,
                            nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero);

                        if (stopIfDisabled && targetStartType == NativeMethods.SERVICE_DISABLED)
                            NativeMethods.ControlService(svc, NativeMethods.SERVICE_CONTROL_STOP, out _);
                        else if (startIfEnabled && targetStartType != NativeMethods.SERVICE_DISABLED)
                            NativeMethods.StartService(svc, 0, nint.Zero);
                    }
                    finally
                    {
                        NativeMethods.CloseServiceHandle(svc);
                    }
                }
            }
            finally
            {
                NativeMethods.CloseServiceHandle(scm);
            }
        }

        if (changedViaScm)
            return (true, false, $"Service '{serviceName}' start type set to {targetStartType}.");

        // Protected services (e.g. WaaSMedicSvc / DoSvc): fallback to direct registry Start value applied at boot
        try
        {
            string regPath = $@"HKLM\SYSTEM\CurrentControlSet\Services\{serviceName}";
            backupManager.RecordOriginalRegistryValue(regPath, "Start");
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", writable: true);
            if (key is not null)
            {
                key.SetValue("Start", (int)targetStartType, RegistryValueKind.DWord);
                return (true, true, $"[Reboot] Service '{serviceName}' updated via registry for next boot.");
            }
        }
        catch (Exception ex)
        {
            return (false, false, $"Failed to configure service '{serviceName}': {ex.Message}");
        }

        return (false, false, $"Windows refused live and registry start-type change for '{serviceName}'.");
    }

    public (int Repaired, int Healthy, int Absent) RestoreServiceGroup(IEnumerable<string> services)
    {
        int repaired = 0, healthy = 0, absent = 0;
        foreach (string svc in services)
        {
            int? cur = GetStartType(svc);
            if (cur is null)
            {
                absent++;
                continue;
            }

            uint desired = backupManager.TryGetOriginalServiceStartType(svc, out int orig) && orig != (int)NativeMethods.SERVICE_DISABLED
                ? (uint)orig
                : NativeMethods.SERVICE_DEMAND_START;

            if (cur.Value != (int)NativeMethods.SERVICE_DISABLED)
            {
                // Ensure started if needed
                SetStartType(svc, (uint)cur.Value, stopIfDisabled: false, startIfEnabled: true);
                healthy++;
            }
            else if (SetStartType(svc, desired, stopIfDisabled: false, startIfEnabled: true).Success)
            {
                repaired++;
            }
        }
        return (repaired, healthy, absent);
    }
}
