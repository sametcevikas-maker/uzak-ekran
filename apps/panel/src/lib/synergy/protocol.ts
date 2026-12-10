/**
 * Synergy Protocol v2 - Message Serialization/Deserialization for Panel
 * Compatible with C# agent implementation
 */

import type {
  SynergyMessage,
  CursorPositionPayload,
  CursorWarpPayload,
  ScreenSwitchPayload,
  KeyEventPayload,
  LayoutSyncPayload,
  ConfigUpdatePayload,
  HeartbeatPayload,
  AckPayload,
  ErrorPayload,
} from './types';
import { SynergyMessageType } from './types';

export { SynergyMessageType } from './types';

const PROTOCOL_VERSION = 2;
const MESSAGE_ID_LENGTH = 36;

interface DeserializedMessage {
  type: SynergyMessageType;
  payload: string; // JSON string
  messageId: string;
}

/**
 * Serialize a Synergy message to bytes
 */
export function serialize<T>(
  type: SynergyMessageType,
  payload: T,
  messageId?: string
): Uint8Array {
  const json = JSON.stringify(payload);
  const payloadBytes = new TextEncoder().encode(json);
  const msgId = messageId ?? crypto.randomUUID();
  const msgIdBytes = new TextEncoder().encode(msgId.padEnd(MESSAGE_ID_LENGTH, '\0').slice(0, MESSAGE_ID_LENGTH));

  // Format: version(1) + type(1) + payloadLength(4) + messageId(36) + payload
  const buffer = new Uint8Array(1 + 1 + 4 + MESSAGE_ID_LENGTH + payloadBytes.length);
  let offset = 0;

  buffer[offset++] = PROTOCOL_VERSION;
  buffer[offset++] = type;

  // Payload length (big-endian)
  buffer[offset++] = (payloadBytes.length >> 24) & 0xff;
  buffer[offset++] = (payloadBytes.length >> 16) & 0xff;
  buffer[offset++] = (payloadBytes.length >> 8) & 0xff;
  buffer[offset++] = payloadBytes.length & 0xff;

  // Message ID (36 bytes)
  buffer.set(msgIdBytes, offset);
  offset += MESSAGE_ID_LENGTH;

  // Payload
  buffer.set(payloadBytes, offset);

  return buffer;
}

/**
 * Deserialize bytes to a Synergy message
 */
export function deserialize(data: Uint8Array): DeserializedMessage | null {
  if (data.length < 42) { // version(1) + type(1) + length(4) + msgId(36)
    console.warn(`Received message too short: ${data.length} bytes`);
    return null;
  }

  const version = data[0];
  if (version !== PROTOCOL_VERSION) {
    console.warn(`Unsupported protocol version: ${version}`);
    return null;
  }

  const type = data[1] as SynergyMessageType;

  // Read payload length (big-endian)
  const payloadLength =
    (data[2] << 24) |
    (data[3] << 16) |
    (data[4] << 8) |
    data[5];

  if (data.length < 42 + payloadLength) {
    console.warn(`Message payload truncated: expected ${42 + payloadLength}, got ${data.length}`);
    return null;
  }

  // Read message ID (36 bytes)
  const msgIdBytes = data.slice(6, 6 + MESSAGE_ID_LENGTH);
  const messageId = new TextDecoder().decode(msgIdBytes).replace(/\0/g, '');

  // Read payload
  const payloadBytes = data.slice(42, 42 + payloadLength);
  const payloadJson = new TextDecoder().decode(payloadBytes);

  return { type, payload: payloadJson, messageId };
}

/**
 * Parse a deserialized message payload to typed object
 */
export function parsePayload<T>(type: SynergyMessageType, json: string): T | null {
  try {
    return JSON.parse(json) as T;
  } catch (e) {
    console.error(`Failed to parse ${SynergyMessageType[type]} payload:`, e);
    return null;
  }
}

// Factory methods for creating messages
export const SynergyProtocol = {
  createCursorPosition: (screenId: string, x: number, y: number) =>
    serialize(SynergyMessageType.CursorPosition, {
      screenId,
      x,
      y,
      timestamp: Date.now(),
    } as CursorPositionPayload),

  createCursorWarp: (targetScreenId: string, x: number, y: number, relative: boolean, sourceScreenId: string) =>
    serialize(SynergyMessageType.CursorWarp, {
      targetScreenId,
      x,
      y,
      relative,
      sourceScreenId,
    } as CursorWarpPayload),

  createScreenSwitch: (fromScreenId: string, toScreenId: string, edge: string, warpX: number, warpY: number) =>
    serialize(SynergyMessageType.ScreenSwitch, {
      fromScreenId,
      toScreenId,
      edge,
      warpPosition: { x: warpX, y: warpY },
    } as ScreenSwitchPayload),

  createKeyEvent: (keyCode: number, modifiers: string[], down: boolean) =>
    serialize(SynergyMessageType.KeyEvent, {
      keyCode,
      modifiers,
      down,
      timestamp: Date.now(),
    } as KeyEventPayload),

  createLayoutSync: (layout: LayoutSyncPayload['layout']) =>
    serialize(SynergyMessageType.LayoutSync, { layout }),

  createConfigUpdate: (config: ConfigUpdatePayload['config']) =>
    serialize(SynergyMessageType.ConfigUpdate, { config }),

  createHeartbeat: (clientId: string) =>
    serialize(SynergyMessageType.Heartbeat, {
      timestamp: Date.now(),
      clientId,
    } as HeartbeatPayload),

  createAck: (originalMessageId: string, success: boolean, error?: string) =>
    serialize(SynergyMessageType.Ack, {
      originalMessageId,
      success,
      error,
    } as AckPayload),

  createError: (code: string, message: string, details?: unknown) =>
    serialize(SynergyMessageType.Error, {
      code,
      message,
      details,
    } as ErrorPayload),
};

/**
 * Message handler type
 */
export type MessageHandler = (payload: Uint8Array, messageId: string) => Promise<void>;

/**
 * Routes incoming messages to registered handlers
 */
export class SynergyMessageRouter {
  private handlers: Map<SynergyMessageType, MessageHandler[]> = new Map();
  private defaultHandler?: MessageHandler;

  constructor() {
    // Initialize handler arrays for all message types
    Object.values(SynergyMessageType).forEach((type) => {
      if (typeof type === 'number') {
        this.handlers.set(type, []);
      }
    });
  }

  on(type: SynergyMessageType, handler: MessageHandler): void {
    const handlers = this.handlers.get(type) ?? [];
    handlers.push(handler);
    this.handlers.set(type, handlers);
  }

  off(type: SynergyMessageType, handler: MessageHandler): void {
    const handlers = this.handlers.get(type);
    if (handlers) {
      const index = handlers.indexOf(handler);
      if (index >= 0) {
        handlers.splice(index, 1);
      }
    }
  }

  setDefaultHandler(handler: MessageHandler): void {
    this.defaultHandler = handler;
  }

  async route(type: SynergyMessageType, payload: Uint8Array, messageId: string): Promise<void> {
    const handlers = this.handlers.get(type);
    if (handlers && handlers.length > 0) {
      await Promise.all(handlers.map((h) => h(payload, messageId)));
    } else if (this.defaultHandler) {
      await this.defaultHandler(payload, messageId);
    }
  }

  clear(): void {
    this.handlers.forEach((list) => { list.length = 0; });
    this.defaultHandler = undefined;
  }
}