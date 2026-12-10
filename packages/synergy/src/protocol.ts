/**
 * Synergy Protocol v2 - Message Serialization/Deserialization
 * Handles encoding/decoding of Synergy messages for WebRTC data channels
 */

import {
  SynergyMessage,
  SynergyMessageType,
  CursorPositionPayload,
  CursorWarpPayload,
  ScreenSwitchPayload,
  KeyEventPayload,
  MouseEventPayload,
  LayoutSyncPayload,
  ConfigUpdatePayload,
  HeartbeatPayload,
  AckPayload,
  ErrorPayload,
  SynergyConfig,
  ScreenLayout,
  DEFAULT_SYNERGY_CONFIG,
} from './types';

/**
 * Protocol version
 */
export const PROTOCOL_VERSION = 2;

/**
 * Message header size in bytes (type + length + messageId length)
 */
const HEADER_SIZE = 1 + 4 + 36; // type(1) + length(4) + messageId(36)

/**
 * Create a new message ID
 */
export function createMessageId(): string {
  return `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 15)}-${Math.random().toString(36).slice(2, 15)}`;
}

/**
 * Serialize a Synergy message to ArrayBuffer
 */
export function serializeMessage<T>(message: SynergyMessage<T>): ArrayBuffer {
  const payloadJson = JSON.stringify(message.payload);
  const payloadBytes = new TextEncoder().encode(payloadJson);
  const messageIdBytes = new TextEncoder().encode(message.messageId);
  const typeByte = SynergyMessageTypeToByte(message.type);

  const buffer = new ArrayBuffer(HEADER_SIZE + payloadBytes.length);
  const view = new DataView(buffer);

  // Type (1 byte)
  view.setUint8(0, typeByte);

  // Payload length (4 bytes, big-endian)
  view.setUint32(1, payloadBytes.length, false);

  // Message ID (36 bytes, padded)
  const messageIdView = new Uint8Array(buffer, 5, 36);
  messageIdView.set(messageIdBytes.slice(0, 36));

  // Payload
  const payloadView = new Uint8Array(buffer, HEADER_SIZE);
  payloadView.set(payloadBytes);

  return buffer;
}

/**
 * Deserialize ArrayBuffer to Synergy message
 */
export function deserializeMessage(buffer: ArrayBuffer): SynergyMessage<unknown> | null {
  if (buffer.byteLength < HEADER_SIZE) {
    console.error('Message too short for header');
    return null;
  }

  const view = new DataView(buffer);

  // Read type
  const typeByte = view.getUint8(0);
  const type = ByteToSynergyMessageType(typeByte);
  if (!type) {
    console.error('Unknown message type:', typeByte);
    return null;
  }

  // Read payload length
  const payloadLength = view.getUint32(1, false);
  if (buffer.byteLength < HEADER_SIZE + payloadLength) {
    console.error('Message payload truncated');
    return null;
  }

  // Read message ID
  const messageIdBytes = new Uint8Array(buffer, 5, 36);
  let messageId = new TextDecoder().decode(messageIdBytes).replace(/\0+$/, '');

  // Read payload
  const payloadBytes = new Uint8Array(buffer, HEADER_SIZE, payloadLength);
  const payloadJson = new TextDecoder().decode(payloadBytes);

  let payload: unknown;
  try {
    payload = JSON.parse(payloadJson);
  } catch (e) {
    console.error('Failed to parse payload JSON:', e);
    return null;
  }

  return {
    type,
    payload,
    timestamp: Date.now(), // Will be overwritten by sender's timestamp
    messageId,
  };
}

/**
 * Convert SynergyMessageType to byte
 */
function SynergyMessageTypeToByte(type: SynergyMessageType): number {
  const typeMap: Record<SynergyMessageType, number> = {
    [SynergyMessageType.CursorPosition]: 0x01,
    [SynergyMessageType.CursorWarp]: 0x02,
    [SynergyMessageType.ScreenSwitch]: 0x03,
    [SynergyMessageType.KeyEvent]: 0x04,
    [SynergyMessageType.MouseEvent]: 0x05,
    [SynergyMessageType.LayoutSync]: 0x10,
    [SynergyMessageType.ConfigUpdate]: 0x11,
    [SynergyMessageType.Heartbeat]: 0x20,
    [SynergyMessageType.Ack]: 0x21,
    [SynergyMessageType.Error]: 0xFF,
  };
  return typeMap[type] ?? 0x00;
}

/**
 * Convert byte to SynergyMessageType
 */
