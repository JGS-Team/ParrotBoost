// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.Win32;
using ParrotTweak.Models;

namespace ParrotTweak.Optimization;

public sealed class BackupManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Lock _sync = new();
    private readonly string _backupFilePath;
    private BackupStore _store;

    public BackupManager(string? baseDirectory = null)
    {
        string root = baseDirectory ?? AppContext.BaseDirectory;
        string dir = Path.Combine(root, "backups");
        Directory.CreateDirectory(dir);
        _backupFilePath = Path.Combine(dir, "original-state.json");
        _store = Load();
    }

    public string BackupFilePath => _backupFilePath;

    public bool HasAnyBackup
    {
        get
        {
            using (_sync.EnterScope())
            {
                return _store.RegistryValues.Count > 0
                    || _store.ServiceStartTypes.Count > 0
                    || _store.MsiDevices.Count > 0
                    || _store.AffinityDevices.Count > 0;
            }
        }
    }

    public BackupStore GetSnapshotCopy()
    {
        using (_sync.EnterScope())
        {
            string json = JsonSerializer.Serialize(_store, JsonOptions);
            return JsonSerializer.Deserialize<BackupStore>(json, JsonOptions) ?? new BackupStore();
        }
    }

    public void RecordOriginalRegistryValue(string fullKeyPath, string valueName)
    {
        using (_sync.EnterScope())
        {
            string id = $"{fullKeyPath}::{valueName}";
            if (_store.RegistryValues.ContainsKey(id))
                return;

            var (hive, subKeyPath) = SplitHive(fullKeyPath);
            using var key = hive.OpenSubKey(subKeyPath, writable: false);
            if (key is null)
            {
                _store.RegistryValues[id] = new RegistryBackupEntry
                {
                    KeyPath = fullKeyPath,
                    ValueName = valueName,
                    Existed = false,
                    Kind = RegistryValueKind.Unknown,
                    SerializedValue = null
                };
            }
            else
            {
                object? val = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (val is null)
                {
                    _store.RegistryValues[id] = new RegistryBackupEntry
                    {
                        KeyPath = fullKeyPath,
                        ValueName = valueName,
                        Existed = false,
                        Kind = RegistryValueKind.Unknown,
                        SerializedValue = null
                    };
                }
                else
                {
                    RegistryValueKind kind = key.GetValueKind(valueName);
                    string serialized = val switch
                    {
                        byte[] bytes => Convert.ToBase64String(bytes),
                        string[] arr => string.Join("\n", arr),
                        _ => Convert.ToString(val, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
                    };
                    _store.RegistryValues[id] = new RegistryBackupEntry
                    {
                        KeyPath = fullKeyPath,
                        ValueName = valueName,
                        Existed = true,
                        Kind = kind,
                        SerializedValue = serialized
                    };
                }
            }
            SaveLocked();
        }
    }

    public bool TryRestoreOriginalRegistryValue(string fullKeyPath, string valueName)
    {
        RegistryBackupEntry? entry;
        using (_sync.EnterScope())
        {
            string id = $"{fullKeyPath}::{valueName}";
            if (!_store.RegistryValues.TryGetValue(id, out entry))
                return false;
        }

        var (hive, subKeyPath) = SplitHive(entry.KeyPath);
        if (!entry.Existed)
        {
            using var key = hive.OpenSubKey(subKeyPath, writable: true);
            key?.DeleteValue(entry.ValueName, throwOnMissingValue: false);
            return true;
        }

        using var writeKey = hive.CreateSubKey(subKeyPath, writable: true);
        if (writeKey is null)
            return false;

        object restored = entry.Kind switch
        {
            RegistryValueKind.DWord => int.Parse(entry.SerializedValue ?? "0", System.Globalization.CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(entry.SerializedValue ?? "0", System.Globalization.CultureInfo.InvariantCulture),
            RegistryValueKind.Binary => Convert.FromBase64String(entry.SerializedValue ?? string.Empty),
            RegistryValueKind.MultiString => (entry.SerializedValue ?? string.Empty).Split('\n'),
            _ => entry.SerializedValue ?? string.Empty
        };
        writeKey.SetValue(entry.ValueName, restored, entry.Kind);
        return true;
    }

    public void RecordServiceStartType(string serviceName, int startType)
    {
        using (_sync.EnterScope())
        {
            if (_store.ServiceStartTypes.ContainsKey(serviceName))
                return;
            _store.ServiceStartTypes[serviceName] = startType;
            SaveLocked();
        }
    }

    public bool TryGetOriginalServiceStartType(string serviceName, out int startType)
    {
        using (_sync.EnterScope())
        {
            return _store.ServiceStartTypes.TryGetValue(serviceName, out startType);
        }
    }

    public void RecordMsiBackup(MsiDeviceBackup backup)
    {
        using (_sync.EnterScope())
        {
            if (_store.MsiDevices.ContainsKey(backup.InstanceId))
                return;
            _store.MsiDevices[backup.InstanceId] = backup;
            SaveLocked();
        }
    }

    public void RecordAffinityBackup(AffinityDeviceBackup backup)
    {
        using (_sync.EnterScope())
        {
            if (_store.AffinityDevices.ContainsKey(backup.InstanceId))
                return;
            _store.AffinityDevices[backup.InstanceId] = backup;
            SaveLocked();
        }
    }

    public void RecordPreviousPowerPlan(string guid)
    {
        using (_sync.EnterScope())
        {
            if (!string.IsNullOrWhiteSpace(_store.PreviousPowerPlanGuid))
                return;
            _store.PreviousPowerPlanGuid = guid;
            SaveLocked();
        }
    }

    public int RevertAllRecordedChanges(ServiceOptimizer serviceOptimizer)
    {
        int restored = 0;
        BackupStore snapshot = GetSnapshotCopy();

        foreach (var entry in snapshot.RegistryValues.Values)
        {
            try
            {
                if (TryRestoreOriginalRegistryValue(entry.KeyPath, entry.ValueName))
                    restored++;
            }
            catch { }
        }

        foreach (var (svc, startType) in snapshot.ServiceStartTypes)
        {
            try
            {
                if (serviceOptimizer.SetStartType(svc, (uint)startType, stopIfDisabled: false).Success)
                    restored++;
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(snapshot.PreviousPowerPlanGuid))
        {
            ProcessRunner.Run("powercfg.exe", $"/setactive {snapshot.PreviousPowerPlanGuid}");
        }

        return restored;
    }

    public static (bool Success, string Message) CreateSystemRestorePoint(string description = "ParrotBoost Snapshot")
    {
        if (!ProcessRunner.IsAdministrator())
            return (false, "Administrator privileges are required to create a Windows Restore Point.");

        string safeDesc = description.Replace("'", "''");
        string ps = $$"""
            $ErrorActionPreference = 'Stop'
            $k = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
            $prev = (Get-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue).SystemRestorePointCreationFrequency
            Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value 0 -Type DWord -ErrorAction SilentlyContinue
            try {
                foreach ($svc in 'VSS','swprv','SDRSVC') {
                    $s = Get-Service -Name $svc -ErrorAction SilentlyContinue
                    if ($s -and $s.StartType -eq 'Disabled') { Set-Service -Name $svc -StartupType Manual -ErrorAction SilentlyContinue }
                }
                Enable-ComputerRestore -Drive "$env:SystemDrive\" -ErrorAction SilentlyContinue
                Checkpoint-Computer -Description '{{safeDesc}}' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop
                Write-Output 'Restore point created successfully.'
            } finally {
                if ($null -eq $prev) { Remove-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue }
                else { Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value $prev -Type DWord -ErrorAction SilentlyContinue }
            }
            """;

        var res = ProcessRunner.RunPowerShell(ps, 120_000);
        return (res.IsSuccess, res.IsSuccess ? $"Restore point '{description}' created." : $"Restore point failed: {res.Combined}");
    }

    public static (RegistryKey Hive, string SubKeyPath) SplitHive(string fullKeyPath)
    {
        string normalized = fullKeyPath.Replace('/', '\\').TrimStart('\\');
        int slash = normalized.IndexOf('\\');
        string root = slash < 0 ? normalized : normalized[..slash];
        string sub = slash < 0 ? string.Empty : normalized[(slash + 1)..];

        RegistryKey hive = root.ToUpperInvariant() switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => Registry.CurrentUser,
            "HKCR" or "HKEY_CLASSES_ROOT" => Registry.ClassesRoot,
            "HKU" or "HKEY_USERS" => Registry.Users,
            _ => throw new ArgumentException($"Unsupported registry hive: {root}")
        };
        return (hive, sub);
    }

    private BackupStore Load()
    {
        try
        {
            if (File.Exists(_backupFilePath))
                return JsonSerializer.Deserialize<BackupStore>(File.ReadAllText(_backupFilePath), JsonOptions) ?? new BackupStore();
        }
        catch { }
        return new BackupStore();
    }

    private void SaveLocked()
    {
        _store.UpdatedAt = DateTimeOffset.UtcNow;
        File.WriteAllText(_backupFilePath, JsonSerializer.Serialize(_store, JsonOptions));
    }
}
