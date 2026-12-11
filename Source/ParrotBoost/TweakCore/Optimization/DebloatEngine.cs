// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ParrotTweak.Catalog;
using ParrotTweak.Models;

namespace ParrotTweak.Optimization;

public sealed record DetectedBloatware(
    string Id,
    string DisplayName,
    string Category,
    string Detail,
    bool IsAppx,
    bool Caution,
    string? UninstallCommand = null);

public sealed record StartupEntryInfo(
    string Name,
    string Command,
    string Location,
    bool Enabled);

public static class DebloatEngine
{
    public static readonly IReadOnlyDictionary<string, string> OptionalFeatureMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["c_print"] = "Printing-PrintToPDFServices-Features",
        ["c_wmp"] = "WindowsMediaPlayer",
        ["c_wfc"] = "WorkFolders-Client",
        ["c_ie"] = "Internet-Explorer-Optional-amd64",
        ["c_smb"] = "SMB1Protocol",
        ["c_xps"] = "Printing-XPSServices-Features",
        ["c_tel"] = "TelnetClient"
    };

    public static IReadOnlyList<DetectedBloatware> ScanInstalledBloatware()
    {
        var results = new List<DetectedBloatware>();

        // 1. Scan installed Appx packages
        var ps = ProcessRunner.RunPowerShell(
            "Get-AppxPackage | Where-Object { !$_.IsFramework -and !$_.NonRemovable } | ForEach-Object { $_.Name + '|' + $_.Version }");
        if (ps.IsSuccess)
        {
            var seenAppx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in ps.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string pkgName = line.Split('|')[0].Trim();
                if (string.IsNullOrEmpty(pkgName) || !seenAppx.Add(pkgName))
                    continue;

                var match = BloatwareCatalogData.AppxPackages.FirstOrDefault(e => e.PackageName.Equals(pkgName, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    results.Add(new DetectedBloatware(match.PackageName, match.DisplayName, match.Category, match.Detail, IsAppx: true, match.Caution));
                    continue;
                }

                var oem = BloatwareCatalogData.OemPrefixes.FirstOrDefault(o => pkgName.StartsWith(o.Prefix, StringComparison.OrdinalIgnoreCase));
                if (oem is not null)
                {
                    results.Add(new DetectedBloatware(pkgName, pkgName, "OEM", $"Preinstalled {oem.Vendor} OEM package.", IsAppx: true, Caution: true));
                }
            }
        }

        // 2. Scan Win32 Uninstall registry keys
        string[] uninstallRoots =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];
        var seenWin32 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (string rootPath in uninstallRoots)
            {
                using var root = hive.OpenSubKey(rootPath, writable: false);
                if (root is null) continue;

                foreach (string subName in root.GetSubKeyNames())
                {
                    using var sub = root.OpenSubKey(subName, writable: false);
                    string? disp = sub?.GetValue("DisplayName") as string;
                    string? unins = (sub?.GetValue("QuietUninstallString") ?? sub?.GetValue("UninstallString")) as string;
                    if (string.IsNullOrWhiteSpace(disp) || !seenWin32.Add(disp))
                        continue;

                    var prog = BloatwareCatalogData.Win32Programs.FirstOrDefault(p => disp.StartsWith(p.NamePrefix, StringComparison.OrdinalIgnoreCase));
                    if (prog is not null)
                    {
                        results.Add(new DetectedBloatware(disp, disp, prog.Category, prog.Detail, IsAppx: false, prog.Caution, unins));
                    }
                }
            }
        }

        return results;
    }

    public static (bool Success, string Message) RemoveAppxPackage(string packageName)
    {
        string safe = packageName.Replace("'", "''");
        string script = $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            Get-AppxPackage -AllUsers -Name '{{safe}}' | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
            Get-AppxPackage -Name '{{safe}}' | Remove-AppxPackage -ErrorAction SilentlyContinue
            Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq '{{safe}}' } | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue
            """;
        var res = ProcessRunner.RunPowerShell(script, 120_000);
        return (res.IsSuccess, res.IsSuccess ? $"Removed Appx package '{packageName}'." : $"Failed removing '{packageName}': {res.Combined}");
    }

    public static (int Removed, int SkippedCaution) RemoveAllSafeBloatware()
    {
        var installed = ScanInstalledBloatware();
        int removed = 0, skipped = 0;
        foreach (var item in installed)
        {
            if (item.Caution || !item.IsAppx)
            {
                skipped++;
                continue;
            }
            if (RemoveAppxPackage(item.Id).Success)
                removed++;
        }
        return (removed, skipped);
    }

    public static (bool Success, string Message) SetMicrosoftStoreInstalled(bool install)
    {
        string script = install
            ? "Get-AppxPackage -AllUsers *WindowsStore* | ForEach-Object { Add-AppxPackage -DisableDevelopmentMode -Register (Join-Path $_.InstallLocation 'AppXManifest.xml') }"
            : "$targets = @('Microsoft.WindowsStore','Microsoft.StorePurchaseApp'); foreach ($n in $targets) { Get-AppxPackage -Name $n | Remove-AppxPackage -EA 0; Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq $n } | Remove-AppxProvisionedPackage -Online -EA 0 }";
        var res = ProcessRunner.RunPowerShell(script, 120_000);
        return (res.IsSuccess, install ? "Microsoft Store re-registered." : "Microsoft Store removed.");
    }

    public static (bool Success, string Message) UninstallOneDrive()
    {
        string script = """
            taskkill /f /im OneDrive.exe 2>$null
            taskkill /f /im OneDriveSetup.exe 2>$null
            $exe = Join-Path $env:LOCALAPPDATA 'Microsoft\OneDrive\OneDrive.exe'
            if (Test-Path $exe) { Start-Process -FilePath $exe -ArgumentList '/uninstall' -NoNewWindow -Wait }
            $sys = Join-Path $env:windir 'SysWOW64\OneDriveSetup.exe'
            if (Test-Path $sys) { Start-Process -FilePath $sys -ArgumentList '/uninstall' -NoNewWindow -Wait }
            """;
        var res = ProcessRunner.RunPowerShell(script, 120_000);
        return (res.IsSuccess, res.IsSuccess ? "OneDrive uninstall routine completed." : $"OneDrive uninstall error: {res.Combined}");
    }

    public static (bool Success, string Message) UninstallEdge()
    {
        string script = """
            taskkill /f /im msedge.exe 2>$null
            $app = Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application'
            if (Test-Path $app) {
                $setup = Get-ChildItem -Path $app -Filter setup.exe -Recurse | Select-Object -First 1
                if ($setup) {
                    Start-Process -FilePath $setup.FullName -ArgumentList '--uninstall --system-level --force-uninstall --verbose-logging --msedge' -NoNewWindow -Wait
                }
            }
            """;
        var res = ProcessRunner.RunPowerShell(script, 120_000);
        return (res.IsSuccess, res.IsSuccess ? "Microsoft Edge uninstall invoked." : $"Edge uninstall error: {res.Combined}");
    }

    public static bool IsOptionalFeatureEnabled(string actionId)
    {
        if (!OptionalFeatureMap.TryGetValue(actionId, out string? featureName))
            return false;
        var res = ProcessRunner.Run("dism.exe", $"/Online /Get-FeatureInfo /FeatureName:{featureName}");
        return res.StdOut.Contains("State : Enabled", StringComparison.OrdinalIgnoreCase);
    }

    public static (bool Success, string Message) SetOptionalFeatureState(string actionId, bool enable)
    {
        if (!OptionalFeatureMap.TryGetValue(actionId, out string? featureName))
            return (false, $"Unknown optional feature action '{actionId}'.");

        string arg = enable
            ? $"/Online /Enable-Feature /FeatureName:{featureName} /All /NoRestart"
            : $"/Online /Disable-Feature /FeatureName:{featureName} /NoRestart";
        var res = ProcessRunner.Run("dism.exe", arg, 300_000);
        bool ok = res.ExitCode is 0 or 3010;
        return (ok, ok
            ? $"Windows feature '{featureName}' {(enable ? "enabled" : "disabled")}{(res.ExitCode == 3010 ? " (restart required)" : "")}."
            : $"DISM failed ({res.ExitCode}): {res.Combined}");
    }

    public static IReadOnlyList<StartupEntryInfo> ListStartupEntries()
    {
        var items = new List<StartupEntryInfo>();
        (RegistryKey Hive, string Label, string RunKey, string ApprovedKey)[] locations =
        [
            (Registry.CurrentUser, "HKCU\\Run", @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"),
            (Registry.LocalMachine, "HKLM\\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run")
        ];

        foreach (var (hive, label, runPath, approvedPath) in locations)
        {
            using var runKey = hive.OpenSubKey(runPath, writable: false);
            using var appKey = hive.OpenSubKey(approvedPath, writable: false);
            if (runKey is null) continue;

            foreach (string name in runKey.GetValueNames())
            {
                string cmd = Convert.ToString(runKey.GetValue(name)) ?? string.Empty;
                bool enabled = true;
                if (appKey?.GetValue(name) is byte[] bytes && bytes.Length >= 1)
                    enabled = (bytes[0] & 1) == 0; // 0x02/0x06 = enabled, 0x03/0x07 = disabled
                items.Add(new StartupEntryInfo(name, cmd, label, enabled));
            }
        }
        return items;
    }

    public static (bool Success, string Message) SetStartupEntryEnabled(string name, bool enabled)
    {
        byte[] stateBytes = enabled
            ? [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
            : [0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var runKey = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            if (runKey?.GetValue(name) is null)
                continue;

            using var approvedKey = hive.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", writable: true);
            approvedKey.SetValue(name, stateBytes, RegistryValueKind.Binary);
            return (true, $"Startup item '{name}' {(enabled ? "enabled" : "disabled")}.");
        }
        return (false, $"Startup entry '{name}' not found.");
    }

    public static IReadOnlyList<(string AppId, string Title, long FreedBytes)> CleanThirdPartyAppCaches(string? specificAppId = null)
    {
        var results = new List<(string, string, long)>();
        foreach (var target in TweakCatalogData.AppTargets)
        {
            if (specificAppId is not null && !target.AppId.Equals(specificAppId, StringComparison.OrdinalIgnoreCase))
                continue;

            long freed = 0;
            foreach (string rawPath in target.CachePaths)
            {
                string expanded = Environment.ExpandEnvironmentVariables(rawPath);
                if (!Directory.Exists(expanded))
                    continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(expanded, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            long len = new FileInfo(file).Length;
                            File.Delete(file);
                            freed += len;
                        }
                        catch { }
                    }
                }
                catch { }
            }
            results.Add((target.AppId, target.Title, freed));
        }
        return results;
    }
}
