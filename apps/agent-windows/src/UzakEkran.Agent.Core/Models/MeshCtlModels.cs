using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// MeshCtl configuration for SSH and kubectl integration.
/// </summary>
public class MeshCtlConfig
{
    /// <summary>
    /// Enable SSH integration.
    /// </summary>
    public bool EnableSsh { get; set; } = true;

    /// <summary>
    /// Enable kubectl integration.
    /// </summary>
    public bool EnableKubectl { get; set; } = true;

    /// <summary>
    /// SSH configuration.
    /// </summary>
    public SshConfig Ssh { get; set; } = new();

    /// <summary>
    /// kubectl configuration.
    /// </summary>
    public KubectlConfig Kubectl { get; set; } = new();

    /// <summary>
    /// Default user for SSH connections.
    /// </summary>
    public string DefaultSshUser { get; set; } = "ubuntu";

    /// <summary>
    /// SSH key path (private key for authentication).
    /// </summary>
    public string? SshKeyPath { get; set; }

    /// <summary>
    /// Known hosts file path.
    /// </summary>
    public string? KnownHostsPath { get; set; }
}

/// <summary>
/// SSH integration configuration.
/// </summary>
public class SshConfig
{
    /// <summary>
    /// Enable SSH server on this node (allow incoming SSH via mesh).
    /// </summary>
    public bool EnableSshServer { get; set; } = false;

    /// <summary>
    /// SSH server port (on the mesh interface).
    /// </summary>
    public int SshServerPort { get; set; } = 2222;

    /// <summary>
    /// Allowed SSH client peer IDs (empty = all authenticated peers).
    /// </summary>
    public List<string> AllowedClientPeerIds { get; set; } = new();

    /// <summary>
    /// Require key-based authentication.
    /// </summary>
    public bool RequireKeyAuth { get; set; } = true;

    /// <summary>
    /// Allow password authentication.
    /// </summary>
    public bool AllowPasswordAuth { get; set; } = false;

    /// <summary>
    /// SSH banner message.
    /// </summary>
    public string? Banner { get; set; }

    /// <summary>
    /// Maximum concurrent SSH sessions.
    /// </summary>
    public int MaxSessions { get; set; } = 10;

    /// <summary>
    /// Session timeout in minutes.
    /// </summary>
    public int SessionTimeoutMinutes { get; set; } = 60;
}

/// <summary>
/// kubectl integration configuration.
/// </summary>
public class KubectlConfig
{
    /// <summary>
    /// Enable kubectl proxy on this node.
    /// </summary>
    public bool EnableKubectlProxy { get; set; } = false;

    /// <summary>
    /// kubectl proxy port (on the mesh interface).
    /// </summary>
    public int KubectlProxyPort { get; set; } = 8001;

    /// <summary>
    /// Kubernetes context to use.
    /// </summary>
    public string? KubeContext { get; set; }

    /// <summary>
    /// Kubeconfig file path.
    /// </summary>
    public string? KubeconfigPath { get; set; }

    /// <summary>
    /// Allowed namespaces (empty = all).
    /// </summary>
    public List<string> AllowedNamespaces { get; set; } = new();

    /// <summary>
    /// Impersonate user for kubectl commands.
    /// </summary>
    public string? ImpersonateUser { get; set; }

    /// <summary>
    /// Impersonate groups for kubectl commands.
    /// </summary>
    public List<string> ImpersonateGroups { get; set; } = new();

    /// <summary>
    /// Certificate authority file for TLS.
    /// </summary>
    public string? CaFile { get; set; }

    /// <summary>
    /// Client certificate file for TLS.
    /// </summary>
    public string? CertFile { get; set; }

    /// <summary>
    /// Client key file for TLS.
    /// </summary>
    public string? KeyFile { get; set; }
}

/// <summary>
/// SSH session information.
/// </summary>
public class SshSession
{
    /// <summary>
    /// Unique session ID.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Target peer node ID.
    /// </summary>
    public string TargetPeerId { get; set; } = string.Empty;

    /// <summary>
    /// Source peer node ID (client).
    /// </summary>
    public string SourcePeerId { get; set; } = string.Empty;

