// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using ParrotTweak.Catalog;
using ParrotTweak.Models;

namespace ParrotTweak.Optimization;

public sealed partial class PowerPlanOptimizer(BackupManager backupManager)
{
    private const string UltimateTemplateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private const string HighPerfTemplateGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    [GeneratedRegex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})")]
    private static partial Regex GuidRegex();

    public IReadOnlyList<(string Guid, string Name, bool IsActive)> ListInstalledPlans()
    {
        var res = ProcessRunner.Run("powercfg.exe", "/list");
        if (!res.IsSuccess)
            return [];

        var list = new List<(string Guid, string Name, bool IsActive)>();
        foreach (string line in res.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = GuidRegex().Match(line);
            if (!m.Success)
                continue;
            string guid = m.Groups[1].Value.ToLowerInvariant();
            bool active = line.EndsWith('*');
            int openParen = line.IndexOf('(');
            int closeParen = line.LastIndexOf(')');
            string name = openParen >= 0 && closeParen > openParen
                ? line[(openParen + 1)..closeParen].Trim()
                : guid;
            list.Add((guid, name, active));
        }
        return list;
    }

    public string? GetActivePlanGuid()
    {
        var res = ProcessRunner.Run("powercfg.exe", "/getactivescheme");
        var m = GuidRegex().Match(res.StdOut);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    public (bool Success, string Message) ActivateUltimatePerformance()
    {
        RecordCurrentIfNeeded();
        var existing = ListInstalledPlans()
            .FirstOrDefault(p => p.Guid.Equals(UltimateTemplateGuid, StringComparison.OrdinalIgnoreCase)
                              || p.Name.Contains("Ultimate Performance", StringComparison.OrdinalIgnoreCase));

        string targetGuid = existing.Guid;
        if (string.IsNullOrEmpty(targetGuid))
        {
            var dup = ProcessRunner.Run("powercfg.exe", $"-duplicatescheme {UltimateTemplateGuid}");
            var m = GuidRegex().Match(dup.StdOut);
            targetGuid = m.Success ? m.Groups[1].Value : UltimateTemplateGuid;
        }

        var act = ProcessRunner.Run("powercfg.exe", $"/setactive {targetGuid}");
        return act.IsSuccess
            ? (true, $"Activated Ultimate Performance power plan ({targetGuid}).")
            : (false, $"Failed to activate Ultimate Performance: {act.Combined}");
    }

    public (bool Success, string Message) ApplyProfile(string profileId, string idleMode = "Default")
    {
        var profile = PowerProfilesData.Profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
            return (false, $"Unknown power profile '{profileId}'. Available: {string.Join(", ", PowerProfilesData.Profiles.Select(p => p.Id))}");

        RecordCurrentIfNeeded();

        // Collect inherited settings first if profile extends another (e.g. ryzen/desktop -> pro)
        var settings = new List<PowerSettingEntry>();
        if (!string.IsNullOrEmpty(profile.Extends))
        {
            var baseProfile = PowerProfilesData.Profiles.FirstOrDefault(p => p.Id.Equals(profile.Extends, StringComparison.OrdinalIgnoreCase));
            if (baseProfile is not null)
                settings.AddRange(baseProfile.Settings);
        }
        settings.AddRange(profile.Settings);

        if (profile.IdleModes.TryGetValue(idleMode, out var idleSettings))
            settings.AddRange(idleSettings);

        string targetScheme = "scheme_current";
        if (!profile.IsPreset)
        {
            // Create or reuse dedicated ParrotTweak plan
            var existing = ListInstalledPlans().FirstOrDefault(p => p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(existing.Guid))
            {
                targetScheme = existing.Guid;
            }
            else
            {
                var dup = ProcessRunner.Run("powercfg.exe", $"-duplicatescheme {HighPerfTemplateGuid}");
                var m = GuidRegex().Match(dup.StdOut);
                if (m.Success)
                {
                    targetScheme = m.Groups[1].Value;
                    ProcessRunner.Run("powercfg.exe", $"/changename {targetScheme} \"{profile.Name}\" \"{profile.Description}\"");
                }
            }
        }

        int applied = 0;
        foreach (var st in settings)
        {
            if (!PowerProfilesData.Subgroups.TryGetValue(st.SubgroupKey, out string? subGuid))
                continue;

            if (st.AcValue.HasValue)
            {
                if (ProcessRunner.Run("powercfg.exe", $"/setacvalueindex {targetScheme} {subGuid} {st.SettingGuid} {st.AcValue.Value}").IsSuccess)
                    applied++;
            }
            if (st.DcValue.HasValue)
            {
                if (ProcessRunner.Run("powercfg.exe", $"/setdcvalueindex {targetScheme} {subGuid} {st.SettingGuid} {st.DcValue.Value}").IsSuccess)
                    applied++;
            }
        }

        var activate = ProcessRunner.Run("powercfg.exe", $"/setactive {targetScheme}");
        return activate.IsSuccess
            ? (true, $"Applied power profile '{profile.Name}' ({applied} rail values written).")
            : (false, $"Power settings written ({applied}), but activation failed: {activate.Combined}");
    }

    public (bool Success, string Message) SetCoreParking(bool unparkAll)
    {
        RecordCurrentIfNeeded();
        string sub = PowerProfilesData.Subgroups["processor"];
        int val = unparkAll ? 100 : 5;
        string[] guids =
        [
            "0cc5b647-c1df-4637-891a-dec35c318583",
            "ea062031-0e34-4ff1-9b6d-eb1059334028",
            "0cc5b647-c1df-4637-891a-dec35c318584",
            "ea062031-0e34-4ff1-9b6d-eb1059334029"
        ];
        foreach (string g in guids)
            ProcessRunner.Run("powercfg.exe", $"/setacvalueindex scheme_current {sub} {g} {val}");

        var act = ProcessRunner.Run("powercfg.exe", "/setactive scheme_current");
        return (act.IsSuccess, unparkAll ? "All CPU cores unparked (100% min/max)." : "CPU core parking restored.");
    }

    public (bool Success, string Message) ConfigureUsbSelectiveSuspend(bool enabledAc, bool enabledDc)
    {
        RecordCurrentIfNeeded();
        string sub = PowerProfilesData.Subgroups["usb"];
        const string setting = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
        const string usb3Link = "d4e98f31-5ffe-4ce1-be31-1b38b384c009";
        ProcessRunner.Run("powercfg.exe", $"/setacvalueindex scheme_current {sub} {setting} {(enabledAc ? 1 : 0)}");
        ProcessRunner.Run("powercfg.exe", $"/setdcvalueindex scheme_current {sub} {setting} {(enabledDc ? 1 : 0)}");
        ProcessRunner.Run("powercfg.exe", $"/setacvalueindex scheme_current {sub} {usb3Link} {(enabledAc ? 1 : 0)}");
        ProcessRunner.Run("powercfg.exe", $"/setdcvalueindex scheme_current {sub} {usb3Link} {(enabledDc ? 1 : 0)}");
        var act = ProcessRunner.Run("powercfg.exe", "/setactive scheme_current");
        return (act.IsSuccess, $"USB Selective Suspend set to AC={(enabledAc ? "Enabled" : "Disabled")}, DC={(enabledDc ? "Enabled" : "Disabled")}.");
    }

    public (bool Success, string Message) ConfigurePcieAspm(int acLevel, int dcLevel)
    {
        RecordCurrentIfNeeded();
        int ac = Math.Clamp(acLevel, 0, 2);
        int dc = Math.Clamp(dcLevel, 0, 2);
        string sub = PowerProfilesData.Subgroups["pciexpress"];
        const string setting = "ee12f906-d277-404b-b6da-e5fa1a576df5";
        ProcessRunner.Run("powercfg.exe", $"/setacvalueindex scheme_current {sub} {setting} {ac}");
        ProcessRunner.Run("powercfg.exe", $"/setdcvalueindex scheme_current {sub} {setting} {dc}");
        var act = ProcessRunner.Run("powercfg.exe", "/setactive scheme_current");
        string[] names = ["Off", "Moderate", "Maximum"];
        return (act.IsSuccess, $"PCIe Link State Power Management set to AC={names[ac]}, DC={names[dc]}.");
    }

    public (bool Success, string Message) RestoreDefaultSchemes()
    {
        var res = ProcessRunner.Run("powercfg.exe", "-restoredefaultschemes");
        return (res.IsSuccess, res.IsSuccess ? "Default Windows power plans restored." : $"Restore failed: {res.Combined}");
    }

    private void RecordCurrentIfNeeded()
    {
        string? cur = GetActivePlanGuid();
        if (!string.IsNullOrEmpty(cur))
            backupManager.RecordPreviousPowerPlan(cur);
    }
}
