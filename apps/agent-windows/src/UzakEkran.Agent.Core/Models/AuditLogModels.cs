using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Audit log configuration.
/// </summary>
public class AuditLogConfig
{
    /// <summary>
    /// Enable audit logging.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Log directory.
    /// </summary>
    public string LogDirectory { get; set; } = @"C:\ProgramData\UzakEkran\AuditLogs";

    /// <summary>
    /// Maximum log file size in MB.
    /// </summary>
    public int MaxFileSizeMb { get; set; } = 100;

    /// <summary>
    /// Maximum number of log files to retain.
    /// </summary>
    public int MaxFiles { get; set; } = 100;

    /// <summary>
    /// Log retention in days.
    /// </summary>
    public int RetentionDays { get; set; } = 90;

    /// <summary>
    /// Enable tamper-proof signing (sigstore/cosign).
    /// </summary>
    public bool EnableSigning { get; set; } = true;

    /// <summary>
    /// Signing key path (cosign private key).
    /// </summary>
    public string? SigningKeyPath { get; set; }

    /// <summary>
    /// Enable SIEM export.
    /// </summary>
    public bool EnableSiemExport { get; set; } = false;

    /// <summary>
    /// SIEM export endpoint (e.g., Splunk HEC, Elasticsearch, Syslog).
    /// </summary>
    public string? SiemEndpoint { get; set; }

    /// <summary>
    /// SIEM export format (json, cef, leef).
    /// </summary>
    public string SiemFormat { get; set; } = "json";

    /// <summary>
    /// SIEM export batch size.
    /// </summary>
    public int SiemBatchSize { get; set; } = 1000;

    /// <summary>
    /// SIEM export interval in seconds.
    /// </summary>
    public int SiemIntervalSec { get; set; } = 60;

    /// <summary>
    /// Event types to audit.
    /// </summary>
    public List<AuditEventType> EventTypes { get; set; } = Enum.GetValues<AuditEventType>().ToList();
}

/// <summary>
/// Audit event types.
/// </summary>
public enum AuditEventType
{
    /// <summary>
    /// User authentication.
    /// </summary>
    Authentication = 0,

    /// <summary>
    /// Authorization/access control.
    /// </summary>
    Authorization = 1,

    /// <summary>
    /// Session start/end.
    /// </summary>
    Session = 2,

    /// <summary>
    /// File transfer.
    /// </summary>
    FileTransfer = 3,

    /// <summary>
    /// Clipboard access.
    /// </summary>
    Clipboard = 4,

    /// <summary>
    /// Print job.
    /// </summary>
    Print = 5,

    /// <summary>
    /// SSH session.
    /// </summary>
    Ssh = 6,

    /// <summary>
    /// kubectl command.
    /// </summary>
    Kubectl = 7,

    /// <summary>
    /// Configuration change.
    /// </summary>
    ConfigChange = 8,

    /// <summary>
    /// Network connection.
    /// </summary>
    NetworkConnection = 9,

    /// <summary>
    /// Device posture check.
    /// </summary>
    DevicePosture = 10,

    /// <summary>
    /// Key rotation.
    /// </summary>
    KeyRotation = 11,

    /// <summary>
    /// Administrative action.
    /// </summary>
    AdminAction = 12,

    /// <summary>
    /// Security event.
    /// </summary>
    Security = 13
}

/// <summary>
/// Audit log entry.
/// </summary>
public class AuditLogEntry
{
    /// <summary>
    /// Unique event ID.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Event timestamp (UTC).
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Event type.
    /// </summary>
    public AuditEventType EventType { get; set; }

    /// <summary>
    /// Event severity.
    /// </summary>
    public AuditSeverity Severity { get; set; }

    /// <summary>
    /// Node ID that generated the event.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// User identity.
    /// </summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>
    /// Peer node ID (if applicable).
    /// </summary>
    public string? PeerId { get; set; }

    /// <summary>
    /// Session ID (if applicable).
    /// </summary>
    public string? SessionId { get; set; }

    /// <summary>
    /// Event action/operation.
    /// </summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// Event outcome.
    /// </summary>
    public AuditOutcome Outcome { get; set; }

    /// <summary>
    /// Event details (structured data).
    /// </summary>
    public Dictionary<string, object> Details { get; set; } = new();

    /// <summary>
    /// Source IP address.
    /// </summary>
    public string? SourceIp { get; set; }

    /// <summary>
    /// Destination IP address.
    /// </summary>
    public string? DestinationIp { get; set; }

    /// <summary>
    /// Resource affected.
    /// </summary>
    public string? Resource { get; set; }

    /// <summary>
    /// Error message (if outcome is failure).
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Cryptographic signature for tamper-proof verification.
    /// </summary>
    public string? Signature { get; set; }

    /// <summary>
    /// Signature algorithm (e.g., "Ed25519", "ECDSA-P256").
    /// </summary>
    public string? SignatureAlgorithm { get; set; }

