namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Agent configuration containing all settings for the remote desktop agent.
/// </summary>
public class AgentConfig
{
    /// <summary>
    /// Unique identifier for this agent node.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Private key for authentication (Ed25519).
    /// </summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>
    /// Public key for authentication (Ed25519).
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Control plane HTTP/REST API URL.
    /// </summary>
    public string ControlPlaneUrl { get; set; } = string.Empty;

    /// <summary>
    /// Enrollment key sent as X-Enrollment-Key when registering: a one-time key created in
    /// the panel (UZK-...), or the control plane's shared UZEK_ENROLLMENT_KEY. The control
    /// plane needs it only the first time; after that it knows this computer by its
    /// signature. The setup wizard asks for it; UZEK_ENROLLMENT_KEY in the environment fills
    /// it when empty.
    /// </summary>
    public string EnrollmentKey { get; set; } = string.Empty;

    /// <summary>
    /// Run the agent above normal priority. On a weak PC (Celeron J4125) other programs, a
    /// video playing in Chrome, Defender, fill the CPU to 100%; capture, encoding and mouse
    /// input then wait their turn and the remote screen stalls for seconds. The agent itself
    /// needs ~0.1 core with the GPU conversion, so it takes little from the others.
    /// </summary>
    public bool AboveNormalPriority { get; set; } = true;

    /// <summary>
    /// Control plane gRPC URL.
    /// </summary>
    public string ControlPlaneGrpcUrl { get; set; } = string.Empty;

    /// <summary>
    /// Human-readable name for this agent.
    /// </summary>
    public string NodeName { get; set; } = Environment.MachineName;

    /// <summary>
    /// Tags for ACL policy matching.
    /// </summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>
    /// Screen capture configuration.
    /// </summary>
    public CaptureConfig Capture { get; set; } = new();

    /// <summary>
    /// Input injection configuration.
    /// </summary>
    public InputConfig Input { get; set; } = new();

    /// <summary>
    /// Network configuration (STUN, DERP, ICE).
    /// </summary>
    public NetworkConfig Network { get; set; } = new();

    /// <summary>
    /// Auto-updater configuration.
    /// </summary>
    public UpdaterConfig Updater { get; set; } = new();

    /// <summary>
    /// Logging configuration.
    /// </summary>
    public LoggingConfig Logging { get; set; } = new();

    // Mesh VPN settings are in "Agent:Mesh" (UzakEkran.Agent.Mesh.MeshConfig); meshd runs the mesh.
}

/// <summary>
/// Screen capture configuration settings.
/// </summary>
public class CaptureConfig
{
    /// <summary>
    /// Target frames per second for capture. The video sender encodes at most 30 fps, so
    /// capturing faster only costs CPU (field: 60 fps capture on a Celeron).
    /// </summary>
    public int TargetFps { get; set; } = 30;

    /// <summary>
    /// The name appsettings.json has always used ("Agent:Capture:FrameRate"); it was never
    /// bound, so capture ran at 60 fps. Installed agents keep their appsettings on update,
    /// so this alias makes their existing setting take effect.
    /// </summary>
    public int? FrameRate
    {
        get => null;
        set { if (value is > 0) TargetFps = value.Value; }
    }

    /// <summary>
    /// The screen captured until a panel chooses another one: 0 is the main one, then from left to
    /// right.
    /// </summary>
    public int MonitorIndex { get; set; }

    /// <summary>
    /// Maximum bitrate in kbps.
    /// </summary>
    public int MaxBitrateKbps { get; set; } = 30000;

    /// <summary>
    /// Minimum bitrate in kbps.
    /// </summary>
    public int MinBitrateKbps { get; set; } = 500;

    /// <summary>
    /// Preferred video codec (h264, vp9, av1).
    /// </summary>
    public string PreferredCodec { get; set; } = "h264";

    /// <summary>
    /// Use hardware encoding if available.
    /// </summary>
    public bool HardwareEncoding { get; set; } = true;

    /// <summary>
    /// Capture mouse cursor.
    /// </summary>
    public bool CursorCapture { get; set; } = true;

    /// <summary>
    /// Compute the changed 16x16 blocks of every frame (<c>CapturedFrame.DirtyRegions</c>).
    /// Nothing reads them yet (the encoders take whole frames), and on a 1080p screen the
    /// comparison plus the copy of the previous frame cost a slow CPU (Celeron J4125) several
    /// milliseconds and 8 MB of garbage per frame, so it is off unless a consumer needs it.
    /// </summary>
    public bool DirtyRegionTracking { get; set; } = false;

    /// <summary>
    /// Scale the screen to the video size and convert it to NV12 on the GPU (D3D11 video
    /// processor) before reading it back. On a Celeron J4125 the CPU path cost ~20 ms of
    /// scaling, ~5 ms of colour conversion and an 8 MB readback a frame; the NV12 frame is
    /// 1.4 MB at 720p. Falls back to BGRA on the CPU when the GPU cannot do it.
    /// </summary>
    public bool GpuConversion { get; set; } = true;

    /// <summary>
    /// Height the GPU conversion scales to (keeping the aspect ratio); 0 = the screen's own
    /// size. Set from Network.MaxVideoHeight at start-up when left at 0.
    /// </summary>
    public int OutputMaxHeight { get; set; }

    /// <summary>
    /// Keyframe interval in frames.
    /// </summary>
    public int KeyframeInterval { get; set; } = 60;
}

