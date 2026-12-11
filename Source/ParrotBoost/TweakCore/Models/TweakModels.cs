// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ParrotTweak.Models;

public enum TweakKind
{
    Switch,
    Button,
    Wizard,
    ActionPair,
    Store,
    RemoveOnly
}

public enum RiskLevel
{
    Low,
    Medium,
    High
}

public sealed record RegistryRule(
    string KeyPath,
    string ValueName,
    string? OnValue,
    string? OffValue,
    RegistryValueKind ValueKind = RegistryValueKind.DWord);

public sealed record TweakDefinition(
    string Id,
    string Tab,
    string Section,
    string Group,
    string Title,
    string Description,
    TweakKind Kind,
    RiskLevel Risk,
    bool RequiresRestart,
    bool RequiresExplorerRestart,
    string? SecondaryAction,
    IReadOnlyList<RegistryRule> RegistryRules,
    IReadOnlyList<string> Services);

public sealed record TweakExecutionResult(
    string Id,
    bool Success,
    bool Applied,
    string Message,
    bool RequiresRestart = false,
    bool RequiresExplorerRestart = false);

public sealed class BackupStore
{
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<string, RegistryBackupEntry> RegistryValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> ServiceStartTypes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, MsiDeviceBackup> MsiDevices { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AffinityDeviceBackup> AffinityDevices { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? PreviousPowerPlanGuid { get; set; }
}

public sealed class RegistryBackupEntry
{
    public required string KeyPath { get; init; }
    public required string ValueName { get; init; }
    public bool Existed { get; init; }
    public RegistryValueKind Kind { get; init; }
    public string? SerializedValue { get; init; }
}

public sealed class MsiDeviceBackup
{
    public required string InstanceId { get; init; }
    public bool HadMsiKey { get; init; }
    public int? MsiSupported { get; init; }
    public int? DevicePriority { get; init; }
}

public sealed class AffinityDeviceBackup
{
    public required string InstanceId { get; init; }
    public bool HadAffinityKey { get; init; }
    public int? DevicePolicy { get; init; }
    public string? AssignmentSetOverrideHex { get; init; }
}
