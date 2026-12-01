import Foundation
import ScreenCaptureKit
import CoreMedia
import CoreVideo
import VideoToolbox
import Logging
import UzakEkranAgentCore

/// Protocol for screen capturers
public protocol Capturer: Actor {
    var onFrameCaptured: (@Sendable (CapturedFrame) async -> Void)? { get set }
    var isCapturing: Bool { get }
    func start(configuration: SCStreamConfiguration?) async throws
    func stop() async
}

/// Represents a captured frame
public struct CapturedFrame: Sendable {
    public let pixelBuffer: CVPixelBuffer
    public let width: Int
    public let height: Int
    public let timestamp: Date
    public let frameNumber: UInt64
    public let dirtyRegions: [CGRect]

    public init(
        pixelBuffer: CVPixelBuffer,
        width: Int,
        height: Int,
        timestamp: Date = Date(),
        frameNumber: UInt64 = 0,
        dirtyRegions: [CGRect] = []
    ) {
        self.pixelBuffer = pixelBuffer
        self.width = width
        self.height = height
        self.timestamp = timestamp
        self.frameNumber = frameNumber
        self.dirtyRegions = dirtyRegions
    }
}

/// ScreenCaptureKit-based capturer for macOS 12.3+
public actor ScreenCapturer: Capturer {
    public var onFrameCaptured: (@Sendable (CapturedFrame) async -> Void)?
    public private(set) var isCapturing: Bool = false

    private let logger: Logger
    private let config: CaptureConfig
    private var stream: SCStream?
    private var streamOutput: StreamOutput?
    private var frameCount: UInt64 = 0
    private var lastFrameTime: Date = Date()

    public init(config: CaptureConfig, logger: Logger) {
        self.config = config
        self.logger = logger
    }

    public func start(configuration: SCStreamConfiguration? = nil) async throws {
        guard !isCapturing else {
            logger.warning("Already capturing")
            return
        }

        // Get available displays
        let availableContent = try await SCShareableContent.current
        guard let display = availableContent.displays.first else {
            throw CaptureError.noDisplayFound
        }

        logger.info("Starting screen capture on display: \(display.displayID) (\(display.width)x\(display.height))")

        // Create stream configuration
        let streamConfig = configuration ?? createDefaultConfiguration(for: display)

        // Create content filter for the display
        let filter = SCContentFilter(display: display, excludingWindows: [])

        // Create stream output handler
        let output = StreamOutput(capturer: self)
        self.streamOutput = output

        // Create and start stream
        let stream = SCStream(filter: filter, configuration: streamConfig, delegate: nil)
        self.stream = stream

        try stream.addStreamOutput(output, type: .screen, sampleHandlerQueue: DispatchQueue(label: "com.uzek.agent.capture", qos: .userInitiated))

        try await stream.startCapture()
        self.isCapturing = true

        logger.info("Screen capture started successfully")
    }

    public func stop() async {
        guard isCapturing else { return }

        logger.info("Stopping screen capture")

        do {
            try await stream?.stopCapture()
        } catch {
            logger.error("Error stopping capture: \(error)")
        }

        stream?.removeStreamOutput(streamOutput!, type: .screen)
        stream = nil
        streamOutput = nil
        isCapturing = false

        logger.info("Screen capture stopped")
    }

    private func createDefaultConfiguration(for display: SCDisplay) -> SCStreamConfiguration {
        let config = SCStreamConfiguration()
        config.width = display.width
        config.height = display.height
        config.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(config.targetFps))
        config.queueDepth = 5
        config.showsCursor = config.cursorCapture
        config.capturesAudio = false
        config.excludesCurrentProcessWindow = true
        config.pixelFormat = kCVPixelFormatType_32BGRA

        return config
    }

    fileprivate func handleSampleBuffer(_ sampleBuffer: CMSampleBuffer) {
        guard let pixelBuffer = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }

        let frameNumber = frameCount
        frameCount += 1

        let width = CVPixelBufferGetWidth(pixelBuffer)
        let height = CVPixelBufferGetHeight(pixelBuffer)

        // Retain the pixel buffer for async processing
        CVPixelBufferRetain(pixelBuffer)

        let frame = CapturedFrame(
            pixelBuffer: pixelBuffer,
            width: width,
            height: height,
            timestamp: Date(),
            frameNumber: frameNumber,
            dirtyRegions: [] // TODO: Implement dirty region detection
        )

        Task {
            await onFrameCaptured?(frame)
            CVPixelBufferRelease(pixelBuffer)
        }
    }
}

/// Stream output handler for SCStream
private class StreamOutput: NSObject, SCStreamOutput {
    weak var capturer: ScreenCapturer?

    init(capturer: ScreenCapturer) {
        self.capturer = capturer
        super.init()
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen else { return }
        capturer?.handleSampleBuffer(sampleBuffer)
    }
}

/// Capture errors
public enum CaptureError: Error, LocalizedError {
    case noDisplayFound
    case permissionDenied
    case configurationFailed(String)
    case streamFailed(String)

    public var errorDescription: String? {
        switch self {
        case .noDisplayFound:
            return "No display found for capture"
        case .permissionDenied:
            return "Screen recording permission denied. Grant permission in System Settings > Privacy & Security > Screen Recording."
        case .configurationFailed(let msg):
            return "Capture configuration failed: \(msg)"
        case .streamFailed(let msg):
            return "Capture stream failed: \(msg)"
        }
    }
}