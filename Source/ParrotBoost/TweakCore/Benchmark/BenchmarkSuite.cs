// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using ParrotTweak.Interop;
using ParrotTweak.Models;
using ParrotTweak.Optimization;

namespace ParrotTweak.Benchmark;

public sealed class BenchmarkSuite
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _historyPath;

    public static IReadOnlyDictionary<string, BenchmarkMetricInfo> MetricCatalog { get; } =
        new Dictionary<string, BenchmarkMetricInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["cpu_single_mops"] = new("cpu_single_mops", "Single-Core Throughput", "Mops/s", 1, HigherIsBetter: true),
            ["cpu_multi_gops"] = new("cpu_multi_gops", "Multi-Core Throughput", "Gops/s", 2, HigherIsBetter: true),
            ["cpu_simd_gflops"] = new("cpu_simd_gflops", "SIMD Vector256 Compute", "GFLOPS", 1, HigherIsBetter: true),
            ["cpu_sha256_mbs"] = new("cpu_sha256_mbs", "SHA-256 Hashing", "MB/s", 1, HigherIsBetter: true),

            ["gpu_compute_gflops"] = new("gpu_compute_gflops", "D3D11 Compute Shader", "GFLOPS", 1, HigherIsBetter: true),
            ["gpu_scene_fps"] = new("gpu_scene_fps", "D3D11 3D Fractal Scene", "FPS", 1, HigherIsBetter: true),
            ["gpu_pixel_mpixs"] = new("gpu_pixel_mpixs", "Pixel Shader Throughput", "MPix/s", 1, HigherIsBetter: true),

            ["mem_read_gbs"] = new("mem_read_gbs", "Sequential Read", "GB/s", 2, HigherIsBetter: true),
            ["mem_write_gbs"] = new("mem_write_gbs", "Sequential Write", "GB/s", 2, HigherIsBetter: true),
            ["mem_copy_gbs"] = new("mem_copy_gbs", "Sequential Copy", "GB/s", 2, HigherIsBetter: true),
            ["mem_latency_ns"] = new("mem_latency_ns", "DRAM Random Latency", "ns", 1, HigherIsBetter: false),

            ["storage_seq_read_mbs"] = new("storage_seq_read_mbs", "Sequential Read (Uncached)", "MB/s", 1, HigherIsBetter: true),
            ["storage_seq_write_mbs"] = new("storage_seq_write_mbs", "Sequential Write (Uncached)", "MB/s", 1, HigherIsBetter: true),
            ["storage_4k_read_iops"] = new("storage_4k_read_iops", "Random 4K Read", "IOPS", 0, HigherIsBetter: true),
            ["storage_4k_write_iops"] = new("storage_4k_write_iops", "Random 4K Write", "IOPS", 0, HigherIsBetter: true),
            ["storage_4k_latency_us"] = new("storage_4k_latency_us", "Random 4K Latency", "µs", 1, HigherIsBetter: false),

            ["smooth_low1_fps"] = new("smooth_low1_fps", "240 Hz Pacer 1% Low", "FPS", 1, HigherIsBetter: true),
            ["smooth_jitter_us"] = new("smooth_jitter_us", "Frame-Time Jitter", "µs", 1, HigherIsBetter: false),
            ["smooth_sleep1_ms"] = new("smooth_sleep1_ms", "Sleep(1) Median", "ms", 2, HigherIsBetter: false),
            ["smooth_sleep1_p99_ms"] = new("smooth_sleep1_p99_ms", "Sleep(1) Slowest 1%", "ms", 2, HigherIsBetter: false),
            ["smooth_timer_step_ms"] = new("smooth_timer_step_ms", "OS Kernel Timer Step", "ms", 3, HigherIsBetter: false),
            ["info_stutter_spikes"] = new("info_stutter_spikes", "Frame Stutter Spikes", "spikes", 0, HigherIsBetter: false, Scored: false)
        };

    public BenchmarkSuite(string? baseDirectory = null)
    {
        string root = baseDirectory ?? AppContext.BaseDirectory;
        string dir = Path.Combine(root, "backups");
        Directory.CreateDirectory(dir);
        _historyPath = Path.Combine(dir, "benchmark-history.json");
    }

    public IReadOnlyList<BenchmarkRunResult> LoadHistory()
    {
        try
        {
            if (File.Exists(_historyPath))
                return JsonSerializer.Deserialize<List<BenchmarkRunResult>>(File.ReadAllText(_historyPath), JsonOptions) ?? [];
        }
        catch { }
        return [];
    }

    public void ClearHistory()
    {
        try
        {
            if (File.Exists(_historyPath))
                File.Delete(_historyPath);
        }
        catch { }
    }

    public BenchmarkRunResult Run(BenchmarkMode mode, int passes = 3, Action<string>? onProgress = null)
    {
        passes = Math.Clamp(passes, 1, 5);
        var history = LoadHistory().ToList();
        string modeKey = mode.ToString().ToLowerInvariant();

        var modulesToRun = mode switch
        {
            BenchmarkMode.Cpu => [("cpu", "CPU")],
            BenchmarkMode.Gpu => [("gpu", "GPU")],
            BenchmarkMode.Memory => [("memory", "Memory")],
            BenchmarkMode.Storage => [("storage", "Storage")],
            BenchmarkMode.Smoothness => [("smoothness", "Smoothness")],
            _ => new (string Id, string Label)[]
            {
                ("cpu", "CPU"),
                ("gpu", "GPU"),
                ("memory", "Memory"),
                ("storage", "Storage"),
                ("smoothness", "Smoothness")
            }
        };

        var result = new BenchmarkRunResult
        {
            Mode = modeKey,
            Hardware = DetectHardwareSummary()
        };

        // Check previous run for delta comparison
        var prevFull = history.LastOrDefault(h => h.Mode == "full");
        if (mode == BenchmarkMode.Full && prevFull is not null)
            result.PreviousOverallScore = prevFull.OverallScore;

        foreach (var (modId, modLabel) in modulesToRun)
        {
            var modResult = new BenchmarkModuleResult { Id = modId, Label = modLabel };

            // Find previous score & metrics for this module
            var prevMod = history
                .SelectMany(h => h.Modules)
                .LastOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase) && m.Score > 0);
            if (prevMod is not null)
            {
                modResult.PreviousScore = prevMod.Score;
                modResult.PreviousMetrics = new Dictionary<string, double>(prevMod.Metrics, StringComparer.OrdinalIgnoreCase);
            }

            try
            {
                var passMetrics = new List<Dictionary<string, double>>();
                var passScores = new List<int>();

                for (int p = 1; p <= passes; p++)
                {
                    onProgress?.Invoke($"[{modLabel}] Pass {p}/{passes}...");
                    Dictionary<string, double> metrics = modId switch
                    {
                        "cpu" => CpuBenchmark.RunPass(),
                        "gpu" => GpuBenchmark.RunPass(),
                        "memory" => MemoryBenchmark.RunPass(),
                        "storage" => StorageBenchmark.RunPass(),
                        "smoothness" => SmoothnessBenchmark.RunPass(),
                        _ => []
                    };
                    int score = ComputeModuleScore(modId, metrics);
                    passMetrics.Add(metrics);
                    passScores.Add(score);
                }

                // Median metrics across passes
                foreach (string key in passMetrics[0].Keys)
                {
                    double[] vals = passMetrics.Select(pm => pm[key]).OrderBy(v => v).ToArray();
                    modResult.Metrics[key] = vals[vals.Length / 2];
                }

                modResult.Score = ComputeModuleScore(modId, modResult.Metrics);
                if (passScores.Count >= 2)
                {
                    int minS = passScores.Min();
                    int maxS = passScores.Max();
                    modResult.SpreadPercent = ((maxS - minS) / Math.Max(1.0, modResult.Score)) * 100.0;
                }

                if (modResult.PreviousScore > 0)
                    modResult.DeltaPercent = ((double)modResult.Score / modResult.PreviousScore - 1.0) * 100.0;
            }
            catch (Exception ex)
            {
                modResult.Error = ex.Message;
                if (mode == BenchmarkMode.Full && modId == "gpu")
                    result.OverallComplete = false;
            }

            result.Modules.Add(modResult);
        }

        // Overall geometric-weighted score
        var validModules = result.Modules.Where(m => m.Error is null && m.Score > 0).ToList();
        if (validModules.Count > 0)
        {
            double logSum = 0, weightSum = 0;
            foreach (var m in validModules)
            {
                double w = m.Id switch
                {
                    "cpu" => 0.25,
                    "gpu" => 0.25,
                    "memory" => 0.18,
                    "storage" => 0.14,
                    "smoothness" => 0.18,
                    _ => 0.20
                };
                logSum += Math.Log(m.Score) * w;
                weightSum += w;
            }
            result.OverallScore = (int)Math.Round(Math.Exp(logSum / weightSum));
            if (result.PreviousOverallScore > 0)
                result.OverallDeltaPercent = ((double)result.OverallScore / result.PreviousOverallScore - 1.0) * 100.0;
        }

        result.MaxSpreadPercent = result.Modules.Count > 0 ? result.Modules.Max(m => m.SpreadPercent) : 0;
        result.Stable = result.MaxSpreadPercent <= 6.5;
        result.TopInsight = FindTopInsight(result.Modules);

        history.Add(result);
        try
        {
            File.WriteAllText(_historyPath, JsonSerializer.Serialize(history, JsonOptions));
        }
        catch { }

        return result;
    }

    public static HardwareSummary DetectHardwareSummary()
    {
        string cpuName = "Unknown CPU";
        using (var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            if (cpuKey?.GetValue("ProcessorNameString") is string s && !string.IsNullOrWhiteSpace(s))
                cpuName = s.Trim();
        }

        int logical = Environment.ProcessorCount;
        int physical = Math.Max(1, logical / 2);

        string gpuName = "Integrated / DirectX 11 Adapter";
        using (var videoKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000"))
        {
            if (videoKey?.GetValue("DriverDesc") is string g && !string.IsNullOrWhiteSpace(g))
                gpuName = g.Trim();
        }

        var mem = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };
        NativeMethods.GlobalMemoryStatusEx(ref mem);
        double ramGb = Math.Round(mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 1);

        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        string driveText = sysRoot;
        try
        {
            var di = new DriveInfo(sysRoot);
            driveText = $"{di.Name} ({di.DriveFormat}, {di.AvailableFreeSpace / (1024 * 1024 * 1024)} GB free / {di.TotalSize / (1024 * 1024 * 1024)} GB)";
        }
        catch { }

        return new HardwareSummary(
            Cpu: cpuName,
            PhysicalCores: physical,
            LogicalProcessors: logical,
            Gpu: gpuName,
            RamGb: ramGb,
            SystemDrive: driveText,
            OsDescription: RuntimeInformation.OSDescription);
    }

    private static int ComputeModuleScore(string modId, IReadOnlyDictionary<string, double> metrics) => modId switch
    {
        "cpu" => CpuBenchmark.ComputeScore(metrics),
        "gpu" => GpuBenchmark.ComputeScore(metrics),
        "memory" => MemoryBenchmark.ComputeScore(metrics),
        "storage" => StorageBenchmark.ComputeScore(metrics),
        "smoothness" => SmoothnessBenchmark.ComputeScore(metrics),
        _ => 0
    };

    private static BenchmarkInsight? FindTopInsight(IEnumerable<BenchmarkModuleResult> modules)
    {
        BenchmarkInsight? best = null;
        double bestAbsPct = 1.5; // at least 1.5% movement to report

        foreach (var mod in modules)
        {
            foreach (var (key, curVal) in mod.Metrics)
            {
                if (!mod.PreviousMetrics.TryGetValue(key, out double prevVal) || Math.Abs(prevVal) < 1e-9)
                    continue;
                if (!MetricCatalog.TryGetValue(key, out var info) || !info.Scored)
                    continue;

                double pctChange = ((curVal - prevVal) / Math.Abs(prevVal)) * 100.0;
                if (Math.Abs(pctChange) <= bestAbsPct)
                    continue;

                bestAbsPct = Math.Abs(pctChange);
                bool better = info.HigherIsBetter ? curVal > prevVal : curVal < prevVal;
                best = new BenchmarkInsight
                {
                    Module = mod.Label,
                    Metric = info.Label,
                    Unit = info.Unit,
                    From = prevVal,
                    To = curVal,
                    Decimals = info.Decimals,
                    Better = better
                };
            }
        }
        return best;
    }
}
