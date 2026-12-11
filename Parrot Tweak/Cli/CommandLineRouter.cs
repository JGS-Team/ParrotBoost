using System.Globalization;
using ParrotTweak.Benchmark;
using ParrotTweak.Catalog;
using ParrotTweak.Models;
using ParrotTweak.Optimization;

namespace ParrotTweak.Cli;

public sealed class CommandLineRouter
{
    private readonly BackupManager _backup;
    private readonly ServiceOptimizer _services;
    private readonly PowerPlanOptimizer _power;
    private readonly HardwareOptimizer _hardware;
    private readonly TweakEngine _tweaks;
    private readonly GameModeEngine _gameMode;
    private readonly BenchmarkSuite _benchmark;

    public CommandLineRouter()
    {
        _backup = new BackupManager();
        _services = new ServiceOptimizer(_backup);
        _power = new PowerPlanOptimizer(_backup);
        _hardware = new HardwareOptimizer(_backup);
        _tweaks = new TweakEngine(_backup, _services, _power, _hardware);
        _gameMode = new GameModeEngine(_power, _hardware);
        _benchmark = new BenchmarkSuite();
    }

    public async Task<int> ExecuteAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0)
            return await RunInteractiveConsoleAsync(ct);

        string cmd = args[0].ToLowerInvariant();
        string[] rest = args[1..];

        return cmd switch
        {
            "status" => HandleStatus(),
            "tweaks" or "tweak" => HandleTweaks(rest),
            "preset" or "presets" => HandlePresets(rest),
            "cleanup" or "clean" => HandleCleanup(rest),
            "power" => HandlePower(rest),
            "debloat" => HandleDebloat(rest),
            "hardware" or "hw" => HandleHardware(rest),
            "fix" or "repair" => HandleFix(rest),
            "processes" or "proc" => HandleProcesses(rest),
            "gamemode" => await HandleGameModeAsync(rest, ct),
            "backup" => HandleBackup(rest),
            "benchmark" or "bench" => HandleBenchmark(rest),
            "help" or "--help" or "-h" => PrintHelp(),
            _ => UnknownCommand(cmd)
        };
    }

    private int HandleStatus()
    {
        var hw = BenchmarkSuite.DetectHardwareSummary();
        var timer = _hardware.QueryTimerAndMeasureSleep(20);
        var activePlan = _power.ListInstalledPlans().FirstOrDefault(p => p.IsActive);
        int switchesTotal = TweakCatalogData.All.Count(t => t.Kind == TweakKind.Switch);
        int switchesApplied = TweakCatalogData.All.Count(t => t.Kind == TweakKind.Switch && _tweaks.GetTweakState(t.Id));

        ConsoleOutput.Header("Parrot Tweak Local Optimizer & Benchmark (.NET 11 / C# 15)");
        Console.WriteLine($"  Administrator : {(ProcessRunner.IsAdministrator() ? "YES (Full system access)" : "NO (Run elevated to modify HKLM/Services/BCD)")}");
        Console.WriteLine($"  CPU           : {hw.Cpu} ({hw.LogicalProcessors} logical threads)");
        Console.WriteLine($"  GPU           : {hw.Gpu}");
        Console.WriteLine($"  Memory        : {hw.RamGb:F1} GB RAM");
        Console.WriteLine($"  System Drive  : {hw.SystemDrive}");
        Console.WriteLine($"  OS            : {hw.OsDescription}");
        Console.WriteLine($"  Power Plan    : {(string.IsNullOrEmpty(activePlan.Name) ? "Unknown" : $"{activePlan.Name} ({activePlan.Guid})")}");
        Console.WriteLine($"  OS Timer Step : {timer.CurrentMs:F3} ms (finest: {timer.FinestMs:F3} ms, Sleep(1) avg: {timer.MeasuredSleep1AvgMs:F2} ms)");
        Console.WriteLine($"  Catalog       : {TweakCatalogData.All.Count} actions unlocked ({switchesApplied}/{switchesTotal} switches currently active)");
        Console.WriteLine($"  Local Backup  : {(_backup.HasAnyBackup ? _backup.BackupFilePath : "No changes recorded yet")}");
        return 0;
    }

    private int HandleTweaks(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        switch (sub)
        {
            case "list":
                string? filter = args.Length > 1 ? args[1] : null;
                ConsoleOutput.Header("Tweak Catalog (100% Unlocked)");
                foreach (var t in TweakCatalogData.All)
                {
                    if (filter is not null &&
                        !t.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                        !t.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                        !t.Section.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                        !t.Tab.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string state = t.Kind == TweakKind.Switch
                        ? (_tweaks.GetTweakState(t.Id) ? "[ON] " : "[OFF]")
                        : $"[{t.Kind.ToString().ToUpperInvariant()[..3]}]";
                    Console.WriteLine($"  {t.Id,-24} {state,-6} [{t.Section,-22}] {t.Title}");
                }
                return 0;

            case "get" or "info" when args.Length >= 2:
                if (!TweakCatalogData.ById.TryGetValue(args[1], out var def))
                {
                    ConsoleOutput.Status(false, $"Unknown tweak '{args[1]}'.");
                    return 1;
                }
                ConsoleOutput.Header($"{def.Title} ({def.Id})");
                Console.WriteLine($"  Section     : {def.Tab} > {def.Section} > {def.Group}");
                Console.WriteLine($"  Kind / Risk : {def.Kind} / {def.Risk}");
                if (def.Kind == TweakKind.Switch)
                    Console.WriteLine($"  Live State  : {(_tweaks.GetTweakState(def.Id) ? "APPLIED (ON)" : "DEFAULT (OFF)")}");
                Console.WriteLine($"  Restart Req : {(def.RequiresRestart ? "Windows Reboot" : def.RequiresExplorerRestart ? "Explorer Restart" : "Immediate")}");
                Console.WriteLine($"  Description : {def.Description}");
                foreach (var r in def.RegistryRules)
                    Console.WriteLine($"  Registry    : {r.KeyPath} :: {r.ValueName} (ON={r.OnValue ?? "<del>"}, OFF={r.OffValue ?? "<del>"})");
                if (def.Services.Count > 0)
                    Console.WriteLine($"  Services    : {string.Join(", ", def.Services)}");
                return 0;

            case "apply" or "on" when args.Length >= 2:
                var resOn = TweakCatalogData.ById.TryGetValue(args[1], out var dOn) && dOn.Kind == TweakKind.Switch
                    ? _tweaks.SetSwitchTweak(args[1], true)
                    : _tweaks.RunAction(args[1]);
                ConsoleOutput.Status(resOn.Success, resOn.Message);
                if (resOn.RequiresExplorerRestart) ConsoleOutput.Info("Run 'tweaks restart-explorer' to see shell changes immediately.");
                if (resOn.RequiresRestart) ConsoleOutput.Info("Restart Windows for this kernel/driver setting to take effect.");
                return resOn.Success ? 0 : 1;

            case "revert" or "off" when args.Length >= 2:
                var resOff = _tweaks.SetSwitchTweak(args[1], false);
                ConsoleOutput.Status(resOff.Success, resOff.Message);
                return resOff.Success ? 0 : 1;

            case "restart-explorer":
                var (exOk, exMsg) = TweakEngine.RestartWindowsExplorer();
                ConsoleOutput.Status(exOk, exMsg);
                return exOk ? 0 : 1;

            default:
                Console.WriteLine("Usage: tweaks [list [filter] | info <id> | apply <id> | revert <id> | restart-explorer]");
                return 1;
        }
    }

    private int HandlePresets(string[] args)
    {
        if (args.Length == 0 || args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            ConsoleOutput.Header("Available Optimization Presets");
            foreach (var (name, ids) in TweakCatalogData.RecommendedPresets.Where(kv => !kv.Key.Contains('_')))
                Console.WriteLine($"  {name,-14} ({ids.Length,2} tweaks): {string.Join(", ", ids)}");
            Console.WriteLine("\nUsage: preset <apply|revert> <privacy|services|ui|gaming|cpu|graphics|input|network|registry|all>");
            return 0;
        }

        bool enable = !args[0].Equals("revert", StringComparison.OrdinalIgnoreCase);
        string target = args.Length >= 2 ? args[1].ToLowerInvariant() : args[0].ToLowerInvariant();

        IEnumerable<string> idsToRun;
        if (target == "all")
        {
            idsToRun = TweakCatalogData.RecommendedPresets
                .Where(kv => !kv.Key.Contains('_'))
                .SelectMany(kv => kv.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }
        else if (TweakCatalogData.RecommendedPresets.TryGetValue(target, out string[]? list))
        {
            idsToRun = list;
        }
        else
        {
            ConsoleOutput.Status(false, $"Unknown preset '{target}'.");
            return 1;
        }

        ConsoleOutput.Header($"{(enable ? "Applying" : "Reverting")} Preset: {target}");
        foreach (var r in _tweaks.ApplyBatch(idsToRun, enable))
            ConsoleOutput.Status(r.Success, $"[{r.Id}] {r.Message}");
        return 0;
    }

    private int HandleCleanup(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "scan";
        switch (sub)
        {
            case "scan":
                ConsoleOutput.Header("System Cleanup Scan");
                long total = 0;
                foreach (var (id, name, bytes) in CleanupEngine.ScanCleanupTargets())
                {
                    total += bytes;
                    Console.WriteLine($"  {id,-12} {name,-32} {CleanupEngine.FormatBytes(bytes),12}");
                }
                Console.WriteLine($"  {"TOTAL",-12} {"Reclaimable Disk Cache",-32} {CleanupEngine.FormatBytes(total),12}");
                return 0;

            case "all":
                ConsoleOutput.Header("Running Full System & RAM Cleanup");
                foreach (var rep in CleanupEngine.RunAll())
                    ConsoleOutput.Status(true, rep.Detail);
                return 0;

            case "ram":
                var ram = CleanupEngine.CleanRamAndStandbyCache();
                ConsoleOutput.Status(true, ram.Detail);
                return 0;

            case "temp":
                ConsoleOutput.Status(true, CleanupEngine.CleanTempFiles().Detail);
                return 0;

            case "prefetch":
                ConsoleOutput.Status(true, CleanupEngine.CleanPrefetch().Detail);
                return 0;

            case "shaders":
                ConsoleOutput.Status(true, CleanupEngine.CleanShaderCaches().Detail);
                return 0;

            case "thumbs":
                ConsoleOutput.Status(true, CleanupEngine.CleanThumbnails().Detail);
                return 0;

            case "dns":
                ConsoleOutput.Status(true, CleanupEngine.FlushDnsCache().Detail);
                return 0;

            case "apps":
                string? appId = args.Length > 1 ? args[1] : null;
                ConsoleOutput.Header("Third-Party App Cache Cleanup");
                foreach (var (id, title, freed) in DebloatEngine.CleanThirdPartyAppCaches(appId))
                    ConsoleOutput.Status(true, $"{title} ({id}): {CleanupEngine.FormatBytes(freed)} freed");
                return 0;

            default:
                Console.WriteLine("Usage: cleanup [scan | all | ram | temp | prefetch | shaders | thumbs | dns | apps [appId]]");
                return 1;
        }
    }

    private int HandlePower(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        switch (sub)
        {
            case "list":
                ConsoleOutput.Header("Installed Windows Power Plans");
                foreach (var (guid, name, active) in _power.ListInstalledPlans())
                    Console.WriteLine($"  {(active ? "*" : " ")} {guid}  {name}");
                ConsoleOutput.Header("Parrot Tweak Built-in Power Profiles");
                foreach (var p in PowerProfilesData.Profiles)
                    Console.WriteLine($"  {p.Id,-14} {p.Name,-30} {p.Description}");
                return 0;

            case "apply" when args.Length >= 2:
                string prof = args[1].ToLowerInvariant();
                string idle = args.Length >= 3 ? args[2] : "Default";
                var (ok, msg) = prof == "ultimate"
                    ? _power.ActivateUltimatePerformance()
                    : _power.ApplyProfile(prof, idle);
                ConsoleOutput.Status(ok, msg);
                return ok ? 0 : 1;

            case "usb-suspend" when args.Length >= 2:
                bool usbOn = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
                var (uOk, uMsg) = _power.ConfigureUsbSelectiveSuspend(usbOn, usbOn);
                ConsoleOutput.Status(uOk, uMsg);
                return uOk ? 0 : 1;

            case "pcie-aspm" when args.Length >= 2:
                int level = args[1].ToLowerInvariant() switch
                {
                    "off" or "0" => 0,
                    "moderate" or "1" => 1,
                    _ => 2
                };
                var (pOk, pMsg) = _power.ConfigurePcieAspm(level, level);
                ConsoleOutput.Status(pOk, pMsg);
                return pOk ? 0 : 1;

            case "restore-defaults":
                var (rOk, rMsg) = _power.RestoreDefaultSchemes();
                ConsoleOutput.Status(rOk, rMsg);
                return rOk ? 0 : 1;

            default:
                Console.WriteLine("Usage: power [list | apply <pro|ryzen|desktop|laptop-ac|laptop-dc|ultimate> [Default|Cap|Off] | usb-suspend <on|off> | pcie-aspm <off|moderate|max> | restore-defaults]");
                return 1;
        }
    }

    private int HandleDebloat(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "scan";
        switch (sub)
        {
            case "scan":
                ConsoleOutput.Header("Installed Bloatware & OEM Packages");
                var detected = DebloatEngine.ScanInstalledBloatware();
                if (detected.Count == 0)
                {
                    ConsoleOutput.Info("No known bloatware packages detected on this system.");
                    return 0;
                }
                foreach (var b in detected)
                {
                    string tag = b.Caution ? "[CAUTION]" : "[SAFE]   ";
                    string kind = b.IsAppx ? "Appx " : "Win32";
                    Console.WriteLine($"  {tag} [{kind}] {b.DisplayName,-34} ({b.Id})");
                }
                return 0;

            case "remove" when args.Length >= 2:
                if (args[1].Equals("all-safe", StringComparison.OrdinalIgnoreCase))
                {
                    var (rem, skip) = DebloatEngine.RemoveAllSafeBloatware();
                    ConsoleOutput.Status(true, $"Removed {rem} safe bloatware packages ({skip} caution/Win32 items left untouched).");
                    return 0;
                }
                var (rOk, rMsg) = DebloatEngine.RemoveAppxPackage(args[1]);
                ConsoleOutput.Status(rOk, rMsg);
                return rOk ? 0 : 1;

            case "startup":
                if (args.Length >= 3 && (args[1] is "enable" or "disable"))
                {
                    var (sOk, sMsg) = DebloatEngine.SetStartupEntryEnabled(args[2], args[1] == "enable");
                    ConsoleOutput.Status(sOk, sMsg);
                    return sOk ? 0 : 1;
                }
                ConsoleOutput.Header("Windows Startup Applications");
                foreach (var s in DebloatEngine.ListStartupEntries())
                    Console.WriteLine($"  {(s.Enabled ? "[ON] " : "[OFF]")} [{s.Location,-9}] {s.Name,-28} {s.Command}");
                return 0;

            case "features":
                ConsoleOutput.Header("Optional Windows Features");
                foreach (var (actId, featName) in DebloatEngine.OptionalFeatureMap)
                {
                    bool en = DebloatEngine.IsOptionalFeatureEnabled(actId);
                    Console.WriteLine($"  {actId,-10} {(en ? "[ENABLED] " : "[DISABLED]")} {featName}");
                }
                return 0;

            default:
                Console.WriteLine("Usage: debloat [scan | remove <packageName|all-safe> | startup [enable|disable <name>] | features]");
                return 1;
        }
    }

    private int HandleHardware(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "msi-scan";
        switch (sub)
        {
            case "msi-scan":
                ConsoleOutput.Header("PCI Message-Signaled Interrupts (MSI Mode)");
                foreach (var d in _hardware.ScanMsiDevices())
                {
                    string st = d.MsiSupported ? "MSI=ON " : "MSI=OFF";
                    Console.WriteLine($"  [{d.Category,-11}] {st} Prio={d.Priority}  {d.FriendlyName,-42} ({d.InstanceId})");
                }
                return 0;

            case "msi-apply" when args.Length >= 2:
                int prio = args.Length >= 3 && int.TryParse(args[2], out int p) ? p : 0;
                var (mOk, mMsg) = _hardware.ApplyMsiMode(args[1], enable: true, prio);
                ConsoleOutput.Status(mOk, mMsg);
                return mOk ? 0 : 1;

            case "msi-restore":
                int count = _hardware.RestoreAllMsiChanges();
                ConsoleOutput.Status(true, $"Restored original MSI configuration for {count} PCI device(s).");
                return 0;

            case "affinity-apply" when args.Length >= 3:
                string maskStr = args[2].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? args[2][2..] : args[2];
                if (!ulong.TryParse(maskStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong mask))
                {
                    ConsoleOutput.Status(false, "Invalid hex CPU bitmask (example: 0x0C).");
                    return 1;
                }
                var (aOk, aMsg) = _hardware.ApplyDeviceInterruptAffinity(args[1], mask);
                ConsoleOutput.Status(aOk, aMsg);
                return aOk ? 0 : 1;

            case "affinity-reset" when args.Length >= 2:
                var (arOk, arMsg) = _hardware.ResetDeviceInterruptAffinity(args[1]);
                ConsoleOutput.Status(arOk, arMsg);
                return arOk ? 0 : 1;

            case "net-scan":
                ConsoleOutput.Header("Network Adapters (RSS & Interrupt Moderation)");
                foreach (var n in _hardware.ScanNetworkAdapters())
                {
                    Console.WriteLine($"  {n.Name} — {n.Description} ({n.LinkSpeed}, {n.Status})");
                    Console.WriteLine($"      RSS: {(n.RssSupported ? (n.RssEnabled ? $"ON ({n.RssMaxProcessors} cores)" : "OFF") : "Unsupported")} | Interrupt Moderation: {(n.InterruptModerationSupported ? n.InterruptModerationValue : "Unsupported")}");
                }
                return 0;

            case "net-rss" when args.Length >= 3:
                int cores = int.TryParse(args[2], out int c) ? c : 4;
                var (nrOk, nrMsg) = _hardware.ConfigureAdapterRss(args[1], cores > 0, Math.Max(1, cores));
                ConsoleOutput.Status(nrOk, nrMsg);
                return nrOk ? 0 : 1;

            case "net-moderation" when args.Length >= 3:
                bool modOn = args[2].Equals("on", StringComparison.OrdinalIgnoreCase);
                var (nmOk, nmMsg) = _hardware.ConfigureInterruptModeration(args[1], modOn);
                ConsoleOutput.Status(nmOk, nmMsg);
                return nmOk ? 0 : 1;

            case "timer":
                string tMode = args.Length >= 2 ? args[1].ToLowerInvariant() : "measure";
                if (tMode == "measure")
                {
                    var ts = _hardware.QueryTimerAndMeasureSleep();
                    ConsoleOutput.Header("Windows Kernel Timer Resolution");
                    Console.WriteLine($"  Current Step : {ts.CurrentMs:F3} ms (Finest: {ts.FinestMs:F3} ms, Coarsest: {ts.CoarsestMs:F3} ms)");
                    Console.WriteLine($"  Sleep(1) Avg : {ts.MeasuredSleep1AvgMs:F2} ms (Slowest 1%: {ts.MeasuredSleep1P99Ms:F2} ms)");
                    return 0;
                }
                int us = tMode switch
                {
                    "default" or "off" or "0" => 0,
                    "1ms" or "recommended" => 1000,
                    "max" or "0.5ms" => 500,
                    _ => int.TryParse(tMode, out int customUs) ? customUs : 1000
                };
                var (tOk, _, tMsg) = _hardware.SetTimerResolutionMicroseconds(us, enableWin11GlobalTimer: us > 0);
                ConsoleOutput.Status(tOk, tMsg);
                return tOk ? 0 : 1;

            case "resizable-bar":
                var (rbOk, rbMsg) = _hardware.ApplyResizableBarDriverFlag();
                ConsoleOutput.Status(rbOk, rbMsg);
                return rbOk ? 0 : 1;

            case "drives":
                var (dOk, dMsg) = HardwareOptimizer.OptimizeDrives(args.Length >= 2 ? args[1] : null);
                ConsoleOutput.Status(dOk, dMsg);
                return dOk ? 0 : 1;

            default:
                Console.WriteLine("Usage: hardware [msi-scan | msi-apply <instanceId> [prio] | msi-restore | affinity-apply <instanceId> <hexMask> | affinity-reset <instanceId> | net-scan | net-rss <adapter> <cores> | net-moderation <adapter> <on|off> | timer <measure|1ms|max|default> | resizable-bar | drives [letter]]");
                return 1;
        }
    }

    private int HandleFix(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Usage: fix <fix_svc_1..25 | fix_dev_bt|fix_dev_audio|fix_dev_net|fix_dev_usb | fix_sys_1..15 | all-services>");
            return 1;
        }

        if (args[0].Equals("all-services", StringComparison.OrdinalIgnoreCase))
        {
            var allSvcs = TweakCatalogData.FixServiceGroups.Values.SelectMany(x => x).Distinct(StringComparer.OrdinalIgnoreCase);
            var (rep, healthy, absent) = _services.RestoreServiceGroup(allSvcs);
            ConsoleOutput.Status(true, $"All service groups checked: {rep} repaired, {healthy} healthy, {absent} absent.");
            return 0;
        }

        var res = _tweaks.RunAction(args[0]);
        ConsoleOutput.Status(res.Success, res.Message);
        return res.Success ? 0 : 1;
    }

    private static int HandleProcesses(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        switch (sub)
        {
            case "list":
                ConsoleOutput.Header("Top Running Processes by RAM");
                foreach (var p in GameModeEngine.ListTopProcesses(25))
                    Console.WriteLine($"  {p.Pid,6}  {p.Name,-30} {p.WorkingSetMb,8:F1} MB  [{p.Priority}]");
                return 0;

            case "boost" when args.Length >= 2 && int.TryParse(args[1], out int bPid):
                var (bOk, bMsg) = GameModeEngine.SetProcessBoost(bPid, true);
                ConsoleOutput.Status(bOk, bMsg);
                return bOk ? 0 : 1;

            case "calm" when args.Length >= 2 && int.TryParse(args[1], out int cPid):
                var (cOk, cMsg) = GameModeEngine.SetProcessCalm(cPid, true);
                ConsoleOutput.Status(cOk, cMsg);
                return cOk ? 0 : 1;

            default:
                Console.WriteLine("Usage: processes [list | boost <pid> | calm <pid>]");
                return 1;
        }
    }

    private Task<int> HandleGameModeAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Usage: gamemode <pid | process-name>");
            return Task.FromResult(1);
        }
        return _gameMode.RunLiveSessionAsync(args[0], ct);
    }

    private int HandleBackup(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
                var snap = _backup.GetSnapshotCopy();
                ConsoleOutput.Header("Local Optimization Backup Store");
                Console.WriteLine($"  File             : {_backup.BackupFilePath}");
                Console.WriteLine($"  Registry Backups : {snap.RegistryValues.Count}");
                Console.WriteLine($"  Service Backups  : {snap.ServiceStartTypes.Count}");
                Console.WriteLine($"  MSI Backups      : {snap.MsiDevices.Count}");
                Console.WriteLine($"  Affinity Backups : {snap.AffinityDevices.Count}");
                Console.WriteLine($"  Saved Power Plan : {snap.PreviousPowerPlanGuid ?? "(none)"}");
                return 0;

            case "create-restore-point":
                string name = args.Length >= 2 ? string.Join(' ', args[1..]) : "Parrot Tweak Snapshot";
                var (ok, msg) = BackupManager.CreateSystemRestorePoint(name);
                ConsoleOutput.Status(ok, msg);
                return ok ? 0 : 1;

            case "revert-all":
                int count = _backup.RevertAllRecordedChanges(_services);
                int msiCount = _hardware.RestoreAllMsiChanges();
                ConsoleOutput.Status(true, $"Reverted {count} registry/service settings and {msiCount} PCI MSI entries to recorded originals.");
                return 0;

            default:
                Console.WriteLine("Usage: backup [status | create-restore-point [name] | revert-all]");
                return 1;
        }
    }

    private int HandleBenchmark(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "full";
        if (sub == "history")
        {
            var hist = _benchmark.LoadHistory();
            ConsoleOutput.Header("Local Benchmark History");
            if (hist.Count == 0)
            {
                ConsoleOutput.Info("No benchmark runs recorded yet.");
                return 0;
            }
            foreach (var h in hist.TakeLast(15))
            {
                string mods = string.Join(", ", h.Modules.Select(m => $"{m.Label}={m.Score}"));
                Console.WriteLine($"  {h.Timestamp:yyyy-MM-dd HH:mm}  [{h.Mode,-10}] Overall={h.OverallScore,6:N0}  ({mods})");
            }
            return 0;
        }

        BenchmarkMode mode = sub switch
        {
            "cpu" => BenchmarkMode.Cpu,
            "gpu" => BenchmarkMode.Gpu,
            "memory" or "ram" => BenchmarkMode.Memory,
            "storage" or "disk" => BenchmarkMode.Storage,
            "smoothness" or "timer" => BenchmarkMode.Smoothness,
            _ => BenchmarkMode.Full
        };

        int passes = args.Length >= 2 && int.TryParse(args[1], out int p) ? p : 2;
        ConsoleOutput.Header($"Running {mode} Benchmark ({passes} passes)");
        var run = _benchmark.Run(mode, passes, msg => Console.WriteLine($"  {msg}"));
        ConsoleOutput.PrintBenchmarkResult(run);
        return 0;
    }

    private async Task<int> RunInteractiveConsoleAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            ConsoleOutput.Header("Parrot Tweak C# 15 / .NET 11 — Local Optimizer & Benchmark");
            Console.WriteLine("  [1] System Status & Hardware Summary");
            Console.WriteLine("  [2] Run Recommended Optimization Preset (Gaming / Privacy / Services / Network / All)");
            Console.WriteLine("  [3] Browse & Toggle All 248 Tweaks");
            Console.WriteLine("  [4] Clean System Caches & Purge Standby RAM");
            Console.WriteLine("  [5] Apply Power Plan (Parrot Tweak Pro / Ryzen Max / Ultimate Performance)");
            Console.WriteLine("  [6] Scan & Remove Bloatware / Manage Startup");
            Console.WriteLine("  [7] Hardware Optimizers (MSI Mode / Network RSS / Timer Resolution / Resizable BAR)");
            Console.WriteLine("  [8] Run Local Benchmark (Full / CPU / GPU D3D11 / RAM / Storage / Smoothness)");
            Console.WriteLine("  [9] Live Game Mode for Running Game");
            Console.WriteLine("  [R] Create Restore Point / Revert All Recorded Changes");
            Console.WriteLine("  [0] Exit");
            Console.Write("\nSelect option: ");

            string? choice = Console.ReadLine()?.Trim().ToUpperInvariant();
            if (choice is null or "0" or "Q" or "EXIT")
                return 0;

            switch (choice)
            {
                case "1":
                    HandleStatus();
                    break;
                case "2":
                    HandlePresets(["list"]);
                    Console.Write("Enter preset to apply (or Enter to cancel): ");
                    string? p = Console.ReadLine()?.Trim();
                    if (!string.IsNullOrEmpty(p)) HandlePresets(["apply", p]);
                    break;
                case "3":
                    Console.Write("Filter tweaks (or Enter for all): ");
                    string? f = Console.ReadLine()?.Trim();
                    HandleTweaks(string.IsNullOrEmpty(f) ? ["list"] : ["list", f]);
                    Console.Write("Enter '<id> on' or '<id> off' (or Enter to go back): ");
                    string[] parts = (Console.ReadLine() ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                        HandleTweaks([parts[1].Equals("off", StringComparison.OrdinalIgnoreCase) ? "revert" : "apply", parts[0]]);
                    break;
                case "4":
                    HandleCleanup(["all"]);
                    break;
                case "5":
                    HandlePower(["list"]);
                    Console.Write("Enter profile id (pro / ryzen / desktop / laptop-ac / laptop-dc / ultimate): ");
                    string? pp = Console.ReadLine()?.Trim();
                    if (!string.IsNullOrEmpty(pp)) HandlePower(["apply", pp]);
                    break;
                case "6":
                    HandleDebloat(["scan"]);
                    Console.Write("Type 'all-safe' to remove safe bloatware, package name, or Enter: ");
                    string? pkg = Console.ReadLine()?.Trim();
                    if (!string.IsNullOrEmpty(pkg)) HandleDebloat(["remove", pkg]);
                    break;
                case "7":
                    HandleHardware(["msi-scan"]);
                    HandleHardware(["net-scan"]);
                    HandleHardware(["timer", "measure"]);
                    break;
                case "8":
                    Console.Write("Mode (full / cpu / gpu / memory / storage / smoothness / history) [full]: ");
                    string? bm = Console.ReadLine()?.Trim();
                    HandleBenchmark([string.IsNullOrEmpty(bm) ? "full" : bm]);
                    break;
                case "9":
                    HandleProcesses(["list"]);
                    Console.Write("Enter target game PID or process name: ");
                    string? gm = Console.ReadLine()?.Trim();
                    if (!string.IsNullOrEmpty(gm)) await HandleGameModeAsync([gm], ct);
                    break;
                case "R":
                    HandleBackup(["status"]);
                    Console.Write("Type 'restore-point' or 'revert-all' (or Enter): ");
                    string? bk = Console.ReadLine()?.Trim().ToLowerInvariant();
                    if (bk == "restore-point") HandleBackup(["create-restore-point"]);
                    else if (bk == "revert-all") HandleBackup(["revert-all"]);
                    break;
            }
        }
        return 0;
    }

    private static int PrintHelp()
    {
        ConsoleOutput.Header("Parrot Tweak CLI Commands (.NET 11 / C# 15 — 100% Local & Unlocked)");
        Console.WriteLine("""
          ParrotTweak                           Launch interactive console menu
          ParrotTweak status                    Show hardware, admin, power plan, timer & tweak summary
          ParrotTweak tweaks list [filter]      List all 248 tweaks with live Windows ON/OFF status
          ParrotTweak tweaks info <id>          Show registry keys, services & risk details for a tweak
          ParrotTweak tweaks apply <id>         Apply any switch or one-shot tweak
          ParrotTweak tweaks revert <id>        Revert a switch tweak back to original Windows value
          ParrotTweak preset list               List recommended optimization batches
          ParrotTweak preset apply <name|all>   Apply preset (gaming, privacy, services, cpu, graphics, input, network, ui, registry, all)
          ParrotTweak cleanup <scan|all|ram|temp|prefetch|shaders|thumbs|dns|apps>
          ParrotTweak power <list|apply <pro|ryzen|desktop|laptop-ac|laptop-dc|ultimate>|usb-suspend <on|off>|pcie-aspm <off|moderate|max>>
          ParrotTweak debloat <scan|remove <pkg|all-safe>|startup|features>
          ParrotTweak hardware <msi-scan|msi-apply <id> [prio]|msi-restore|affinity-apply <id> <hexMask>|net-scan|net-rss <nic> <cores>|timer <measure|1ms|max|default>|resizable-bar|drives>
          ParrotTweak fix <fix_svc_1..25|all-services|fix_dev_bt|fix_dev_audio|fix_dev_net|fix_sys_1..15>
          ParrotTweak processes <list|boost <pid>|calm <pid>>
          ParrotTweak gamemode <pid|exe-name>   Run headless Live Game Mode until target game exits
          ParrotTweak backup <status|create-restore-point [name]|revert-all>
          ParrotTweak benchmark [full|cpu|gpu|memory|storage|smoothness|history] [passes]
        """);
        return 0;
    }

    private static int UnknownCommand(string cmd)
    {
        ConsoleOutput.Status(false, $"Unknown command '{cmd}'. Run with '--help' for usage.");
        return 1;
    }
}
