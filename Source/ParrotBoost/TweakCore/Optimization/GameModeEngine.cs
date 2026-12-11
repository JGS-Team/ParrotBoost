// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ParrotTweak.Interop;

namespace ParrotTweak.Optimization;

public sealed record ProcessOptimizationSummary(
    int BoostedTargetPid,
    string TargetName,
    int CalmedBackgroundCount,
    long FreedRamBytes,
    double TimerMs);

public sealed class GameModeEngine(PowerPlanOptimizer powerOptimizer, HardwareOptimizer hardwareOptimizer)
{
    private static readonly HashSet<string> BackgroundHogNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi",
        "discord", "spotify", "teams", "ms-teams", "slack", "onedrive",
        "Dropbox", "EpicWebHelper", "steamwebhelper", "SearchIndexer"
    };

    public static IReadOnlyList<(int Pid, string Name, double WorkingSetMb, string Priority)> ListTopProcesses(int top = 30)
    {
        var list = new List<(int Pid, string Name, double WorkingSetMb, string Priority)>();
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id <= 4) continue;
                    string prio = "Normal";
                    try { prio = p.PriorityClass.ToString(); } catch { }
                    list.Add((p.Id, p.ProcessName, p.WorkingSet64 / (1024.0 * 1024.0), prio));
                }
                catch { }
            }
        }
        return list.OrderByDescending(x => x.WorkingSetMb).Take(top).ToList();
    }

    public static (bool Success, string Message) SetProcessBoost(int pid, bool boost)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.PriorityClass = boost ? ProcessPriorityClass.High : ProcessPriorityClass.Normal;
            SetEcoQoS(proc.Handle, enableEcoQos: false);
            return (true, $"Process '{proc.ProcessName}' (PID {pid}) set to {(boost ? "High priority (Power Throttling OFF)" : "Normal priority")}.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not modify PID {pid}: {ex.Message}");
        }
    }

    public static (bool Success, string Message) SetProcessCalm(int pid, bool calm)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.PriorityClass = calm ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            SetEcoQoS(proc.Handle, enableEcoQos: calm);
            return (true, $"Process '{proc.ProcessName}' (PID {pid}) {(calm ? "calmed (BelowNormal + EcoQoS Efficiency Mode)" : "restored to Normal")}.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not modify PID {pid}: {ex.Message}");
        }
    }

    public async Task<int> RunLiveSessionAsync(string targetPidOrName, CancellationToken cancellationToken)
    {
        Process? target = ResolveTargetProcess(targetPidOrName);
        if (target is null)
        {
            Console.WriteLine($"[GameMode] Target process '{targetPidOrName}' not found.");
            return 1;
        }

        string targetName = target.ProcessName;
        int targetPid = target.Id;
        string? prevPlan = powerOptimizer.GetActivePlanGuid();
        var originalPriorities = new Dictionary<int, ProcessPriorityClass>();

        try
        {
            Console.WriteLine($"[GameMode] Starting session for {targetName} (PID {targetPid})...");

            // 1. Activate Ultimate / High-Performance Power Plan
            powerOptimizer.ActivateUltimatePerformance();

            // 2. Lock finest timer resolution (0.5 ms / 1.0 ms)
            var (_, timerStatus, _) = hardwareOptimizer.SetTimerResolutionMicroseconds(500);

            // 3. Boost target game process & disable power throttling on it
            try
            {
                originalPriorities[targetPid] = target.PriorityClass;
                target.PriorityClass = ProcessPriorityClass.High;
                SetEcoQoS(target.Handle, enableEcoQos: false);
            }
            catch { }

            // 4. Calm known background hogs (browsers, webhelpers, updaters)
            int calmed = 0;
            foreach (Process p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == targetPid || p.Id == Environment.ProcessId)
                            continue;
                        if (!BackgroundHogNames.Contains(p.ProcessName))
                            continue;
                        originalPriorities[p.Id] = p.PriorityClass;
                        p.PriorityClass = ProcessPriorityClass.BelowNormal;
                        SetEcoQoS(p.Handle, enableEcoQos: true);
                        calmed++;
                    }
                    catch { }
                }
            }

            // 5. Purge background Working Sets & Standby Cache
            var ramReport = CleanupEngine.CleanRamAndStandbyCache();

            Console.WriteLine($"[GameMode] ACTIVE: {targetName} boosted=High | {calmed} background apps calmed | Timer={timerStatus.CurrentMs:F3} ms | Freed RAM={CleanupEngine.FormatBytes(ramReport.BytesFreed)}");
            Console.WriteLine("[GameMode] Monitoring game process (press Ctrl+C to end session and restore state)...");

            while (!cancellationToken.IsCancellationRequested && !target.HasExited)
            {
                await Task.Delay(1500, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally
        {
            target.Dispose();
            hardwareOptimizer.SetTimerResolutionMicroseconds(0);

            foreach (var (pid, origPrio) in originalPriorities)
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    p.PriorityClass = origPrio;
                    SetEcoQoS(p.Handle, enableEcoQos: false);
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(prevPlan))
                ProcessRunner.Run("powercfg.exe", $"/setactive {prevPlan}");

            Console.WriteLine("[GameMode] Session ended. Restored process priorities, timer resolution, and power plan.");
        }

        return 0;
    }

    private static Process? ResolveTargetProcess(string pidOrName)
    {
        if (int.TryParse(pidOrName, out int pid))
        {
            try { return Process.GetProcessById(pid); } catch { return null; }
        }

        string cleanName = Path.GetFileNameWithoutExtension(pidOrName);
        return Process.GetProcessesByName(cleanName).OrderByDescending(p => p.WorkingSet64).FirstOrDefault();
    }

    private static void SetEcoQoS(nint processHandle, bool enableEcoQos)
    {
        var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = enableEcoQos ? NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
        };
        NativeMethods.SetProcessInformation(
            processHandle,
            NativeMethods.ProcessPowerThrottling,
            ref state,
            (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());
    }
}
