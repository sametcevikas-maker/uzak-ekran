using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Device posture configuration and models.
/// </summary>
public class DevicePostureConfig
{
    /// <summary>
    /// Enable device posture collection.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Collection interval in seconds.
    /// </summary>
    public int CollectionIntervalSec { get; set; } = 300;

    /// <summary>
    /// Whether to send posture data to control plane.
    /// </summary>
    public bool SendToControlPlane { get; set; } = true;

    /// <summary>
    /// Required posture checks for access.
    /// </summary>
    public List<string> RequiredChecks { get; set; } = new()
    {
        "os_version",
        "disk_encryption",
        "firewall"
    };
}

/// <summary>
/// Device posture information.
/// </summary>
public class DevicePosture
{
    /// <summary>
    /// Node ID.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Timestamp of posture collection.
    /// </summary>
    public DateTime CollectedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Operating system information.
    /// </summary>
    public OsInfo Os { get; set; } = new();

    /// <summary>
    /// Disk encryption status.
    /// </summary>
    public DiskEncryptionInfo DiskEncryption { get; set; } = new();

    /// <summary>
    /// Firewall status.
    /// </summary>
    public FirewallInfo Firewall { get; set; } = new();

    /// <summary>
    /// Antivirus/EDR status.
    /// </summary>
    public AntivirusInfo Antivirus { get; set; } = new();

    /// <summary>
    /// Screen lock status.
    /// </summary>
    public ScreenLockInfo ScreenLock { get; set; } = new();

    /// <summary>
    /// Secure boot status.
    /// </summary>
    public SecureBootInfo SecureBoot { get; set; } = new();

    /// <summary>
    /// TPM status.
    /// </summary>
    public TpmInfo Tpm { get; set; } = new();

    /// <summary>
    /// Custom posture checks.
    /// </summary>
    public Dictionary<string, PostureCheckResult> CustomChecks { get; set; } = new();
}

/// <summary>
/// Operating system information.
/// </summary>
public class OsInfo
{
    /// <summary>
    /// OS name (e.g., "Windows 11 Pro").
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// OS version (e.g., "10.0.26300").
    /// </summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// OS build number.
    /// </summary>
    public string BuildNumber { get; set; } = string.Empty;

    /// <summary>
    /// Architecture (e.g., "x64", "arm64").
    /// </summary>
    public string Architecture { get; set; } = string.Empty;

    /// <summary>
    /// Whether OS is up to date.
    /// </summary>
    public bool IsUpToDate { get; set; }

    /// <summary>
    /// Last update check time.
    /// </summary>
    public DateTime? LastUpdateCheck { get; set; }

    /// <summary>
    /// Available updates count.
    /// </summary>
    public int AvailableUpdates { get; set; }
}

/// <summary>
/// Disk encryption information.
/// </summary>
public class DiskEncryptionInfo
{
    /// <summary>
    /// Whether system disk is encrypted.
    /// </summary>
    public bool SystemDiskEncrypted { get; set; }

    /// <summary>
    /// Encryption type (e.g., "BitLocker", "FileVault", "LUKS").
    /// </summary>
    public string EncryptionType { get; set; } = string.Empty;

    /// <summary>
    /// Encryption status.
    /// </summary>
    public DiskEncryptionStatus Status { get; set; }

    /// <summary>
    /// List of encrypted volumes.
    /// </summary>
    public List<EncryptedVolume> Volumes { get; set; } = new();
}

/// <summary>
/// Disk encryption status.
/// </summary>
public enum DiskEncryptionStatus
{
    /// <summary>
    /// Unknown status.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Fully encrypted.
    /// </summary>
    Encrypted = 1,

    /// <summary>
    /// Partially encrypted.
    /// </summary>
    Partial = 2,

    /// <summary>
    /// Not encrypted.
    /// </summary>
    NotEncrypted = 3,

    /// <summary>
    /// Encryption in progress.
    /// </summary>
    Encrypting = 4,

    /// <summary>
    /// Decryption in progress.
    /// </summary>
    Decrypting = 5
}

/// <summary>
/// Encrypted volume information.
/// </summary>
public class EncryptedVolume
{
    /// <summary>
    /// Volume letter/mount point.
    /// </summary>
    public string MountPoint { get; set; } = string.Empty;

    /// <summary>
    /// Whether volume is encrypted.
    /// </summary>
    public bool IsEncrypted { get; set; }

    /// <summary>
    /// Encryption type.
    /// </summary>
    public string EncryptionType { get; set; } = string.Empty;

    /// <summary>
    /// Volume size in bytes.
    /// </summary>
    public long SizeBytes { get; set; }

    /// <summary>
    /// Free space in bytes.
    /// </summary>
    public long FreeBytes { get; set; }
}

