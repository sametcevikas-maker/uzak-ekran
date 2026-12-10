/**
 * Synergy Protocol v2 - Message Serialization/Deserialization
 * Handles encoding/decoding of Synergy messages for WebRTC data channels
 */
import { SynergyMessage, SynergyMessageType, CursorPositionPayload, CursorWarpPayload, ScreenSwitchPayload, KeyEventPayload, MouseEventPayload, LayoutSyncPayload, ConfigUpdatePayload, HeartbeatPayload, AckPayload, ErrorPayload, SynergyConfig } from './types';
/**
 * Protocol version
 */
export declare const PROTOCOL_VERSION = 2;
/**
 * Create a new message ID
 */
export declare function createMessageId(): string;
/**
 * Serialize a Synergy message to ArrayBuffer
 */
export declare function serializeMessage<T>(message: SynergyMessage<T>): ArrayBuffer;
/**
 * Deserialize ArrayBuffer to Synergy message
 */
export declare function deserializeMessage(buffer: ArrayBuffer): SynergyMessage<unknown> | null;
/**
 * Create specific message types
 */
export declare function createCursorPositionMessage(payload: CursorPositionPayload): SynergyMessage<CursorPositionPayload>;
export declare function createCursorWarpMessage(payload: CursorWarpPayload): SynergyMessage<CursorWarpPayload>;
export declare function createScreenSwitchMessage(payload: ScreenSwitchPayload): SynergyMessage<ScreenSwitchPayload>;
export declare function createKeyEventMessage(payload: KeyEventPayload): SynergyMessage<KeyEventPayload>;
export declare function createMouseEventMessage(payload: MouseEventPayload): SynergyMessage<MouseEventPayload>;
export declare function createLayoutSyncMessage(payload: LayoutSyncPayload): SynergyMessage<LayoutSyncPayload>;
export declare function createConfigUpdateMessage(payload: ConfigUpdatePayload): SynergyMessage<ConfigUpdatePayload>;
export declare function createHeartbeatMessage(payload: HeartbeatPayload): SynergyMessage<HeartbeatPayload>;
export declare function createAckMessage(payload: AckPayload): SynergyMessage<AckPayload>;
export declare function createErrorMessage(payload: ErrorPayload): SynergyMessage<ErrorPayload>;
/**
 * Payload type guards
 */
export declare function isCursorPositionPayload(payload: unknown): payload is CursorPositionPayload;
export declare function isCursorWarpPayload(payload: unknown): payload is CursorWarpPayload;
export declare function isScreenSwitchPayload(payload: unknown): payload is ScreenSwitchPayload;
export declare function isKeyEventPayload(payload: unknown): payload is KeyEventPayload;
export declare function isLayoutSyncPayload(payload: unknown): payload is LayoutSyncPayload;
export declare function isConfigUpdatePayload(payload: unknown): payload is ConfigUpdatePayload;
export declare function isHeartbeatPayload(payload: unknown): payload is HeartbeatPayload;
/**
 * Binary serialization for high-frequency messages (CursorPosition)
 * Uses a more compact binary format for better performance
 */
export declare function serializeCursorPositionBinary(payload: CursorPositionPayload): ArrayBuffer;
/**
 * Deserialize binary cursor position
 */
export declare function deserializeCursorPositionBinary(buffer: ArrayBuffer): CursorPositionPayload | null;
/**
 * Message router - routes messages to appropriate handlers
 */
export type MessageHandler = (message: SynergyMessage<unknown>) => void | Promise<void>;
export declare class SynergyMessageRouter {
    private handlers;
    private defaultHandler?;
    /**
     * Register a handler for a message type
     */
    on(type: SynergyMessageType, handler: MessageHandler): void;
    /**
     * Remove a handler
     */
    off(type: SynergyMessageType, handler: MessageHandler): void;
    /**
     * Set default handler for unhandled types
     */
    setDefaultHandler(handler: MessageHandler): void;
    /**
     * Route a message to its handlers
     */
    route(message: SynergyMessage<unknown>): Promise<void>;
    /**
     * Clear all handlers
     */
    clear(): void;
}
/**
 * Create a complete message with proper timestamp and ID
 */
export declare function createMessage<T>(type: SynergyMessageType, payload: T): SynergyMessage<T>;
/**
 * Serialize SynergyConfig to JSON string
 */
export declare function serializeConfig(config: SynergyConfig): string;
/**
 * Deserialize SynergyConfig from JSON string
 */
export declare function deserializeConfig(json: string): SynergyConfig;
//# sourceMappingURL=protocol.d.ts.map