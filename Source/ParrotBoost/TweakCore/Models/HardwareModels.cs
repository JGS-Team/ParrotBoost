// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace ParrotTweak.Models;

public sealed record CpuCatalogEntry(
    string Vendor,
    string Model,
    string Architecture,
    int PhysicalCores,
    int LogicalCpus,
    bool Smt,
    bool Hybrid,
    int Ccd);

public sealed record PowerSettingEntry(
    string SubgroupKey,
    string SettingGuid,
    int? AcValue,
    int? DcValue,
    string Label);

public sealed record PowerProfileDefinition(
    string Id,
    string? Extends,
    string Name,
    string Description,
    bool IsPreset,
    IReadOnlyList<PowerSettingEntry> Settings,
    IReadOnlyDictionary<string, IReadOnlyList<PowerSettingEntry>> IdleModes);

public sealed record BloatwareAppxEntry(
    string PackageName,
    string DisplayName,
    string Category,
    string Detail,
    bool Caution);

public sealed record BloatwareWin32Entry(
    string NamePrefix,
    string Category,
    string Detail,
    bool Caution);

public sealed record OemVendorPrefix(
    string Prefix,
    string Vendor);

public sealed record AppOptimizerTarget(
    string AppId,
    string Title,
    string Summary,
    IReadOnlyList<string> DetectNames,
    IReadOnlyList<string> CachePaths,
    IReadOnlyList<string> LinkedTweakIds);

public sealed record MsiDeviceInfo(
    string InstanceId,
    string FriendlyName,
    string Category,
    bool MsiSupported,
    int Priority,
    bool HasMsiCapability);

public sealed record NetworkAdapterOptimizationInfo(
    string Name,
    string Description,
    string InterfaceGuid,
    string Status,
    string LinkSpeed,
    bool RssSupported,
    bool RssEnabled,
    int RssMaxProcessors,
    bool InterruptModerationSupported,
    string InterruptModerationValue);

public sealed record TimerResolutionStatus(
    int Minimum100Ns,
    int Maximum100Ns,
    int Current100Ns,
    double CurrentMs,
    double FinestMs,
    double CoarsestMs,
    double MeasuredSleep1AvgMs,
    double MeasuredSleep1P99Ms);
