// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using ParrotTweak.Interop;
using ParrotTweak.Models;

namespace ParrotTweak.Optimization;

public sealed class HardwareOptimizer(BackupManager backupManager)
{
    // ── 1. MSI Mode (Message-Signaled Interrupts) ─────────────────────────────
    public IReadOnlyList<MsiDeviceInfo> ScanMsiDevices()
    {
        var list = new List<MsiDeviceInfo>();
        using var pciRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI", writable: false);
        if (pciRoot is null)
            return list;

        foreach (string devId in pciRoot.GetSubKeyNames())
        {
            using var devKey = pciRoot.OpenSubKey(devId, writable: false);
            if (devKey is null) continue;

            foreach (string instId in devKey.GetSubKeyNames())
            {
                using var instKey = devKey.OpenSubKey(instId, writable: false);
                if (instKey is null) continue;

                string? service = instKey.GetValue("Service") as string;
                string? cls = instKey.GetValue("Class") as string;
                if (string.IsNullOrWhiteSpace(service))
                    continue;

                // Skip PCI bridges / system chipset infrastructure
                if (service.Equals("pci", StringComparison.OrdinalIgnoreCase) ||
                    service.Equals("acpi", StringComparison.OrdinalIgnoreCase))
                    continue;

                string friendly = CleanDeviceDescription(
                    (instKey.GetValue("FriendlyName") ?? instKey.GetValue("DeviceDesc")) as string ?? devId);

                using var msiKey = instKey.OpenSubKey(@"Device Parameters\Interrupt Management\MessageSignaledInterruptProperties", writable: false);
                using var prioKey = instKey.OpenSubKey(@"Device Parameters\Interrupt Management\Affinity Policy", writable: false);

                bool hasCap = msiKey is not null || cls is "Display" or "Net" or "SCSIAdapter" or "USB" or "MEDIA";
                if (!hasCap)
                    continue;

                bool enabled = (msiKey?.GetValue("MSISupported") is int m && m == 1);
                int prio = prioKey?.GetValue("DevicePriority") is int p ? p : 0;

                list.Add(new MsiDeviceInfo($@"PCI\{devId}\{instId}", friendly, cls ?? "PCI", enabled, prio, msiKey is not null));
            }
        }

        return list.OrderBy(d => d.Category).ThenBy(d => d.FriendlyName).ToList();
    }

    public (bool Success, string Message) ApplyMsiMode(string instanceId, bool enable, int devicePriority = 0)
    {
        if (!ProcessRunner.IsAdministrator())
            return (false, "Administrator privileges required for PCI MSI Mode configuration.");

        string relPath = $@"SYSTEM\CurrentControlSet\Enum\{instanceId}\Device Parameters\Interrupt Management";
        using var intMgmtKey = Registry.LocalMachine.CreateSubKey(relPath, writable: true);
        if (intMgmtKey is null)
            return (false, $"Device registry key not found: {instanceId}");

        using var existingMsi = intMgmtKey.OpenSubKey("MessageSignaledInterruptProperties", writable: false);
        using var existingAff = intMgmtKey.OpenSubKey("Affinity Policy", writable: false);

        backupManager.RecordMsiBackup(new MsiDeviceBackup
        {
            InstanceId = instanceId,
            HadMsiKey = existingMsi is not null,
            MsiSupported = existingMsi?.GetValue("MSISupported") as int?,
            DevicePriority = existingAff?.GetValue("DevicePriority") as int?
        });

        using var msiWrite = intMgmtKey.CreateSubKey("MessageSignaledInterruptProperties", writable: true);
        msiWrite.SetValue("MSISupported", enable ? 1 : 0, RegistryValueKind.DWord);

        using var affWrite = intMgmtKey.CreateSubKey("Affinity Policy", writable: true);
        if (devicePriority is >= 1 and <= 3)
            affWrite.SetValue("DevicePriority", devicePriority, RegistryValueKind.DWord);
        else
            affWrite.DeleteValue("DevicePriority", throwOnMissingValue: false);

        return (true, $"MSI Mode {(enable ? "enabled" : "disabled")} (priority={devicePriority}) for '{instanceId}'. Restart Windows to apply.");
    }