function ByteToSynergyMessageType(byte: number): SynergyMessageType | null {
  const typeMap: Record<number, SynergyMessageType> = {
    0x01: SynergyMessageType.CursorPosition,
    0x02: SynergyMessageType.CursorWarp,
    0x03: SynergyMessageType.ScreenSwitch,
    0x04: SynergyMessageType.KeyEvent,
    0x05: SynergyMessageType.MouseEvent,
    0x10: SynergyMessageType.LayoutSync,
    0x11: SynergyMessageType.ConfigUpdate,
    0x20: SynergyMessageType.Heartbeat,
    0x21: SynergyMessageType.Ack,
    0xFF: SynergyMessageType.Error,
  };
  return typeMap[byte] ?? null;
}

/**
 * Create specific message types
 */
export function createCursorPositionMessage(payload: CursorPositionPayload): SynergyMessage<CursorPositionPayload> {
  return {
    type: SynergyMessageType.CursorPosition,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createCursorWarpMessage(payload: CursorWarpPayload): SynergyMessage<CursorWarpPayload> {
  return {
    type: SynergyMessageType.CursorWarp,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createScreenSwitchMessage(payload: ScreenSwitchPayload): SynergyMessage<ScreenSwitchPayload> {
  return {
    type: SynergyMessageType.ScreenSwitch,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createKeyEventMessage(payload: KeyEventPayload): SynergyMessage<KeyEventPayload> {
  return {
    type: SynergyMessageType.KeyEvent,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createMouseEventMessage(payload: MouseEventPayload): SynergyMessage<MouseEventPayload> {
  return {
    type: SynergyMessageType.MouseEvent,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createLayoutSyncMessage(payload: LayoutSyncPayload): SynergyMessage<LayoutSyncPayload> {
  return {
    type: SynergyMessageType.LayoutSync,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createConfigUpdateMessage(payload: ConfigUpdatePayload): SynergyMessage<ConfigUpdatePayload> {
  return {
    type: SynergyMessageType.ConfigUpdate,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createHeartbeatMessage(payload: HeartbeatPayload): SynergyMessage<HeartbeatPayload> {
  return {
    type: SynergyMessageType.Heartbeat,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createAckMessage(payload: AckPayload): SynergyMessage<AckPayload> {
  return {
    type: SynergyMessageType.Ack,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

export function createErrorMessage(payload: ErrorPayload): SynergyMessage<ErrorPayload> {
  return {
    type: SynergyMessageType.Error,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

/**
 * Payload type guards
 */
export function isCursorPositionPayload(payload: unknown): payload is CursorPositionPayload {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    typeof (payload as CursorPositionPayload).screenId === 'string' &&
    typeof (payload as CursorPositionPayload).x === 'number' &&
    typeof (payload as CursorPositionPayload).y === 'number' &&
    typeof (payload as CursorPositionPayload).timestamp === 'number'
  );
}

export function isCursorWarpPayload(payload: unknown): payload is CursorWarpPayload {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    typeof (payload as CursorWarpPayload).targetScreenId === 'string' &&
    typeof (payload as CursorWarpPayload).x === 'number' &&
    typeof (payload as CursorWarpPayload).y === 'number' &&
    typeof (payload as CursorWarpPayload).relative === 'boolean' &&
    typeof (payload as CursorWarpPayload).sourceScreenId === 'string'
  );
}

export function isScreenSwitchPayload(payload: unknown): payload is ScreenSwitchPayload {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    typeof (payload as ScreenSwitchPayload).fromScreenId === 'string' &&
    typeof (payload as ScreenSwitchPayload).toScreenId === 'string' &&
    ['left', 'right', 'top', 'bottom'].includes((payload as ScreenSwitchPayload).edge) &&
    typeof (payload as ScreenSwitchPayload).warpPosition === 'object'
  );
}

export function isKeyEventPayload(payload: unknown): payload is KeyEventPayload {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    typeof (payload as KeyEventPayload).keyCode === 'number' &&
    Array.isArray((payload as KeyEventPayload).modifiers) &&
    typeof (payload as KeyEventPayload).down === 'boolean'
  );
}

export function isLayoutSyncPayload(payload: unknown): payload is LayoutSyncPayload {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    typeof (payload as LayoutSyncPayload).layout === 'object' &&
    Array.isArray((payload as LayoutSyncPayload).layout.screens)
  );
}

export function isConfigUpdatePayload(payload: unknown): payload is ConfigUpdatePayload {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    typeof (payload as ConfigUpdatePayload).config === 'object'
  );
}

export function isHeartbeatPayload(payload: unknown): payload is HeartbeatPayload {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    typeof (payload as HeartbeatPayload).timestamp === 'number' &&
    typeof (payload as HeartbeatPayload).clientId === 'string'
  );
}

/**
 * Binary serialization for high-frequency messages (CursorPosition)
 * Uses a more compact binary format for better performance
 */
export function serializeCursorPositionBinary(payload: CursorPositionPayload): ArrayBuffer {
  // Format: screenIdLen(2) + screenId + x(4) + y(4) + timestamp(8) + messageId(36)
  const screenIdBytes = new TextEncoder().encode(payload.screenId);
  const buffer = new ArrayBuffer(2 + screenIdBytes.length + 4 + 4 + 8 + 36);
  const view = new DataView(buffer);
  const uint8View = new Uint8Array(buffer);

  let offset = 0;
  // screenId length (2 bytes, big-endian)
  view.setUint16(offset, screenIdBytes.length, false);
  offset += 2;
  // screenId
  uint8View.set(new Uint8Array(screenIdBytes.buffer, screenIdBytes.byteOffset, screenIdBytes.length), offset);
  offset += screenIdBytes.length;
  // x, y (4 bytes each, big-endian)
  view.setInt32(offset, payload.x, false);
  offset += 4;
  view.setInt32(offset, payload.y, false);
  offset += 4;
  // timestamp (8 bytes, big-endian)
  view.setBigInt64(offset, BigInt(payload.timestamp), false);
  offset += 8;
  // messageId (36 bytes)
  const messageIdBytes = new TextEncoder().encode(createMessageId().padEnd(36, '\0'));
  uint8View.set(messageIdBytes, offset);

  return buffer;
}

/**
 * Deserialize binary cursor position
 */
export function deserializeCursorPositionBinary(buffer: ArrayBuffer): CursorPositionPayload | null {
  if (buffer.byteLength < 2 + 4 + 4 + 8 + 36) {
    return null;
  }

  const view = new DataView(buffer);
  let offset = 0;

  const screenIdLen = view.getUint16(offset, false);
  offset += 2;

  if (buffer.byteLength < offset + screenIdLen + 4 + 4 + 8 + 36) {
    return null;
  }

  const screenIdBytes = new Uint8Array(buffer, offset, screenIdLen);
  const screenId = new TextDecoder().decode(screenIdBytes);
  offset += screenIdLen;

  const x = view.getInt32(offset, false);
  offset += 4;
  const y = view.getInt32(offset, false);
  offset += 4;
  const timestamp = Number(view.getBigInt64(offset, false));
  offset += 8;

  return {
    screenId: '', // Will be filled by caller
    x,
    y,
    timestamp,
  };
}

/**
 * Message router - routes messages to appropriate handlers
 */
export type MessageHandler = (message: SynergyMessage<unknown>) => void | Promise<void>;

export class SynergyMessageRouter {
  private handlers: Map<SynergyMessageType, MessageHandler[]> = new Map();
  private defaultHandler?: MessageHandler;

  /**
   * Register a handler for a message type
   */
  on(type: SynergyMessageType, handler: MessageHandler): void {
    const handlers = this.handlers.get(type) || [];
    handlers.push(handler);
    this.handlers.set(type, handlers);
  }

  /**
   * Remove a handler
   */
  off(type: SynergyMessageType, handler: MessageHandler): void {
    const handlers = this.handlers.get(type);
    if (handlers) {
      const index = handlers.indexOf(handler);
      if (index >= 0) {
        handlers.splice(index, 1);
      }
    }
  }

  /**
   * Set default handler for unhandled types
   */
  setDefaultHandler(handler: MessageHandler): void {
    this.defaultHandler = handler;
  }

  /**
   * Route a message to its handlers
   */
  async route(message: SynergyMessage<unknown>): Promise<void> {
    const handlers = this.handlers.get(message.type);
    if (handlers && handlers.length > 0) {
      await Promise.all(handlers.map((h) => h(message)));
    } else if (this.defaultHandler) {
      await this.defaultHandler(message);
    }
  }

  /**
   * Clear all handlers
   */
  clear(): void {
    this.handlers.clear();
    this.defaultHandler = undefined;
  }
}

/**
 * Create a complete message with proper timestamp and ID
 */
export function createMessage<T>(
  type: SynergyMessageType,
  payload: T
): SynergyMessage<T> {
  return {
    type,
    payload,
    timestamp: Date.now(),
    messageId: createMessageId(),
  };
}

/**
 * Serialize SynergyConfig to JSON string
 */
export function serializeConfig(config: SynergyConfig): string {
  return JSON.stringify(config, null, 2);
}

/**
 * Deserialize SynergyConfig from JSON string
 */
export function deserializeConfig(json: string): SynergyConfig {
  const parsed = JSON.parse(json);
  return {
    ...DEFAULT_SYNERGY_CONFIG,
    ...parsed,
    layout: {
      ...DEFAULT_SYNERGY_CONFIG.layout,
      ...parsed.layout,
      screens: parsed.layout?.screens || [],
    },
    hotkey: {
      ...DEFAULT_SYNERGY_CONFIG.hotkey,
      ...parsed.hotkey,
    },
  };
}