/// <summary>
/// Input injection configuration settings.
/// </summary>
public class InputConfig
{
    /// <summary>
    /// Enable input injection.
    /// </summary>
    public bool EnableInjection { get; set; } = true;

    /// <summary>
    /// High DPI awareness.
    /// </summary>
    public bool HighDpiAware { get; set; } = true;

    /// <summary>
    /// IME (Input Method Editor) support.
    /// </summary>
    public bool ImeSupport { get; set; } = true;

    /// <summary>
    /// Maximum input queue size.
    /// </summary>
    public int MaxQueueSize { get; set; } = 1000;
}

/// <summary>
/// Network configuration settings.
/// </summary>
public class NetworkConfig
{
    /// <summary>
    /// STUN servers for NAT traversal.
    /// </summary>
    public string StunServers { get; set; } = "stun.l.google.com:19302,stun1.l.google.com:19302";

    /// <summary>
    /// ICE timeout in milliseconds.
    /// </summary>
    public int IceTimeoutMs { get; set; } = 10000;

    /// <summary>
    /// Reconnection interval in milliseconds.
    /// </summary>
    public int ReconnectIntervalMs { get; set; } = 5000;

    /// <summary>
    /// Maximum reconnection attempts.
    /// </summary>
    public int MaxReconnectAttempts { get; set; } = 10;

    /// <summary>
    /// Prefer IPv6 over IPv4.
    /// </summary>
    public bool PreferIpv6 { get; set; } = false;

    /// <summary>
    /// DERP relay servers.
    /// </summary>
    public List<string> DerpServers { get; set; } = new();

    /// <summary>
    /// Public key for authentication.
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// TURN servers configuration as JSON array of objects with urls, username, credential.
    /// Example: [{"urls": "turn:turn.example.com:3478", "username": "user", "credential": "pass"}]
    /// </summary>
    public string TurnServersJson { get; set; } = "[]";

    /// <summary>
    /// ICE transport policy: "all" (default), "relay", "nohost".
    /// </summary>
    public string IceTransportPolicy { get; set; } = "all";

    /// <summary>
    /// Offer the panel host candidates on every network interface (Tailscale, a second Wi-Fi,
    /// Ethernet), not only on the one with the default route. Without it a panel that reaches
    /// this PC only over Tailscale or across isolated Wi-Fi networks gets no video. The panel
    /// is the owner's own, behind login, so listing the PC's local addresses to it is accepted.
    /// </summary>
    public bool IceIncludeAllInterfaces { get; set; } = true;

    /// <summary>
    /// Target frame rate for video encoding. VP8 is encoded on the CPU, so the default is 30.
    /// </summary>
    public int TargetFrameRate { get; set; } = 30;

    /// <summary>
    /// Target bitrate in kbps for video encoding.
    /// </summary>
    public int TargetBitrateKbps { get; set; } = 8000;

    /// <summary>
    /// Screens taller than this many rows are scaled down before encoding (0 = never).
    /// VP8 is encoded on the CPU: 720 halves the work on a slow PC, at the cost of sharpness.
    /// </summary>
    public int MaxVideoHeight { get; set; } = 1080;

    /// <summary>
    /// Use the GPU's H.264 encoder (Intel Quick Sync, AMD, NVIDIA through Media Foundation).
    /// The agent checks it at start-up; without a working one it sends VP8.
    /// </summary>
    public bool EnableHardwareEncoding { get; set; } = true;

    /// <summary>
    /// Use Microsoft's software H.264 encoder when the PC has no GPU encoder. Off by default:
    /// on a slow CPU it is no cheaper than VP8.
    /// </summary>
    public bool AllowSoftwareH264 { get; set; }

    /// <summary>
    /// Preferred video codec: "h264" (default) sends H.264 when the agent has a working encoder
    /// and the panel's browser takes it, VP8 otherwise; "vp8" always sends VP8.
    /// </summary>
    public string PreferredCodec { get; set; } = "h264";

    /// <summary>
    /// Ask the browser to show each video frame as soon as it is decoded (RTP playout-delay
    /// header extension, min 0 max 0), instead of buffering and smoothing it for playback.
    /// Used only when the browser offers the extension. Off = the browser's own buffering.
    /// </summary>
    public bool ZeroPlayoutDelay { get; set; } = true;
}

/// <summary>
/// Auto-updater configuration settings.
/// </summary>
public class UpdaterConfig
{
    /// <summary>
    /// Update server URL.
    /// </summary>
    public string UpdateUrl { get; set; } = string.Empty;

    /// <summary>
    /// Public key for update signature verification.
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Update check interval in hours.
    /// </summary>
    public int CheckIntervalHours { get; set; } = 1;

    /// <summary>
    /// Enable automatic updates.
    /// </summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>
    /// Update channel (stable, beta, alpha, canary).
    /// </summary>
    public string Channel { get; set; } = "stable";
}

/// <summary>
/// Logging configuration settings.
/// </summary>
public class LoggingConfig
{
    /// <summary>
    /// Log level (Debug, Information, Warning, Error).
    /// </summary>
    public string Level { get; set; } = "Information";

    /// <summary>
    /// Log file path.
    /// </summary>
    public string FilePath { get; set; } = @"C:\ProgramData\UzakEkran\Logs\agent-.log";

    /// <summary>
    /// Maximum log file size in bytes.
    /// </summary>
    public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Maximum number of retained log files.
    /// </summary>
    public int MaxRetainedFiles { get; set; } = 7;
}