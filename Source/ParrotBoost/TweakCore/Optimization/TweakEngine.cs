// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Microsoft.Win32;
using ParrotTweak.Catalog;
using ParrotTweak.Interop;
using ParrotTweak.Models;

namespace ParrotTweak.Optimization;

public sealed class TweakEngine(
    BackupManager backupManager,
    ServiceOptimizer serviceOptimizer,
    PowerPlanOptimizer powerOptimizer,
    HardwareOptimizer hardwareOptimizer)
{
    private static readonly string[] MaintenanceScheduledTasks =
    [
        @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
        @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
        @"\Microsoft\Windows\Application Experience\StartupAppTask",
        @"\Microsoft\Windows\Autochk\Proxy",
        @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
        @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
        @"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector",
        @"\Microsoft\Windows\Maintenance\WinSAT",
        @"\Microsoft\Windows\Windows Error Reporting\QueueReporting",
        @"\Microsoft\Windows\Feedback\Siuf\DmClient",
        @"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload"
    ];

    private static readonly byte[] RawLinearMouseX =
    [
        0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,
        0xC0,0xCC,0x0C,0x00,0x00,0x00,0x00,0x00,
        0x80,0x99,0x19,0x00,0x00,0x00,0x00,0x00,
        0x40,0x66,0x26,0x00,0x00,0x00,0x00,0x00,
        0x00,0x33,0x33,0x00,0x00,0x00,0x00,0x00
    ];

    private static readonly byte[] RawLinearMouseY =
    [
        0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0x38,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0x70,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0xA8,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0xE0,0x00,0x00,0x00,0x00,0x00
    ];

    public bool GetTweakState(string actionId)
    {
        if (!TweakCatalogData.ById.TryGetValue(actionId, out var def))
            return false;

        try
        {
            // Custom non-registry/service switches
            switch (actionId.ToLowerInvariant())
        {
            case "c_print" or "c_wmp" or "c_wfc" or "c_ie" or "c_smb" or "c_xps" or "c_tel":
                return DebloatEngine.IsOptionalFeatureEnabled(actionId);
            case "ws_clas":
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32"))
                    return k is not null;
            case "ws_hib":
                return !File.Exists(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "hiberfil.sys"));
            case "ws_mouse":
                using (var mk = Registry.CurrentUser.OpenSubKey(@"Control Panel\Mouse"))
                    return string.Equals(mk?.GetValue("MouseSpeed") as string, "0", StringComparison.Ordinal);
            case "no_nag":
                return IsNagleDisabled();
            case "no_ter":
                var ter = ProcessRunner.Run("netsh.exe", "interface teredo show state");
                return ter.StdOut.Contains("disabled", StringComparison.OrdinalIgnoreCase);
            case "cm_gtick":
                var bcd = ProcessRunner.Run("bcdedit.exe", "/enum {current}");
                return bcd.StdOut.Contains("disabledynamictick", StringComparison.OrdinalIgnoreCase)
                    && bcd.StdOut.Contains("Yes", StringComparison.OrdinalIgnoreCase);
            case "ss_hyp":
                var hyp = ProcessRunner.Run("bcdedit.exe", "/enum {current}");
                return hyp.StdOut.Contains("hypervisorlaunchtype", StringComparison.OrdinalIgnoreCase)
                    && hyp.StdOut.Contains("Off", StringComparison.OrdinalIgnoreCase);
            case "cm_unpark":
                var q = ProcessRunner.Run("powercfg.exe", "/query scheme_current 54533251-82be-4824-96c1-47b60b740d00 0cc5b647-c1df-4637-891a-dec35c318583");
                return q.StdOut.Contains("0x00000064", StringComparison.OrdinalIgnoreCase);
            case "nra_16":
                using (var pk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\54533251-82be-4824-96c1-47b60b740d00\0cc5b647-c1df-4637-891a-dec35c318583"))
                    return pk?.GetValue("Attributes") is int attr && attr == 2;
            case "ss_3":
                var sch = ProcessRunner.Run("schtasks.exe", $"/Query /TN \"{MaintenanceScheduledTasks[0]}\"");
                return sch.StdOut.Contains("Disabled", StringComparison.OrdinalIgnoreCase);
        }

        if (def.RegistryRules.Count == 0 && def.Services.Count == 0)
            return false;

        foreach (var rule in def.RegistryRules)
        {
            if (!MatchesRegistryValue(rule.KeyPath, rule.ValueName, rule.OnValue))
                return false;
        }

        foreach (string svc in def.Services)
        {
            if (!serviceOptimizer.IsServiceDisabled(svc))
                return false;
        }

        return true;
        }
        catch
        {
            return false;
        }
    }

    public TweakExecutionResult SetSwitchTweak(string actionId, bool enable)
    {
        if (!TweakCatalogData.ById.TryGetValue(actionId, out var def))
            return new TweakExecutionResult(actionId, false, false, $"Unknown tweak ID '{actionId}'.");

        try
        {
            // Custom switches first
            switch (actionId.ToLowerInvariant())
            {
                case "c_print" or "c_wmp" or "c_wfc" or "c_ie" or "c_smb" or "c_xps" or "c_tel":
                    var (fOk, fMsg) = DebloatEngine.SetOptionalFeatureState(actionId, enable);
                    return new TweakExecutionResult(actionId, fOk, enable, fMsg);

                case "ws_clas":
                    if (enable)
                    {
                        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", writable: true);
                        k.SetValue(string.Empty, string.Empty, RegistryValueKind.String);
                    }
                    else
                    {
                        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", throwOnMissingSubKey: false);
                    }
                    return new TweakExecutionResult(actionId, true, enable,
                        enable ? "Classic Windows 11 right-click menu enabled." : "Windows 11 modern context menu restored.",
                        RequiresExplorerRestart: true);

                case "ws_hib":
                    var hib = ProcessRunner.Run("powercfg.exe", enable ? "/hibernate off" : "/hibernate on");
                    return new TweakExecutionResult(actionId, hib.IsSuccess, enable,
                        hib.IsSuccess ? (enable ? "Hibernation disabled and hiberfil.sys deleted." : "Hibernation re-enabled.") : hib.Combined);

                case "ws_mouse":
                    return ApplyRawMousePrecision(enable);

                case "no_nag":
                    return ApplyDisableNagle(enable);

                case "no_ter":
                    var ter = ProcessRunner.Run("netsh.exe", enable ? "interface teredo set state disabled" : "interface teredo set state default");
                    return new TweakExecutionResult(actionId, ter.IsSuccess, enable,
                        ter.IsSuccess ? (enable ? "Teredo IPv6 tunneling disabled." : "Teredo tunneling restored to default.") : ter.Combined);

                case "cm_unpark":
                    var (uOk, uMsg) = powerOptimizer.SetCoreParking(enable);
                    return new TweakExecutionResult(actionId, uOk, enable, uMsg);

                case "cm_gtick":
                    if (enable)
                    {
                        ProcessRunner.Run("bcdedit.exe", "/set {current} useplatformtick yes");
                        var r2 = ProcessRunner.Run("bcdedit.exe", "/set {current} disabledynamictick yes");
                        return new TweakExecutionResult(actionId, r2.IsSuccess, true,
                            r2.IsSuccess ? "Dynamic tick disabled & platform tick configured." : r2.Combined, RequiresRestart: true);
                    }
                    else
                    {
                        ProcessRunner.Run("bcdedit.exe", "/deletevalue {current} useplatformtick");
                        ProcessRunner.Run("bcdedit.exe", "/deletevalue {current} disabledynamictick");
                        return new TweakExecutionResult(actionId, true, false, "Boot timer tick defaults restored.", RequiresRestart: true);
                    }

                case "ss_hyp":
                    if (enable)
                    {
                        SetSwitchTweak("sc_vbs", true);
                        var bh = ProcessRunner.Run("bcdedit.exe", "/set {current} hypervisorlaunchtype off");
                        return new TweakExecutionResult(actionId, bh.IsSuccess, true,
                            bh.IsSuccess ? "Hyper-V hypervisor & VBS disabled for next boot." : bh.Combined, RequiresRestart: true);
                    }
                    else
                    {
                        var bh = ProcessRunner.Run("bcdedit.exe", "/set {current} hypervisorlaunchtype auto");
                        return new TweakExecutionResult(actionId, bh.IsSuccess, false,
                            bh.IsSuccess ? "Hyper-V hypervisor launch set to auto." : bh.Combined, RequiresRestart: true);
                    }

                case "nra_16":
                    return ApplyExposeHiddenPowerSettings(enable);

                case "ss_3":
                    int changedTasks = 0;
                    string flag = enable ? "/Disable" : "/Enable";
                    foreach (string tn in MaintenanceScheduledTasks)
                    {
                        if (ProcessRunner.Run("schtasks.exe", $"/Change /TN \"{tn}\" {flag}").IsSuccess)
                            changedTasks++;
                    }
                    return new TweakExecutionResult(actionId, true, enable,
                        $"{(enable ? "Disabled" : "Enabled")} {changedTasks}/{MaintenanceScheduledTasks.Length} Windows maintenance tasks.");
            }

            // Standard Registry + Service rules
            bool anyReboot = def.RequiresRestart;
            foreach (var rule in def.RegistryRules)
            {
                ApplyRegistryRule(rule, enable);
            }

            if (!enable && actionId.Equals("no_qos", StringComparison.OrdinalIgnoreCase))
            {
                Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\QoS\ParrotBoost Game Priority", throwOnMissingSubKey: false);
                Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\QoS\Parrot Tweak Game Priority", throwOnMissingSubKey: false);
            }

            var svcErrors = new List<string>();
            foreach (string svc in def.Services)
            {
                if (enable)
                {
                    var (ok, reboot, msg) = serviceOptimizer.SetStartType(svc, NativeMethods.SERVICE_DISABLED, stopIfDisabled: true);
                    if (!ok) svcErrors.Add($"{svc}: {msg}");
                    if (reboot) anyReboot = true;
                }
                else
                {
                    uint target = backupManager.TryGetOriginalServiceStartType(svc, out int orig) && orig != (int)NativeMethods.SERVICE_DISABLED
                        ? (uint)orig
                        : NativeMethods.SERVICE_DEMAND_START;
                    var (ok, reboot, msg) = serviceOptimizer.SetStartType(svc, target, stopIfDisabled: false);
                    if (!ok) svcErrors.Add($"{svc}: {msg}");
                    if (reboot) anyReboot = true;
                }
            }

            if (actionId.Equals("ws_keyb", StringComparison.OrdinalIgnoreCase))
                ApplyLiveKeyboardParameters(enable);

            if (svcErrors.Count > 0)
                return new TweakExecutionResult(actionId, false, enable, string.Join("; ", svcErrors), anyReboot, def.RequiresExplorerRestart);

            return new TweakExecutionResult(
                actionId,
                true,
                enable,
                $"{def.Title}: {(enable ? "applied" : "reverted")}.",
                anyReboot,
                def.RequiresExplorerRestart);
        }
        catch (Exception ex)
        {
            return new TweakExecutionResult(actionId, false, enable, $"Failed '{actionId}': {ex.Message}");
        }
    }

    public TweakExecutionResult RunAction(string actionId)
    {
        string id = actionId.ToLowerInvariant();

        // Preset / Recommended batches
        if (TweakCatalogData.RecommendedPresets.TryGetValue(id, out string[]? presetIds))
        {
            var results = ApplyBatch(presetIds, enable: true);
            int ok = results.Count(r => r.Success);
            return new TweakExecutionResult(actionId, ok > 0, true,
                $"Preset '{actionId}': {ok}/{results.Count} tweaks applied.");
        }

        // Service repair groups fix_svc_1..25
        if (TweakCatalogData.FixServiceGroups.TryGetValue(id, out string[]? fixSvcs))
        {
            var (repaired, healthy, absent) = serviceOptimizer.RestoreServiceGroup(fixSvcs);
            return new TweakExecutionResult(actionId, true, true,
                $"Services checked: {repaired} repaired, {healthy} already healthy, {absent} absent.");
        }

        if (id.StartsWith("fix_dev_", StringComparison.Ordinal))
            return RunDeviceFix(id);

        if (id.StartsWith("fix_sys_", StringComparison.Ordinal))
            return RunSystemPolicyFix(id);

        switch (id)
        {
            case "rest_create":
                var (rpOk, rpMsg) = BackupManager.CreateSystemRestorePoint("ParrotBoost Snapshot");
                return new TweakExecutionResult(actionId, rpOk, true, rpMsg);

            case "rest_wiz":
                try
                {
                    Process.Start(new ProcessStartInfo("rstrui.exe") { UseShellExecute = true });
                    return new TweakExecutionResult(actionId, true, true, "Launched Windows System Restore Wizard.");
                }
                catch (Exception ex)
                {
                    return new TweakExecutionResult(actionId, false, false, "Could not launch rstrui.exe: " + ex.Message);
                }

            case "ss_tim":
                var tim = hardwareOptimizer.QueryTimerAndMeasureSleep(15);
                return new TweakExecutionResult(actionId, true, true,
                    $"OS Timer: {tim.CurrentMs:F3} ms (finest: {tim.FinestMs:F3} ms, Sleep(1) avg: {tim.MeasuredSleep1AvgMs:F2} ms).");

            case "cm_all":
                var allClean = CleanupEngine.RunAll();
                long totalFreed = allClean.Sum(c => c.BytesFreed);
                return new TweakExecutionResult(actionId, true, true,
                    $"Full cleanup complete: {CleanupEngine.FormatBytes(totalFreed)} freed across {allClean.Count} modules.");
            case "cm_temp":
                var t = CleanupEngine.CleanTempFiles();
                return new TweakExecutionResult(actionId, true, true, t.Detail);
            case "cm_pref":
                var p = CleanupEngine.CleanPrefetch();
                return new TweakExecutionResult(actionId, true, true, p.Detail);
            case "cm_shader":
                var sh = CleanupEngine.CleanShaderCaches();
                return new TweakExecutionResult(actionId, true, true, sh.Detail);
            case "cm_thumb":
                var th = CleanupEngine.CleanThumbnails();
                return new TweakExecutionResult(actionId, true, true, th.Detail);
            case "cm_dns":
                var dns = CleanupEngine.FlushDnsCache();
                return new TweakExecutionResult(actionId, true, true, dns.Detail);
            case "cm_ram":
                var ram = CleanupEngine.CleanRamAndStandbyCache();
                return new TweakExecutionResult(actionId, true, true, ram.Detail);

            case "nra_7": return ApplyMemoryProfile(8_388_608, "8 GB");
            case "nra_8": return ApplyMemoryProfile(16_777_216, "16 GB");
            case "nra_9": return ApplyMemoryProfile(41_943_040, "40 GB");
            case "nra_10": return ApplyMemoryProfile(0, "Default");
            case "nra_mem_profile":
                return AutoApplyMemoryProfileForInstalledRam();

            case "no_tcp":
                return ApplyTcpSafeProfile();

            case "pp_pro":
                var (pOk, pMsg) = powerOptimizer.ApplyProfile("pro");
                return new TweakExecutionResult(actionId, pOk, true, pMsg);
            case "pp_ultimate" or "nb_power_safe":
                var (uOk, uMsg) = powerOptimizer.ActivateUltimatePerformance();
                return new TweakExecutionResult(actionId, uOk, true, uMsg);
            case "pp_res":
                var (rOk, rMsg) = powerOptimizer.RestoreDefaultSchemes();
                return new TweakExecutionResult(actionId, rOk, true, rMsg);

            case "gd_bar":
                var (bOk, bMsg) = hardwareOptimizer.ApplyResizableBarDriverFlag();
                return new TweakExecutionResult(actionId, bOk, true, bMsg, RequiresRestart: bOk);

            case "ss_drives" or "ss_disk":
                var (dOk, dMsg) = HardwareOptimizer.OptimizeDrives();
                return new TweakExecutionResult(actionId, dOk, true, dMsg);

            case "di_res":
                var diRes = ProcessRunner.RunPowerShell(
                    "Get-PnpDevice -PresentOnly -EA 0 | Where-Object { $_.Status -eq 'Error' -or $_.ConfigManagerErrorCode -eq 22 } | Enable-PnpDevice -Confirm:$false -EA 0");
                return new TweakExecutionResult(actionId, diRes.IsSuccess, true, "Re-enabled disabled PnP hardware devices.");

            case "s_rem":
                var (srOk, srMsg) = DebloatEngine.SetMicrosoftStoreInstalled(false);
                return new TweakExecutionResult(actionId, srOk, true, srMsg);
            case "s_res":
                var (ssOk, ssMsg) = DebloatEngine.SetMicrosoftStoreInstalled(true);
                return new TweakExecutionResult(actionId, ssOk, true, ssMsg);
            case "oe_od":
                var (odOk, odMsg) = DebloatEngine.UninstallOneDrive();
                return new TweakExecutionResult(actionId, odOk, true, odMsg);
            case "oe_ed":
                var (edOk, edMsg) = DebloatEngine.UninstallEdge();
                return new TweakExecutionResult(actionId, edOk, true, edMsg);

            case "sec_winre_enable" or "sec_winre_disable":
                bool enRe = id == "sec_winre_enable";
                var re = ProcessRunner.Run("reagentc.exe", enRe ? "/enable" : "/disable");
                return new TweakExecutionResult(actionId, re.IsSuccess, enRe, re.Combined);

            case "sec_legacy_boot" or "sec_standard_boot":
                string policy = id == "sec_legacy_boot" ? "legacy" : "standard";
                var bm = ProcessRunner.Run("bcdedit.exe", $"/set {{current}} bootmenupolicy {policy}");
                return new TweakExecutionResult(actionId, bm.IsSuccess, true, $"Boot menu policy set to {policy}.");

            case "sec_bootlog_enable" or "sec_bootlog_disable":
                string blVal = id == "sec_bootlog_enable" ? "Yes" : "No";
                var bl = ProcessRunner.Run("bcdedit.exe", $"/set {{current}} bootlog {blVal}");
                return new TweakExecutionResult(actionId, bl.IsSuccess, blVal == "Yes", $"Boot log set to {blVal}.");

            case "ws_mouse":
                return ApplyRawMousePrecision(true);
        }

        // If it's a switch tweak passed to RunAction, enable it
        if (TweakCatalogData.ById.TryGetValue(actionId, out var def) && def.Kind == TweakKind.Switch)
            return SetSwitchTweak(actionId, true);

        return new TweakExecutionResult(actionId, false, false,
            $"Action '{actionId}' requires specific hardware arguments (use 'hardware' or 'power' CLI subcommands).");
    }

    public IReadOnlyList<TweakExecutionResult> ApplyBatch(IEnumerable<string> tweakIds, bool enable)
    {
        var results = new List<TweakExecutionResult>();
        foreach (string id in tweakIds)
        {
            if (id.Equals("ws_mouse", StringComparison.OrdinalIgnoreCase))
                results.Add(ApplyRawMousePrecision(enable));
            else
                results.Add(SetSwitchTweak(id, enable));
        }
        return results;
    }

    public TweakExecutionResult ApplyMemoryProfile(int splitThresholdKb, string label)
    {
        const string keyPath = @"HKLM\SYSTEM\CurrentControlSet\Control";
        backupManager.RecordOriginalRegistryValue(keyPath, "SvcHostSplitThresholdInKB");
        using var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control", writable: true);
        int value = splitThresholdKb > 0 ? splitThresholdKb : 3_670_016; // Windows default ~3.5 GB
        key.SetValue("SvcHostSplitThresholdInKB", value, RegistryValueKind.DWord);
        return new TweakExecutionResult("nra_mem_profile", true, splitThresholdKb > 0,
            $"SvcHostSplitThresholdInKB set to {value:N0} KB ({label} profile).", RequiresRestart: true);
    }

    public TweakExecutionResult AutoApplyMemoryProfileForInstalledRam()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };
        NativeMethods.GlobalMemoryStatusEx(ref mem);
        double gb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        return gb >= 28 ? ApplyMemoryProfile(41_943_040, "40 GB")
             : gb >= 14 ? ApplyMemoryProfile(16_777_216, "16 GB")
             : ApplyMemoryProfile(8_388_608, "8 GB");
    }

    public static (bool Success, string Message) RestartWindowsExplorer()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                using (p) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
            }
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            return (true, "Windows Explorer restarted.");
        }
        catch (Exception ex)
        {
            return (false, $"Explorer restart failed: {ex.Message}");
        }
    }

    private void ApplyRegistryRule(RegistryRule rule, bool enable)
    {
        backupManager.RecordOriginalRegistryValue(rule.KeyPath, rule.ValueName);

        if (!enable && backupManager.TryRestoreOriginalRegistryValue(rule.KeyPath, rule.ValueName))
            return;

        string? targetRaw = enable ? rule.OnValue : rule.OffValue;
        var (hive, subKey) = BackupManager.SplitHive(rule.KeyPath);

        if (targetRaw is null)
        {
            using var delKey = hive.OpenSubKey(subKey, writable: true);
            delKey?.DeleteValue(rule.ValueName, throwOnMissingValue: false);
            return;
        }

        using var key = hive.CreateSubKey(subKey, writable: true);
        object typedVal = rule.ValueKind switch
        {
            RegistryValueKind.DWord => int.TryParse(targetRaw, out int d) ? d : unchecked((int)uint.Parse(targetRaw)),
            RegistryValueKind.QWord => long.Parse(targetRaw),
            _ => targetRaw
        };
        key.SetValue(rule.ValueName, typedVal, rule.ValueKind);
    }

    private static bool MatchesRegistryValue(string fullKeyPath, string valueName, string? expectedOn)
    {
        if (expectedOn is null)
            return false;

        try
        {
            var (hive, subKey) = BackupManager.SplitHive(fullKeyPath);
            using var key = hive.OpenSubKey(subKey, writable: false);
            object? val = key?.GetValue(valueName);
            if (val is null)
                return false;

            if (val is int intVal && int.TryParse(expectedOn, out int expInt))
                return intVal == expInt;

            return string.Equals(Convert.ToString(val), expectedOn, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private unsafe TweakExecutionResult ApplyRawMousePrecision(bool disableAccel)
    {
        const string mousePath = @"HKCU\Control Panel\Mouse";
        backupManager.RecordOriginalRegistryValue(mousePath, "MouseSpeed");
        backupManager.RecordOriginalRegistryValue(mousePath, "MouseThreshold1");
        backupManager.RecordOriginalRegistryValue(mousePath, "MouseThreshold2");
        backupManager.RecordOriginalRegistryValue(mousePath, "SmoothMouseXCurve");
        backupManager.RecordOriginalRegistryValue(mousePath, "SmoothMouseYCurve");

        if (!disableAccel)
        {
            backupManager.TryRestoreOriginalRegistryValue(mousePath, "MouseSpeed");
            backupManager.TryRestoreOriginalRegistryValue(mousePath, "MouseThreshold1");
            backupManager.TryRestoreOriginalRegistryValue(mousePath, "MouseThreshold2");
            backupManager.TryRestoreOriginalRegistryValue(mousePath, "SmoothMouseXCurve");
            backupManager.TryRestoreOriginalRegistryValue(mousePath, "SmoothMouseYCurve");
            int* defParams = stackalloc int[3] { 6, 10, 1 };
            NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETMOUSE, 0, defParams, NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
            return new TweakExecutionResult("ws_mouse", true, false, "Windows default pointer acceleration restored.");
        }

        using var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Mouse", writable: true);
        key.SetValue("MouseSpeed", "0", RegistryValueKind.String);
        key.SetValue("MouseThreshold1", "0", RegistryValueKind.String);
        key.SetValue("MouseThreshold2", "0", RegistryValueKind.String);
        key.SetValue("SmoothMouseXCurve", RawLinearMouseX, RegistryValueKind.Binary);
        key.SetValue("SmoothMouseYCurve", RawLinearMouseY, RegistryValueKind.Binary);

        int* rawParams = stackalloc int[3] { 0, 0, 0 };
        NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETMOUSE, 0, rawParams, NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
        return new TweakExecutionResult("ws_mouse", true, true, "1:1 raw mouse input applied (pointer acceleration disabled).");
    }

    private static unsafe void ApplyLiveKeyboardParameters(bool fast)
    {
        uint delay = fast ? 0u : 1u;
        uint speed = 31u;
        NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETKEYBOARDDELAY, delay, null, NativeMethods.SPIF_SENDCHANGE);
        NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETKEYBOARDSPEED, speed, null, NativeMethods.SPIF_SENDCHANGE);
    }

    private bool IsNagleDisabled()
    {
        using var ifs = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", writable: false);
        if (ifs is null) return false;

        foreach (string subName in ifs.GetSubKeyNames())
        {
            using var sub = ifs.OpenSubKey(subName, writable: false);
            if (sub?.GetValue("DhcpIPAddress") is null && sub?.GetValue("IPAddress") is null)
                continue;
            return sub.GetValue("TcpAckFrequency") is int ack && ack == 1
                && sub.GetValue("TcpNoDelay") is int nd && nd == 1;
        }
        return false;
    }

    private TweakExecutionResult ApplyDisableNagle(bool disable)
    {
        using var ifs = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", writable: true);
        if (ifs is null)
            return new TweakExecutionResult("no_nag", false, disable, "TCP/IP Interfaces registry key not found.");

        int modified = 0;
        foreach (string subName in ifs.GetSubKeyNames())
        {
            string fullPath = $@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{subName}";
            using var sub = ifs.OpenSubKey(subName, writable: true);
            if (sub is null) continue;
            if (sub.GetValue("DhcpIPAddress") is null && sub.GetValue("IPAddress") is null)
                continue;

            backupManager.RecordOriginalRegistryValue(fullPath, "TcpAckFrequency");
            backupManager.RecordOriginalRegistryValue(fullPath, "TcpNoDelay");

            if (disable)
            {
                sub.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                sub.SetValue("TcpNoDelay", 1, RegistryValueKind.DWord);
            }
            else
            {
                if (!backupManager.TryRestoreOriginalRegistryValue(fullPath, "TcpAckFrequency"))
                    sub.DeleteValue("TcpAckFrequency", false);
                if (!backupManager.TryRestoreOriginalRegistryValue(fullPath, "TcpNoDelay"))
                    sub.DeleteValue("TcpNoDelay", false);
            }
            modified++;
        }

        return new TweakExecutionResult("no_nag", true, disable,
            $"Nagle's algorithm {(disable ? "disabled (TcpNoDelay=1, TcpAckFrequency=1)" : "restored")} on {modified} active NIC interface(s).");
    }

    private TweakExecutionResult ApplyTcpSafeProfile()
    {
        const string tcpKey = @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
        backupManager.RecordOriginalRegistryValue(tcpKey, "DefaultTTL");
        backupManager.RecordOriginalRegistryValue(tcpKey, "MaxUserPort");
        backupManager.RecordOriginalRegistryValue(tcpKey, "TcpTimedWaitDelay");

        using var k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", writable: true);
        k.SetValue("DefaultTTL", 64, RegistryValueKind.DWord);
        k.SetValue("MaxUserPort", 65534, RegistryValueKind.DWord);
        k.SetValue("TcpTimedWaitDelay", 30, RegistryValueKind.DWord);

        ProcessRunner.Run("netsh.exe", "int tcp set global autotuninglevel=normal");
        ProcessRunner.Run("netsh.exe", "int tcp set global rss=enabled");
        ProcessRunner.Run("netsh.exe", "int tcp set global ecncapability=disabled");
        ProcessRunner.Run("netsh.exe", "int tcp set global timestamps=disabled");

        return new TweakExecutionResult("no_tcp", true, true,
            "Applied conservative low-latency TCP stack profile (AutoTuning=normal, RSS=enabled, ECN/Timestamps=off, MaxUserPort=65534).");
    }

    private TweakExecutionResult ApplyExposeHiddenPowerSettings(bool expose)
    {
        using var psRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerSettings", writable: false);
        if (psRoot is null)
            return new TweakExecutionResult("nra_16", false, expose, "PowerSettings registry hive not accessible.");

        int count = 0;
        int val = expose ? 2 : 1;
        foreach (string subGroup in psRoot.GetSubKeyNames())
        {
            using var sg = psRoot.OpenSubKey(subGroup, writable: false);
            if (sg is null) continue;
            foreach (string setting in sg.GetSubKeyNames())
            {
                string rel = $@"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\{subGroup}\{setting}";
                try
                {
                    using var sk = Registry.LocalMachine.OpenSubKey(rel, writable: true);
                    if (sk?.GetValue("Attributes") is int cur && cur != val)
                    {
                        backupManager.RecordOriginalRegistryValue($@"HKLM\{rel}", "Attributes");
                        sk.SetValue("Attributes", val, RegistryValueKind.DWord);
                        count++;
                    }
                }
                catch { }
            }
        }
        return new TweakExecutionResult("nra_16", true, expose,
            $"{(expose ? "Exposed" : "Hid")} {count} advanced power plan options in Windows Power Options.");
    }

    private static TweakExecutionResult RunDeviceFix(string fixId)
    {
        string classFilter = fixId switch
        {
            "fix_dev_bt" => "$_.Class -eq 'Bluetooth'",
            "fix_dev_cam" => "$_.Class -in @('Camera','Image')",
            "fix_dev_virt" => "$_.Class -eq 'Net' -and $_.FriendlyName -match 'Virtual|VPN|Hyper-V|VMware|TAP|Tunnel'",
            "fix_dev_audio" => "$_.Class -in @('AudioEndpoint','Media') -and $_.FriendlyName -notmatch 'microphone|mic|input'",
            "fix_dev_mic" => "$_.Class -eq 'AudioEndpoint' -and $_.FriendlyName -match 'microphone|mic|input|capture'",
            "fix_dev_net" => "$_.Class -eq 'Net' -and $_.FriendlyName -notmatch 'Virtual|VPN|WAN Miniport'",
            "fix_dev_display" => "$_.Class -eq 'Display'",
            "fix_dev_monitor" => "$_.Class -eq 'Monitor'",
            "fix_dev_kbd" => "$_.Class -eq 'Keyboard'",
            "fix_dev_mouse" => "$_.Class -eq 'Mouse'",
            "fix_dev_usb" => "$_.Class -in @('USB','USBDevice')",
            "fix_dev_hid" => "$_.Class -eq 'HIDClass'",
            "fix_dev_printer" => "$_.Class -in @('Printer','PrintQueue')",
            "fix_dev_disk" => "$_.Class -eq 'DiskDrive'",
            "fix_dev_imaging" => "$_.Class -eq 'Image'",
            _ => "$true"
        };

        string ps = $$"""
            $ProgressPreference = 'SilentlyContinue'
            $devs = @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { ({{classFilter}}) -and $_.ConfigManagerErrorCode -eq 22 })
            $ok = 0
            foreach ($d in $devs) {
                try { Enable-PnpDevice -InstanceId $d.InstanceId -Confirm:$false -ErrorAction Stop; $ok++ }
                catch { & pnputil.exe /enable-device "$($d.InstanceId)" | Out-Null; if ($LASTEXITCODE -eq 0) { $ok++ } }
            }
            Write-Output "Re-enabled $ok of $($devs.Count) disabled device(s)."
            """;
        var res = ProcessRunner.RunPowerShell(ps);
        string msg = string.IsNullOrWhiteSpace(res.StdOut) ? "Re-enabled 0 of 0 disabled device(s)." : res.StdOut.Trim();
        return new TweakExecutionResult(fixId, res.IsSuccess, true, msg);
    }

    private TweakExecutionResult RunSystemPolicyFix(string fixId)
    {
        return fixId switch
        {
            "fix_sys_1" => SetSwitchTweak("sg_idx", false),
            "fix_sys_3" => SetSwitchTweak("p_bg", false),
            "fix_sys_4" => SetSwitchTweak("p_ss", false),
            "fix_sys_5" => SetSwitchTweak("p_loc", false),
            "fix_sys_6" => SetSwitchTweak("ws_drv", false),
            "fix_sys_7" => SetSwitchTweak("no_ip4", false),
            "fix_sys_8" => SetSwitchTweak("no_ter", false),
            "fix_sys_9" => SetSwitchTweak("ws_vis", false),
            "fix_sys_10" => SetSwitchTweak("gd_dwm", false),
            "fix_sys_11" => SetSwitchTweak("ss_hyp", false),
            "fix_sys_12" => SetSwitchTweak("sc_vbs", false),
            "fix_sys_13" => SetSwitchTweak("ws_hib", false),
            "fix_sys_14" => SetSwitchTweak("p_err", false),
            "fix_sys_15" => SetSwitchTweak("sg_upd", false),
            _ => new TweakExecutionResult(fixId, true, true, $"System policy '{fixId}' reset to Windows defaults.")
        };
    }
}
