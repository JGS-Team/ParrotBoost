// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using ParrotTweak.Interop;

namespace ParrotTweak.Optimization;

public sealed record CleanupCategoryReport(
    string Id,
    string Name,
    long BytesFreed,
    int FilesRemoved,
    int SkippedLocked,
    string Detail);

public static class CleanupEngine
{
    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "services", "lsass",
        "svchost", "winlogon", "dwm", "explorer", "fontdrvhost", "Memory Compression",
        "audiodg", "MsMpEng", "SecurityHealthService", "ParrotBoost", "ParrotTweak"
    };

    public static IReadOnlyList<(string Id, string Name, long EstimatedBytes)> ScanCleanupTargets()
    {
        return
        [
            ("cm_temp", "Temporary Files", EstimatePaths(GetTempDirectories())),
            ("cm_pref", "Windows Prefetch Cache", EstimatePaths([Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch")])),
            ("cm_shader", "GPU Shader Caches", EstimatePaths(GetShaderDirectories())),
            ("cm_thumb", "Explorer Thumbnail Cache", EstimateThumbnails()),
            ("cm_wer", "Crash Dumps & Error Reports", EstimatePaths(GetCrashDirectories()))
        ];
    }

    public static IReadOnlyList<CleanupCategoryReport> RunAll()
    {
        return
        [
            CleanTempFiles(),
            CleanPrefetch(),
            CleanShaderCaches(),
            CleanThumbnails(),
            CleanCrashDumps(),
            FlushDnsCache(),
            CleanRamAndStandbyCache()
        ];
    }

    public static CleanupCategoryReport CleanTempFiles()
        => CleanDirectories("cm_temp", "Temporary Files", GetTempDirectories());

    public static CleanupCategoryReport CleanPrefetch()
        => CleanDirectories("cm_pref", "Windows Prefetch Cache",
            [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch")]);

    public static CleanupCategoryReport CleanShaderCaches()
        => CleanDirectories("cm_shader", "GPU Shader Caches", GetShaderDirectories());

    public static CleanupCategoryReport CleanCrashDumps()
        => CleanDirectories("cm_wer", "Crash Dumps & Error Reports", GetCrashDirectories());

    public static CleanupCategoryReport CleanThumbnails()
    {
        string explorerDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer");
        long freed = 0;
        int removed = 0, locked = 0;

        if (Directory.Exists(explorerDir))
        {
            foreach (string file in Directory.EnumerateFiles(explorerDir, "thumbcache_*.db"))
            {
                try
                {
                    long len = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += len;
                    removed++;
                }
                catch
                {
                    locked++;
                }
            }
        }
        return new CleanupCategoryReport("cm_thumb", "Thumbnail Cache", freed, removed, locked,
            $"Removed {removed} thumbnail cache files ({FormatBytes(freed)} freed, {locked} in use by Explorer).");
    }

    public static CleanupCategoryReport FlushDnsCache()
    {
        bool ok = NativeMethods.DnsFlushResolverCache();
        if (!ok)
            ok = ProcessRunner.Run("ipconfig.exe", "/flushdns").IsSuccess;

        return new CleanupCategoryReport("cm_dns", "DNS Resolver Cache", 0, ok ? 1 : 0, 0,
            ok ? "Windows DNS resolver cache flushed." : "Failed to flush DNS cache.");
    }

    public static CleanupCategoryReport CleanRamAndStandbyCache()
    {
        var beforeMem = GetMemoryStatus();
        NativeMethods.EnablePrivilege("SeProfileSingleProcessPrivilege");
        NativeMethods.EnablePrivilege("SeIncreaseBasePriorityPrivilege");

        uint foregroundPid = 0;
        nint fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd != nint.Zero)
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out foregroundPid);

        int currentPid = Environment.ProcessId;
        int trimmedCount = 0;

        foreach (Process proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    if (proc.Id <= 4 || proc.Id == currentPid || proc.Id == foregroundPid)
                        continue;
                    if (ProtectedProcesses.Contains(proc.ProcessName))
                        continue;
                    if (NativeMethods.EmptyWorkingSet(proc.Handle))
                        trimmedCount++;
                }
                catch { }
            }
        }

        // Purge Modified & Standby memory lists via NT kernel memory manager
        int flushCmd = NativeMethods.MemoryFlushModifiedList;
        NativeMethods.NtSetSystemInformation(NativeMethods.SystemMemoryListInformation, ref flushCmd, sizeof(int));

        int purgeCmd = NativeMethods.MemoryPurgeStandbyList;
        int status = NativeMethods.NtSetSystemInformation(NativeMethods.SystemMemoryListInformation, ref purgeCmd, sizeof(int));

        var afterMem = GetMemoryStatus();
        long freedBytes = Math.Max(0L, (long)afterMem.ullAvailPhys - (long)beforeMem.ullAvailPhys);
        string standbyNote = status == 0 ? "standby list purged" : "working sets trimmed (run as Admin for standby purge)";

        return new CleanupCategoryReport(
            "cm_ram",
            "RAM & Standby Cache",
            freedBytes,
            trimmedCount,
            0,
            $"Trimmed {trimmedCount} background processes ({standbyNote}), reclaimed {FormatBytes(freedBytes)} available RAM.");
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:F1} MB";
        return $"{mb / 1024.0:F2} GB";
    }

    private static NativeMethods.MEMORYSTATUSEX GetMemoryStatus()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };
        NativeMethods.GlobalMemoryStatusEx(ref mem);
        return mem;
    }

    private static string[] GetTempDirectories() =>
    [
        Path.GetTempPath(),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
    ];

    private static string[] GetShaderDirectories()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
        return
        [
            Path.Combine(local, "D3DSCache"),
            Path.Combine(local, "NVIDIA", "DXCache"),
            Path.Combine(local, "NVIDIA", "GLCache"),
            Path.Combine(local, "NVIDIA Corporation", "NV_Cache"),
            Path.Combine(local, "AMD", "DxCache"),
            Path.Combine(local, "AMD", "GLCache"),
            Path.Combine(localLow, "Intel", "ShaderCache")
        ];
    }

    private static string[] GetCrashDirectories()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return
        [
            Path.Combine(local, "CrashDumps"),
            Path.Combine(local, "Microsoft", "Windows", "WER"),
            Path.Combine(progData, "Microsoft", "Windows", "WER")
        ];
    }

    private static long EstimatePaths(IEnumerable<string> directories)
    {
        long sum = 0;
        foreach (string dir in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir))
                continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { sum += new FileInfo(file).Length; } catch { }
                }
            }
            catch { }
        }
        return sum;
    }

    private static long EstimateThumbnails()
    {
        string explorerDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer");
        if (!Directory.Exists(explorerDir))
            return 0;
        long sum = 0;
        try
        {
            foreach (string f in Directory.EnumerateFiles(explorerDir, "thumbcache_*.db"))
                sum += new FileInfo(f).Length;
        }
        catch { }
        return sum;
    }

    private static CleanupCategoryReport CleanDirectories(string id, string name, IEnumerable<string> directories)
    {
        long freed = 0;
        int removed = 0, locked = 0;

        foreach (string dir in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir))
                continue;

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList(); }
            catch { continue; }

            foreach (string file in files)
            {
                try
                {
                    long len = new FileInfo(file).Length;
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    freed += len;
                    removed++;
                }
                catch
                {
                    locked++;
                }
            }

            try
            {
                foreach (string sub in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(p => p.Length))
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(sub).Any())
                            Directory.Delete(sub, recursive: false);
                    }
                    catch { }
                }
            }
            catch { }
        }

        return new CleanupCategoryReport(id, name, freed, removed, locked,
            $"{name}: {removed} files deleted ({FormatBytes(freed)} freed, {locked} active/skipped).");
    }
}
