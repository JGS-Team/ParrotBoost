// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace ParrotTweak.Models;

public enum BenchmarkMode
{
    Full,
    Cpu,
    Gpu,
    Memory,
    Storage,
    Smoothness
}

public sealed record BenchmarkMetricInfo(
    string Key,
    string Label,
    string Unit,
    int Decimals,
    bool HigherIsBetter,
    bool Scored = true);

public sealed record HardwareSummary(
    string Cpu,
    int PhysicalCores,
    int LogicalProcessors,
    string Gpu,
    double RamGb,
    string SystemDrive,
    string OsDescription);

public sealed class BenchmarkModuleResult
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public int Score { get; set; }
    public int PreviousScore { get; set; }
    public double DeltaPercent { get; set; }
    public double SpreadPercent { get; set; }
    public string? Error { get; set; }
    public Dictionary<string, double> Metrics { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> PreviousMetrics { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class BenchmarkInsight
{
    public required string Module { get; init; }
    public required string Metric { get; init; }
    public required string Unit { get; init; }
    public double From { get; init; }
    public double To { get; init; }
    public int Decimals { get; init; }
    public bool Better { get; init; }
}

public sealed class BenchmarkRunResult
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public required string Mode { get; init; }
    public int OverallScore { get; set; }
    public int PreviousOverallScore { get; set; }
    public double OverallDeltaPercent { get; set; }
    public bool OverallComplete { get; set; } = true;
    public bool Stable { get; set; } = true;
    public double MaxSpreadPercent { get; set; }
    public required HardwareSummary Hardware { get; init; }
    public List<BenchmarkModuleResult> Modules { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public BenchmarkInsight? TopInsight { get; set; }
}
