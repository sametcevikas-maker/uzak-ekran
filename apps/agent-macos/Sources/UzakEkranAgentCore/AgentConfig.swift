import Foundation
import Logging

public struct AgentConfig: Codable, Sendable {
    public var nodeId: String = ""
    public var privateKey: String = ""
    public var publicKey: String = ""
    public var controlPlaneUrl: String = ""
    public var controlPlaneGrpcUrl: String = ""
    public var nodeName: String = Host.current().localizedName ?? "Mac"
    public var tags: [String] = []
    public var capture: CaptureConfig = CaptureConfig()
    public var input: InputConfig = InputConfig()
    public var network: NetworkConfig = NetworkConfig()
    public var updater: UpdaterConfig = UpdaterConfig()
    public var logging: LoggingConfig = LoggingConfig()

    public init() {}
}

public struct CaptureConfig: Codable, Sendable {
    public var targetFps: Int = 60
    public var maxBitrateKbps: Int = 30000
    public var minBitrateKbps: Int = 500
    public var preferredCodec: String = "h264" // h264, vp9, av1
    public var hardwareEncoding: Bool = true
    public var cursorCapture: Bool = true
    public var dirtyRegionTracking: Bool = true
    public var keyframeInterval: Int = 60

    public init() {}
}

public struct InputConfig: Codable, Sendable {
    public var enableInjection: Bool = true
    public var highDpiAware: Bool = true
    public var imeSupport: Bool = true
    public var maxQueueSize: Int = 1000

    public init() {}
}

public struct NetworkConfig: Codable, Sendable {
    public var stunServers: String = "stun.l.google.com:19302,stun1.l.google.com:19302"
    public var iceTimeoutMs: Int = 10000
    public var reconnectIntervalMs: Int = 5000
    public var maxReconnectAttempts: Int = 10
    public var preferIpv6: Bool = false
    public var derpServers: [String] = []

    public init() {}
}

public struct UpdaterConfig: Codable, Sendable {
    public var updateUrl: String = ""
    public var publicKey: String = ""
    public var checkIntervalHours: Int = 1
    public var autoUpdate: Bool = true
    public var channel: String = "stable"

    public init() {}
}

public struct LoggingConfig: Codable, Sendable {
    public var level: String = "info"
    public var filePath: String = "/var/log/uzek-agent/agent.log"
    public var maxFileSizeBytes: Int64 = 10 * 1024 * 1024
    public var maxRetainedFiles: Int = 7

    public init() {}
}

public enum LogLevel: String, Codable, Sendable {
    case trace, debug, info, warning, error, critical

    public var swiftLogLevel: Logger.Level {
        switch self {
        case .trace: return .trace
        case .debug: return .debug
        case .info: return .info
        case .warning: return .warning
        case .error: return .error
        case .critical: return .critical
        }
    }
}