    /// <summary>
    /// Public key used for verification (Base64).
    /// </summary>
    public string? VerificationKey { get; set; }
}

/// <summary>
/// Audit event severity.
/// </summary>
public enum AuditSeverity
{
    /// <summary>
    /// Debug information.
    /// </summary>
    Debug = 0,

    /// <summary>
    /// Informational.
    /// </summary>
    Info = 1,

    /// <summary>
    /// Warning.
    /// </summary>
    Warning = 2,

    /// <summary>
    /// Error.
    /// </summary>
    Error = 3,

    /// <summary>
    /// Critical security event.
    /// </summary>
    Critical = 4
}

/// <summary>
/// Audit event outcome.
/// </summary>
public enum AuditOutcome
{
    /// <summary>
    /// Success.
    /// </summary>
    Success = 0,

    /// <summary>
    /// Failure.
    /// </summary>
    Failure = 1,

    /// <summary>
    /// Partial success.
    /// </summary>
    Partial = 2,

    /// <summary>
    /// Pending/unknown.
    /// </summary>
    Pending = 3
}

/// <summary>
/// Audit log query parameters.
/// </summary>
public class AuditLogQuery
{
    /// <summary>
    /// Start time (UTC).
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// End time (UTC).
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Filter by event types.
    /// </summary>
    public List<AuditEventType> EventTypes { get; set; } = new();

    /// <summary>
    /// Filter by node ID.
    /// </summary>
    public string? NodeId { get; set; }

    /// <summary>
    /// Filter by user ID.
    /// </summary>
    public string? UserId { get; set; }

    /// <summary>
    /// Filter by peer ID.
    /// </summary>
    public string? PeerId { get; set; }

    /// <summary>
    /// Filter by session ID.
    /// </summary>
    public string? SessionId { get; set; }

    /// <summary>
    /// Filter by severity.
    /// </summary>
    public AuditSeverity? MinSeverity { get; set; }

    /// <summary>
    /// Filter by outcome.
    /// </summary>
    public AuditOutcome? Outcome { get; set; }

    /// <summary>
    /// Maximum results to return.
    /// </summary>
    public int Limit { get; set; } = 1000;

    /// <summary>
    /// Offset for pagination.
    /// </summary>
    public int Offset { get; set; } = 0;

    /// <summary>
    /// Sort order.
    /// </summary>
    public string SortOrder { get; set; } = "desc"; // "asc" or "desc"
}

/// <summary>
/// Audit log export format.
/// </summary>
public enum AuditExportFormat
{
    /// <summary>
    /// JSON Lines format.
    /// </summary>
    JsonLines = 0,

    /// <summary>
    /// JSON array format.
    /// </summary>
    JsonArray = 1,

    /// <summary>
    /// CEF (Common Event Format).
    /// </summary>
    Cef = 2,

    /// <summary>
    /// LEEF (Log Event Extended Format).
    /// </summary>
    Leef = 3,

    /// <summary>
    /// Syslog RFC 5424.
    /// </summary>
    Syslog = 4,

    /// <summary>
    /// CSV format.
    /// </summary>
    Csv = 5
}

/// <summary>
/// SIEM export configuration.
/// </summary>
public class SiemExportConfig
{
    /// <summary>
    /// Export destination type.
    /// </summary>
    public SiemDestinationType DestinationType { get; set; }

    /// <summary>
    /// Destination endpoint URL.
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Authentication token/API key.
    /// </summary>
    public string? AuthToken { get; set; }

    /// <summary>
    /// Additional headers.
    /// </summary>
    public Dictionary<string, string> Headers { get; set; } = new();

    /// <summary>
    /// Export format.
    /// </summary>
    public AuditExportFormat Format { get; set; } = AuditExportFormat.JsonLines;

    /// <summary>
    /// Batch size.
    /// </summary>
    public int BatchSize { get; set; } = 1000;

    /// <summary>
    /// Flush interval in seconds.
    /// </summary>
    public int FlushIntervalSec { get; set; } = 60;

    /// <summary>
    /// Enable TLS.
    /// </summary>
    public bool UseTls { get; set; } = true;

    /// <summary>
    /// CA certificate for TLS verification.
    /// </summary>
    public string? CaCertPath { get; set; }

    /// <summary>
    /// Client certificate for mTLS.
    /// </summary>
    public string? ClientCertPath { get; set; }

    /// <summary>
    /// Client key for mTLS.
    /// </summary>
    public string? ClientKeyPath { get; set; }
}

/// <summary>
/// SIEM destination type.
/// </summary>
public enum SiemDestinationType
{
    /// <summary>
    /// HTTP/HTTPS endpoint (Splunk HEC, Elasticsearch, etc.).
    /// </summary>
    Http = 0,

    /// <summary>
    /// Syslog (UDP/TCP).
    /// </summary>
    Syslog = 1,

    /// <summary>
    /// Kafka topic.
    /// </summary>
    Kafka = 2,

    /// <summary>
    /// File output.
    /// </summary>
    File = 3
}