    /// <summary>
    /// SSH username.
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Target host (mesh IP or hostname).
    /// </summary>
    public string TargetHost { get; set; } = string.Empty;

    /// <summary>
    /// Target port.
    /// </summary>
    public int TargetPort { get; set; } = 22;

    /// <summary>
    /// Session state.
    /// </summary>
    public SshSessionState State { get; set; }

    /// <summary>
    /// Session start time.
    /// </summary>
    public DateTime StartTime { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Session end time (if ended).
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Bytes sent.
    /// </summary>
    public long BytesSent { get; set; }

    /// <summary>
    /// Bytes received.
    /// </summary>
    public long BytesReceived { get; set; }

    /// <summary>
    /// Exit code (if session ended).
    /// </summary>
    public int? ExitCode { get; set; }

    /// <summary>
    /// Error message (if any).
    /// </summary>
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// SSH session state.
/// </summary>
public enum SshSessionState
{
    /// <summary>
    /// Session is being established.
    /// </summary>
    Connecting = 0,

    /// <summary>
    /// Session is active.
    /// </summary>
    Active = 1,

    /// <summary>
    /// Session is being terminated.
    /// </summary>
    Terminating = 2,

    /// <summary>
    /// Session has ended.
    /// </summary>
    Ended = 3,

    /// <summary>
    /// Session failed.
    /// </summary>
    Failed = 4
}

/// <summary>
/// kubectl proxy session information.
/// </summary>
public class KubectlSession
{
    /// <summary>
    /// Unique session ID.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Source peer node ID (client).
    /// </summary>
    public string SourcePeerId { get; set; } = string.Empty;

    /// <summary>
    /// Kubernetes API server endpoint.
    /// </summary>
    public string ApiServer { get; set; } = string.Empty;

    /// <summary>
    /// Session state.
    /// </summary>
    public KubectlSessionState State { get; set; }

    /// <summary>
    /// Session start time.
    /// </summary>
    public DateTime StartTime { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Session end time (if ended).
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Request count.
    /// </summary>
    public long RequestCount { get; set; }

    /// <summary>
    /// Bytes sent.
    /// </summary>
    public long BytesSent { get; set; }

    /// <summary>
    /// Bytes received.
    /// </summary>
    public long BytesReceived { get; set; }

    /// <summary>
    /// Error message (if any).
    /// </summary>
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// kubectl session state.
/// </summary>
public enum KubectlSessionState
{
    /// <summary>
    /// Session is being established.
    /// </summary>
    Connecting = 0,

    /// <summary>
    /// Session is active.
    /// </summary>
    Active = 1,

    /// <summary>
    /// Session is being terminated.
    /// </summary>
    Terminating = 2,

    /// <summary>
    /// Session has ended.
    /// </summary>
    Ended = 3,

    /// <summary>
    /// Session failed.
    /// </summary>
    Failed = 4
}

/// <summary>
/// MeshCtl command message for WebRTC data channel.
/// </summary>
public class MeshCtlMessage
{
    /// <summary>
    /// Message type.
    /// </summary>
    public MeshCtlMessageType Type { get; set; }

    /// <summary>
    /// Request ID for correlation.
    /// </summary>
    public string RequestId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// SSH session ID.
    /// </summary>
    public string? SshSessionId { get; set; }

    /// <summary>
    /// kubectl session ID.
    /// </summary>
    public string? KubectlSessionId { get; set; }

    /// <summary>
    /// Payload data.
    /// </summary>
    public byte[]? Payload { get; set; }

    /// <summary>
    /// Error message.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Timestamp.
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// MeshCtl message types.
/// </summary>
public enum MeshCtlMessageType : byte
{
    // SSH messages
    SshConnect = 0x10,
    SshData = 0x11,
    SshDisconnect = 0x12,
    SshResize = 0x13,
    SshSignal = 0x14,

    // kubectl messages
    KubectlConnect = 0x20,
    KubectlRequest = 0x21,
    KubectlResponse = 0x22,
    KubectlDisconnect = 0x23,

    // Generic
    Error = 0xFF
}