/**
 * Synergy Protocol v2 Types for Panel
 * Shared with C# agent (UzakEkran.Agent.Synergy.Models)
 */

export interface RectInt32 {
  x: number;
  y: number;
  width: number;
  height: number;
  left: number;
  top: number;
  right: number;
  bottom: number;
}

export interface ScreenPosition {
  leftOf?: string;
  rightOf?: string;
  above?: string;
  below?: string;
  xOffset?: number;
  yOffset?: number;
}

export interface Screen {
  id: string;
  computerId: string;
  name: string;
  bounds: RectInt32;
  physicalBounds: RectInt32;
  position: ScreenPosition;
  dpiScale: number;
  isPrimary: boolean;
}

export interface ScreenLayout {
  screens: Screen[];
  currentScreenId: string;
  version: number;
}

export interface HotkeyConfig {
  modifiers: string[]; // 'ctrl', 'alt', 'shift', 'meta'
  key: string;
}

export interface SynergyConfig {
  enabled: boolean;
  layout: ScreenLayout;
  hotkey: HotkeyConfig;
  edgeThreshold: number;
  warpEnabled: boolean;
  focusFollowsMouse: boolean;
  debounceMs: number;
}

export interface WarpPosition {
  x: number;
  y: number;
}

export interface SynergyPeerState {
  computerId: string;
  screenId: string;
  lastSeen: number;
  cursorPosition?: { x: number; y: number };
}

export interface EdgeDetectionResult {
  atEdge: boolean;
  edge?: 'left' | 'right' | 'top' | 'bottom';
  targetScreenId?: string;
  positionOnEdge: number; // 0.0 to 1.0
  targetPosition?: WarpPosition;
}

export interface SynergyPeerState {
  computerId: string;
  screenId: string;
  lastSeen: number;
  cursorPosition?: { x: number; y: number };
}

// Protocol message types
export enum SynergyMessageType {
  CursorPosition = 0x01,
  CursorWarp = 0x02,
  ScreenSwitch = 0x03,
  KeyEvent = 0x04,
  MouseEvent = 0x05,
  LayoutSync = 0x10,
  ConfigUpdate = 0x11,
  Heartbeat = 0x20,
  Ack = 0x21,
  Error = 0xFF,
}

// Message payloads
export interface CursorPositionPayload {
  screenId: string;
  x: number;
  y: number;
  timestamp: number;
}

export interface CursorWarpPayload {
  targetScreenId: string;
  x: number;
  y: number;
  relative: boolean;
  sourceScreenId: string;
}

export interface ScreenSwitchPayload {
  fromScreenId: string;
  toScreenId: string;
  edge: string;
  warpPosition: WarpPosition;
}

export interface KeyEventPayload {
  keyCode: number;
  modifiers: string[];
  down: boolean;
  timestamp: number;
}

export interface MouseEventPayload {
  screenId: string;
  x: number;
  y: number;
  button?: number;
  action: 'move' | 'down' | 'up' | 'wheel';
  wheelDelta?: number;
  timestamp: number;
}

export interface LayoutSyncPayload {
  layout: ScreenLayout;
}

export interface ConfigUpdatePayload {
  config: SynergyConfig;
}

export interface HeartbeatPayload {
  timestamp: number;
  clientId: string;
}

export interface AckPayload {
  originalMessageId: string;
  success: boolean;
  error?: string;
}

export interface ErrorPayload {
  code: string;
  message: string;
  details?: unknown;
}

// Synergy message wrapper
export interface SynergyMessage<T> {
  type: SynergyMessageType;
  payload: T;
  timestamp: number;
  messageId: string;
}

// Default configurations
export const SynergyDefaults = {
  defaultConfig: (): SynergyConfig => ({
    enabled: false,
    layout: {
      screens: [],
      currentScreenId: '',
      version: 1,
    },
    hotkey: {
      modifiers: ['ctrl', 'alt', 'shift'],
      key: 'M',
    },
    edgeThreshold: 5,
    warpEnabled: true,
    focusFollowsMouse: true,
    debounceMs: 50,
  }),

  createDefaultLayout: (computerId: string, screenName = 'Primary'): ScreenLayout => {
    const screenId = `screen-${computerId}`;
    return {
      screens: [
        {
          id: screenId,
          computerId,
          name: screenName,
          bounds: { x: 0, y: 0, width: 1920, height: 1080, left: 0, top: 0, right: 1920, bottom: 1080 },
          physicalBounds: { x: 0, y: 0, width: 1920, height: 1080, left: 0, top: 0, right: 1920, bottom: 1080 },
          position: {},
          dpiScale: 1.0,
          isPrimary: true,
        },
      ],
      currentScreenId: screenId,
      version: 1,
    };
  },
};