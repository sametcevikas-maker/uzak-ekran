import Foundation
import CoreGraphics
import Carbon
import Logging
import UzakEkranAgentCore

/// Protocol for input injectors
public protocol InputInjector: Actor {
    func injectMouseMove(x: Double, y: Double, absolute: Bool) async
    func injectMouseDown(button: MouseButton) async
    func injectMouseUp(button: MouseButton) async
    func injectMouseWheel(deltaX: Double, deltaY: Double) async
    func injectKeyDown(keyCode: CGKeyCode, flags: CGEventFlags) async
    func injectKeyUp(keyCode: CGKeyCode, flags: CGEventFlags) async
    func injectText(_ text: String) async
    func injectKeyPress(keyCode: CGKeyCode, flags: CGEventFlags, delayMs: UInt32) async
}

/// Mouse button types
public enum MouseButton: UInt32, Sendable {
    case left = 0
    case right = 1
    case middle = 2
}

/// macOS input injector using CGEventPost
public actor InputInjectorImpl: InputInjector {
    private let logger: Logger
    private let config: InputConfig
    private var eventQueue: [QueuedEvent] = []
    private let queueLock = NSLock()
    private var processingTask: Task<Void, Never>?
    private let eventSemaphore = DispatchSemaphore(value: 0)
    private var isProcessing = false

    public init(config: InputConfig, logger: Logger) {
        self.config = config
        self.logger = logger
        self.processingTask = Task { await processEventQueue() }
        logger.info("Input injector initialized (HighDPI: \(config.highDpiAware))")
    }

    deinit {
        processingTask?.cancel()
    }

    public func injectMouseMove(x: Double, y: Double, absolute: Bool) async {
        guard config.enableInjection else { return }

        let event = CGEvent(mouseEventSource: nil,
                           mouseType: absolute ? .mouseMoved : .mouseDragged,
                           mouseCursorPosition: CGPoint(x: x, y: y),
                           mouseButton: .left)!

        queueEvent(event)
    }

    public func injectMouseDown(button: MouseButton) async {
        guard config.enableInjection else { return }

        let eventType: CGEventType
        switch button {
        case .left: eventType = .leftMouseDown
        case .right: eventType = .rightMouseDown
        case .middle: eventType = .otherMouseDown
        }

        let event = CGEvent(mouseEventSource: nil,
                           mouseType: eventType,
                           mouseCursorPosition: CGEvent(source: nil)?.location ?? .zero,
                           mouseButton: button.cgMouseButton)!

        queueEvent(event)
    }

    public func injectMouseUp(button: MouseButton) async {
        guard config.enableInjection else { return }

        let eventType: CGEventType
        switch button {
        case .left: eventType = .leftMouseUp
        case .right: eventType = .rightMouseUp
        case .middle: eventType = .otherMouseUp
        }

        let event = CGEvent(mouseEventSource: nil,
                           mouseType: eventType,
                           mouseCursorPosition: CGEvent(source: nil)?.location ?? .zero,
                           mouseButton: button.cgMouseButton)!

        queueEvent(event)
    }

    public func injectMouseWheel(deltaX: Double, deltaY: Double) async {
        guard config.enableInjection else { return }

        let event = CGEvent(scrollWheelEvent2Source: nil,
                           units: .pixel,
                           wheelCount: 1,
                           wheel1: Int32(deltaY),
                           wheel2: Int32(deltaX),
                           wheel3: 0)!

        queueEvent(event)
    }

    public func injectKeyDown(keyCode: CGKeyCode, flags: CGEventFlags) async {
        guard config.enableInjection else { return }

        let event = CGEvent(keyboardEventSource: nil,
                           virtualKey: keyCode,
                           keyDown: true)!
        event.flags = flags

        queueEvent(event)
    }

    public func injectKeyUp(keyCode: CGKeyCode, flags: CGEventFlags) async {
        guard config.enableInjection else { return }

        let event = CGEvent(keyboardEventSource: nil,
                           virtualKey: keyCode,
                           keyDown: false)!
        event.flags = flags

        queueEvent(event)
    }

    public func injectText(_ text: String) async {
        guard config.enableInjection, !text.isEmpty else { return }

        // Use Unicode keyboard events for proper Turkish character support
        for char in text {
            let event = CGEvent(keyboardEventSource: nil,
                               virtualKey: 0,
                               keyDown: true)!
            event.keyboardSetUnicodeString(stringLength: 1, unicodeString: [char])
            queueEvent(event)

            // Key up
            let upEvent = CGEvent(keyboardEventSource: nil,
                                 virtualKey: 0,
                                 keyDown: false)!
            upEvent.keyboardSetUnicodeString(stringLength: 1, unicodeString: [char])
            queueEvent(upEvent)
        }
    }

    public func injectKeyPress(keyCode: CGKeyCode, flags: CGEventFlags, delayMs: UInt32) async {
        await injectKeyDown(keyCode: keyCode, flags: flags)
        try? await Task.sleep(nanoseconds: UInt64(delayMs) * 1_000_000)
        await injectKeyUp(keyCode: keyCode, flags: flags)
    }

    private func queueEvent(_ event: CGEvent) {
        queueLock.lock()
        eventQueue.append(QueuedEvent(event: event, timestamp: Date()))
        // Limit queue size
        if eventQueue.count > config.maxQueueSize {
            eventQueue.removeFirst(eventQueue.count - config.maxQueueSize)
            logger.warning("Input queue full, dropping oldest events")
        }
        queueLock.unlock()
        eventSemaphore.signal()
    }

    private func processEventQueue() async {
        isProcessing = true

        while !Task.isCancelled {
            eventSemaphore.wait()

            let event: CGEvent?
            queueLock.lock()
            if !eventQueue.isEmpty {
                event = eventQueue.removeFirst().event
            } else {
                event = nil
            }
            queueLock.unlock()

            if let event = event {
                // Post event to the system
                event.post(tap: .cghidEventTap)
            }
        }

        isProcessing = false
    }
}

private struct QueuedEvent {
    let event: CGEvent
    let timestamp: Date
}

extension MouseButton {
    var cgMouseButton: CGMouseButton {
        switch self {
        case .left: return .left
        case .right: return .right
        case .middle: return .center
        }
    }
}