    public int RestoreAllMsiChanges()
    {
        int restored = 0;
        var snapshot = backupManager.GetSnapshotCopy();
        foreach (var bak in snapshot.MsiDevices.Values)
        {
            try
            {
                string relPath = $@"SYSTEM\CurrentControlSet\Enum\{bak.InstanceId}\Device Parameters\Interrupt Management";
                using var intMgmt = Registry.LocalMachine.OpenSubKey(relPath, writable: true);
                if (intMgmt is null) continue;

                if (!bak.HadMsiKey)
                {
                    intMgmt.DeleteSubKeyTree("MessageSignaledInterruptProperties", throwOnMissingSubKey: false);
                }
                else if (bak.MsiSupported.HasValue)
                {
                    using var msi = intMgmt.CreateSubKey("MessageSignaledInterruptProperties", writable: true);
                    msi.SetValue("MSISupported", bak.MsiSupported.Value, RegistryValueKind.DWord);
                }

                using var aff = intMgmt.OpenSubKey("Affinity Policy", writable: true);
                if (aff is not null)
                {
                    if (bak.DevicePriority.HasValue)
                        aff.SetValue("DevicePriority", bak.DevicePriority.Value, RegistryValueKind.DWord);
                    else
                        aff.DeleteValue("DevicePriority", throwOnMissingValue: false);
                }
                restored++;
            }
            catch { }
        }
        return restored;
    }

    // ── 2. GPU & Device Interrupt Affinity ───────────────────────────────────
    public (bool Success, string Message) ApplyDeviceInterruptAffinity(string instanceId, ulong cpuBitmask)
    {
        if (!ProcessRunner.IsAdministrator())
            return (false, "Administrator privileges required for Interrupt Affinity.");
        if (cpuBitmask == 0)
            return (false, "CPU affinity bitmask cannot be zero.");

        string relPath = $@"SYSTEM\CurrentControlSet\Enum\{instanceId}\Device Parameters\Interrupt Management\Affinity Policy";
        using var existing = Registry.LocalMachine.OpenSubKey(relPath, writable: false);
        byte[]? origMask = existing?.GetValue("AssignmentSetOverride") as byte[];

        backupManager.RecordAffinityBackup(new AffinityDeviceBackup
        {
            InstanceId = instanceId,
            HadAffinityKey = existing is not null,
            DevicePolicy = existing?.GetValue("DevicePolicy") as int?,
            AssignmentSetOverrideHex = origMask is not null ? Convert.ToHexString(origMask) : null
        });

        using var key = Registry.LocalMachine.CreateSubKey(relPath, writable: true);
        // DevicePolicy = 4 -> IrqPolicySpecifiedProcessors
        key.SetValue("DevicePolicy", 4, RegistryValueKind.DWord);
        key.SetValue("AssignmentSetOverride", BitConverter.GetBytes(cpuBitmask), RegistryValueKind.Binary);

        return (true, $"Interrupt Affinity pinned to mask 0x{cpuBitmask:X} for '{instanceId}'. Restart Windows to apply.");
    }

    public (bool Success, string Message) ResetDeviceInterruptAffinity(string instanceId)
    {
        string relPath = $@"SYSTEM\CurrentControlSet\Enum\{instanceId}\Device Parameters\Interrupt Management\Affinity Policy";
        using var key = Registry.LocalMachine.OpenSubKey(relPath, writable: true);
        if (key is null)
            return (true, "Device already uses Windows default interrupt policy.");

        key.DeleteValue("DevicePolicy", throwOnMissingValue: false);
        key.DeleteValue("AssignmentSetOverride", throwOnMissingValue: false);
        return (true, $"Interrupt Affinity reset to Windows default for '{instanceId}'. Restart Windows to apply.");
    }