/// <summary>
/// Firewall information.
/// </summary>
public class FirewallInfo
{
    /// <summary>
    /// Whether firewall is enabled.
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Firewall profile (Domain, Private, Public).
    /// </summary>
    public Dictionary<string, FirewallProfile> Profiles { get; set; } = new();

    /// <summary>
    /// Default inbound action.
    /// </summary>
    public FirewallAction DefaultInboundAction { get; set; }

    /// <summary>
    /// Default outbound action.
    /// </summary>
    public FirewallAction DefaultOutboundAction { get; set; }

    /// <summary>
    /// Number of active rules.
    /// </summary>
    public int ActiveRuleCount { get; set; }
}

/// <summary>
/// Firewall profile.
/// </summary>
public class FirewallProfile
{
    /// <summary>
    /// Profile name (Domain, Private, Public).
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Whether profile is enabled.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Default inbound action.
    /// </summary>
    public FirewallAction DefaultInboundAction { get; set; }

    /// <summary>
    /// Default outbound action.
    /// </summary>
    public FirewallAction DefaultOutboundAction { get; set; }
}

/// <summary>
/// Firewall action.
/// </summary>
public enum FirewallAction
{
    /// <summary>
    /// Allow traffic.
    /// </summary>
    Allow = 0,

    /// <summary>
    /// Block traffic.
    /// </summary>
    Block = 1,

    /// <summary>
    /// Not configured.
    /// </summary>
    NotConfigured = 2
}

/// <summary>
/// Antivirus/EDR information.
/// </summary>
public class AntivirusInfo
{
    /// <summary>
    /// Product name.
    /// </summary>
    public string ProductName { get; set; } = string.Empty;

    /// <summary>
    /// Whether real-time protection is enabled.
    /// </summary>
    public bool RealTimeProtectionEnabled { get; set; }

    /// <summary>
    /// Whether definitions are up to date.
    /// </summary>
    public bool DefinitionsUpToDate { get; set; }

    /// <summary>
    /// Last scan time.
    /// </summary>
    public DateTime? LastScanTime { get; set; }

    /// <summary>
    /// Last definition update time.
    /// </summary>
    public DateTime? LastDefinitionUpdate { get; set; }

    /// <summary>
    /// Engine version.
    /// </summary>
    public string EngineVersion { get; set; } = string.Empty;

    /// <summary>
    /// Signature version.
    /// </summary>
    public string SignatureVersion { get; set; } = string.Empty;
}

/// <summary>
/// Screen lock information.
/// </summary>
public class ScreenLockInfo
{
    /// <summary>
    /// Whether screen lock is enabled.
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Lock timeout in seconds.
    /// </summary>
    public int LockTimeoutSeconds { get; set; }

    /// <summary>
    /// Whether screen is currently locked.
    /// </summary>
    public bool IsCurrentlyLocked { get; set; }
}

/// <summary>
/// Secure boot information.
/// </summary>
public class SecureBootInfo
{
    /// <summary>
    /// Whether secure boot is enabled.
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Secure boot state.
    /// </summary>
    public SecureBootState State { get; set; }
}

/// <summary>
/// Secure boot state.
/// </summary>
public enum SecureBootState
{
    /// <summary>
    /// Unknown.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Enabled.
    /// </summary>
    Enabled = 1,

    /// <summary>
    /// Disabled.
    /// </summary>
    Disabled = 2,

    /// <summary>
    /// Unsupported hardware.
    /// </summary>
    Unsupported = 3
}

/// <summary>
/// TPM information.
/// </summary>
public class TpmInfo
{
    /// <summary>
    /// Whether TPM is present.
    /// </summary>
    public bool IsPresent { get; set; }

    /// <summary>
    /// TPM version (e.g., "2.0").
    /// </summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// Manufacturer ID.
    /// </summary>
    public string ManufacturerId { get; set; } = string.Empty;

    /// <summary>
    /// Whether TPM is ready for use.
    /// </summary>
    public bool IsReady { get; set; }
}

/// <summary>
/// Posture check result.
/// </summary>
public class PostureCheckResult
{
    /// <summary>
    /// Check name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Whether check passed.
    /// </summary>
    public bool Passed { get; set; }

    /// <summary>
    /// Check value.
    /// </summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>
    /// Check severity.
    /// </summary>
    public PostureSeverity Severity { get; set; }

    /// <summary>
    /// Check description.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Remediation instructions.
    /// </summary>
    public string? Remediation { get; set; }
}

/// <summary>
/// Posture check severity.
/// </summary>
public enum PostureSeverity
{
    /// <summary>
    /// Informational.
    /// </summary>
    Info = 0,

    /// <summary>
    /// Warning.
    /// </summary>
    Warning = 1,

    /// <summary>
    /// Critical - blocks access.
    /// </summary>
    Critical = 2
}