    // ── 3. Network Interrupt Moderation & RSS ────────────────────────────────
    public IReadOnlyList<NetworkAdapterOptimizationInfo> ScanNetworkAdapters()
    {
        string ps = """
            $ErrorActionPreference='SilentlyContinue'
            $adapters = @(Get-NetAdapter -Physical)
            if ($adapters.Count -eq 0) { $adapters = @(Get-NetAdapter | Where-Object { $_.HardwareInterface -eq $true }) }
            $out = foreach ($a in $adapters) {
                $ps = @(Get-NetAdapterAdvancedProperty -Name $a.Name -AllProperties)
                $m = $ps | Where-Object { $_.RegistryKeyword -eq '*InterruptModeration' -or $_.DisplayName -match 'Interrupt.*Moderation' } | Select-Object -First 1
                $r = Get-NetAdapterRss -Name $a.Name
                [pscustomobject]@{
                    Name = [string]$a.Name
                    Description = [string]$a.InterfaceDescription
                    InterfaceGuid = [string]$a.InterfaceGuid
                    Status = [string]$a.Status
                    LinkSpeed = [string]$a.LinkSpeed
                    RssSupported = ($null -ne $r)
                    RssEnabled = if ($r) { [bool]$r.Enabled } else { $false }
                    RssMaxProcessors = if ($r) { [int]$r.MaxProcessors } else { 0 }
                    InterruptModerationSupported = ($null -ne $m)
                    InterruptModerationValue = if ($m) { [string]$m.DisplayValue } else { '' }
                }
            }
            ConvertTo-Json -InputObject @($out) -Compress
            """;

        var res = ProcessRunner.RunPowerShell(ps);
        if (!res.IsSuccess || string.IsNullOrWhiteSpace(res.StdOut))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<NetworkAdapterOptimizationInfo>>(res.StdOut.Trim(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public (bool Success, string Message) ConfigureAdapterRss(string adapterName, bool enabled, int maxProcessors)
    {
        string safe = adapterName.Replace("'", "''");
        int cores = Math.Clamp(maxProcessors, 1, Environment.ProcessorCount);
        string boolLit = enabled ? "$true" : "$false";
        var res = ProcessRunner.RunPowerShell(
            $"Set-NetAdapterRss -Name '{safe}' -Enabled {boolLit} -MaxProcessors {cores} -ErrorAction Stop");
        return (res.IsSuccess, res.IsSuccess
            ? $"RSS on '{adapterName}' set to Enabled={enabled}, MaxProcessors={cores}."
            : $"RSS update failed: {res.Combined}");
    }

    public (bool Success, string Message) ConfigureInterruptModeration(string adapterName, bool enabled)
    {
        string safe = adapterName.Replace("'", "''");
        int regVal = enabled ? 1 : 0;
        var res = ProcessRunner.RunPowerShell(
            $"Set-NetAdapterAdvancedProperty -Name '{safe}' -RegistryKeyword '*InterruptModeration' -RegistryValue {regVal} -ErrorAction Stop");
        return (res.IsSuccess, res.IsSuccess
            ? $"Interrupt Moderation on '{adapterName}' {(enabled ? "enabled" : "disabled")}."
            : $"Interrupt Moderation update failed: {res.Combined}");
    }

    // ── 4. Timer Resolution & Sleep(1) Precision ─────────────────────────────
    public TimerResolutionStatus QueryTimerAndMeasureSleep(int samples = 40)
    {
        NativeMethods.NtQueryTimerResolution(out int coarsest, out int finest, out int current);

        var durations = new double[samples];
        long freq = Stopwatch.Frequency;
        // Warmup
        Thread.Sleep(1);
        for (int i = 0; i < samples; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(1);
            long t1 = Stopwatch.GetTimestamp();
            durations[i] = (t1 - t0) * 1000.0 / freq;
        }
        Array.Sort(durations);
        double avg = durations.Average();
        double p99 = durations[Math.Clamp((int)(samples * 0.99), 0, samples - 1)];

        return new TimerResolutionStatus(
            Minimum100Ns: finest,
            Maximum100Ns: coarsest,
            Current100Ns: current,
            CurrentMs: current / 10_000.0,
            FinestMs: finest / 10_000.0,
            CoarsestMs: coarsest / 10_000.0,
            MeasuredSleep1AvgMs: avg,
            MeasuredSleep1P99Ms: p99);
    }

    public (bool Success, TimerResolutionStatus Status, string Message) SetTimerResolutionMicroseconds(int desiredMicroseconds, bool enableWin11GlobalTimer = false)
    {
        NativeMethods.NtQueryTimerResolution(out int coarsest, out int finest, out _);
        if (desiredMicroseconds <= 0)
        {
            NativeMethods.NtSetTimerResolution(0, false, out _);
            var stReset = QueryTimerAndMeasureSleep();
            return (true, stReset, $"Timer request cleared (current step: {stReset.CurrentMs:F3} ms, Sleep(1)={stReset.MeasuredSleep1AvgMs:F2} ms).");
        }

        int desired100Ns = Math.Clamp(desiredMicroseconds * 10, finest, coarsest);
        int ntStatus = NativeMethods.NtSetTimerResolution(desired100Ns, true, out int applied100Ns);

        if (enableWin11GlobalTimer && ProcessRunner.IsAdministrator())
        {
            const string keyPath = @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
            backupManager.RecordOriginalRegistryValue(keyPath, "GlobalTimerResolutionRequests");
            using var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", writable: true);
            key.SetValue("GlobalTimerResolutionRequests", 1, RegistryValueKind.DWord);
        }

        var st = QueryTimerAndMeasureSleep();
        return (ntStatus == 0, st,
            $"Timer resolution set to {applied100Ns / 10_000.0:F3} ms (measured Sleep(1) avg: {st.MeasuredSleep1AvgMs:F2} ms, P99: {st.MeasuredSleep1P99Ms:F2} ms).");
    }

    // ── 5. Resizable BAR / Smart Access Memory Driver Flag ───────────────────
    public (bool Success, string Message) ApplyResizableBarDriverFlag()
    {
        if (!ProcessRunner.IsAdministrator())
            return (false, "Administrator privileges required for Resizable BAR driver flags.");

        bool wroteAny = false;

        // NVIDIA driver key
        using (var nvService = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm"))
        {
            if (nvService is not null)
            {
                const string nvKey = @"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm\Global\NVTweak";
                backupManager.RecordOriginalRegistryValue(nvKey, "RMResizeBarDisable");
                using var k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm\Global\NVTweak", writable: true);
                k.SetValue("RMResizeBarDisable", 0, RegistryValueKind.DWord);
                wroteAny = true;
            }
        }

        // AMD driver key
        using (var amdService = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\amdkmdag", writable: true))
        {
            if (amdService is not null)
            {
                const string amdKey = @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag";
                backupManager.RecordOriginalRegistryValue(amdKey, "KMD_EnableSAM");
                backupManager.RecordOriginalRegistryValue(amdKey, "DalReBARSupport");
                amdService.SetValue("KMD_EnableSAM", 1, RegistryValueKind.DWord);
                amdService.SetValue("DalReBARSupport", 1, RegistryValueKind.DWord);
                wroteAny = true;
            }
        }

        return wroteAny
            ? (true, "Driver-side Resizable BAR / Smart Access Memory registry flags enabled. Ensure Above 4G Decoding & Re-Size BAR are enabled in UEFI/BIOS, then reboot.")
            : (false, "No NVIDIA (nvlddmkm) or AMD (amdkmdag) kernel driver key detected (Intel Arc enables ReBAR natively via UEFI).");
    }

    // ── 6. Drive TRIM / Defrag Optimizer ─────────────────────────────────────
    public static (bool Success, string Message) OptimizeDrives(string? driveLetter = null)
    {
        string arg = string.IsNullOrWhiteSpace(driveLetter)
            ? "/C /O"
            : $"{driveLetter.TrimEnd(':', '\\')}: /O";
        var res = ProcessRunner.Run("defrag.exe", arg, 300_000);
        return (res.IsSuccess, res.IsSuccess ? $"Drive optimization completed ({arg})." : $"defrag.exe reported: {res.Combined}");
    }

    private static string CleanDeviceDescription(string raw)
    {
        int semi = raw.LastIndexOf(';');
        return semi >= 0 && semi + 1 < raw.Length ? raw[(semi + 1)..].Trim() : raw.Trim();
    }
}
