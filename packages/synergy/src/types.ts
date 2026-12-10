/**
 * Synergy Protocol v2 - Core Types
 * Shared between agent (C#) and panel (TypeScript)
 */

/**
 * Rectangle with integer coordinates
 */
export interface RectInt32 {
  x: number;
  y: number;
  width: number;
  height: number;
}

/**
 * Screen position relative to other screens
 */
export interface ScreenPosition {
  /** Screen ID to the left */
  leftOf?: string;
  /** Screen ID to the right */
  rightOf?: string;
  /** Screen ID above */
  above?: string;
  /** Screen ID below */
  below?: string;
  /** Horizontal offset as percentage (0-100) */
  xOffset?: number;
  /** Vertical offset as percentage (0-100) */
  yOffset?: number;
}

/**
 * Individual screen in the Synergy layout
 */
export interface Screen {
  /** Unique screen identifier */
  id: string;
  /** Computer ID this screen belongs to */
  computerId: string;
  /** Human-readable screen name */
  name: string;
  /** Virtual screen coordinates in the unified layout */
  bounds: RectInt32;
  /** Physical monitor resolution */
  physicalBounds: RectInt32;
  /** Relative position to other screens */
  position: ScreenPosition;
  /** DPI scaling factor */
  dpiScale?: number;
  /** Whether this is the primary screen */
  isPrimary?: boolean;
}

/**
 * Complete screen layout configuration
 */
export interface ScreenLayout {
  /** All screens in the layout */
  screens: Screen[];
  /** Currently active screen ID */
  currentScreenId: string;
  /** Layout version for migration */
  version: number;
}

/**
 * Hotkey configuration
 */
export interface HotkeyConfig {
  /** Modifier keys: 'ctrl', 'alt', 'shift', 'meta' */
  modifiers: ('ctrl' | 'alt' | 'shift' | 'meta')[];
  /** Main key */
  key: string;
}

/**
 * Synergy configuration
 */
export interface SynergyConfig {
  /** Whether Synergy mode is enabled */
  enabled: boolean;
  /** Screen layout */
  layout: ScreenLayout;
  /** Hotkey to toggle Synergy mode */
  hotkey: HotkeyConfig;
  /** Pixels from edge to trigger switch (default: 5) */
  edgeThreshold: number;
  /** Enable cursor warping (default: true) */
  warpEnabled: boolean;
  /** Keyboard focus follows mouse (default: true) */
  focusFollowsMouse: boolean;
  /** Debounce time for edge detection in ms (default: 50) */
  debounceMs: number;
}

/**
 * Synergy protocol message types
 */
export enum SynergyMessageType {
  /** Cursor position update */
  CursorPosition = 'cursor-position',
  /** Cursor warp command */
  CursorWarp = 'cursor-warp',
  /** Screen switch notification */
  ScreenSwitch = 'screen-switch',
  /** Keyboard event */
  KeyEvent = 'key-event',
  /** Mouse event */
  MouseEvent = 'mouse-event',
  /** Layout synchronization */
  LayoutSync = 'layout-sync',
  /** Configuration update */
  ConfigUpdate = 'config-update',
  /** Heartbeat */
  Heartbeat = 'heartbeat',
  /** Acknowledgment */
  Ack = 'ack',
  /** Error */
  Error = 'error',
}

/**
 * Base message interface
 */
export interface SynergyMessage<T = unknown> {
  type: SynergyMessageType;
  payload: T;
  timestamp: number;
  messageId: string;
}

/**
 * Cursor position payload
 */
export interface CursorPositionPayload {
  screenId: string;
  x: number;
  y: number;
  timestamp: number;
}

/**
 * Cursor warp payload
 */
export interface CursorWarpPayload {
  targetScreenId: string;
  x: number;
  y: number;
  relative: boolean;
  sourceScreenId: string;
}

/**
 * Screen switch payload
 */
export interface ScreenSwitchPayload {
  fromScreenId: string;
  toScreenId: string;
  edge: 'left' | 'right' | 'top' | 'bottom';
  warpPosition: { x: number; y: number };
}

/**
 * Key event payload
 */
export interface KeyEventPayload {
  keyCode: number;
  modifiers: string[];
  down: boolean;
  timestamp: number;
}

/**
 * Mouse event payload
 */
export interface MouseEventPayload {
  screenId: string;
  x: number;
  y: number;
  button?: number;
  action: 'move' | 'down' | 'up' | 'wheel';
  wheelDelta?: number;
  timestamp: number;
}

/**
 * Layout sync payload
 */
export interface LayoutSyncPayload {
  layout: ScreenLayout;
}

/**
 * Config update payload
 */
export interface ConfigUpdatePayload {
  config: Partial<SynergyConfig>;
}

/**
 * Heartbeat payload
 */
export interface HeartbeatPayload {
  timestamp: number;
  clientId: string;
}

/**
 * Acknowledgment payload
 */
export interface AckPayload {
  originalMessageId: string;
  success: boolean;
  error?: string;
}

/**
 * Error payload
 */
export interface ErrorPayload {
  code: string;
  message: string;
  details?: unknown;
}

/**
 * Edge detection result
 */
export interface EdgeDetectionResult {
  atEdge: boolean;
  edge?: 'left' | 'right' | 'top' | 'bottom';
  targetScreenId?: string;
  positionOnEdge: number; // 0.0 to 1.0 along the edge
  targetPosition?: { x: number; y: number };
}

/**
 * Synergy client state
 */
export interface SynergyClientState {
  config: SynergyConfig;
  currentScreenId: string;
  cursorPosition: { x: number; y: number };
  lastEdgeDetection: EdgeDetectionResult | null;
  connectedPeers: Map<string, SynergyPeerState>;
}

/**
 * Remote peer state
 */
export interface SynergyPeerState {
  computerId: string;
  screenId: string;
  lastSeen: number;
  cursorPosition?: { x: number; y: number };
}

/**
 * Default Synergy configuration
 */
export const DEFAULT_SYNERGY_CONFIG: SynergyConfig = {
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
};

/**
 * Create a default screen layout for a single monitor
 */
export function createDefaultLayout(computerId: string, screenName: string = 'Primary'): ScreenLayout {
  const screenId = `screen-${computerId}`;
  return {
    screens: [
      {
        id: screenId,
        computerId,
        name: screenName,
        bounds: { x: 0, y: 0, width: 1920, height: 1080 },
        physicalBounds: { x: 0, y: 0, width: 1920, height: 1080 },
        position: {},
        dpiScale: 1.0,
        isPrimary: true,
      },
    ],
    currentScreenId: screenId,
    version: 1,
  };
}

/**
 * Calculate position on target edge based on source position
 */
export function calculateWarpPosition(
  sourceEdge: 'left' | 'right' | 'top' | 'bottom',
  sourcePosition: number, // 0.0 to 1.0 along edge
  targetBounds: RectInt32,
  targetEdge: 'left' | 'right' | 'top' | 'bottom'
): { x: number; y: number } {
  const clampedPosition = Math.max(0, Math.min(1, sourcePosition));

  switch (targetEdge) {
    case 'left':
      return {
        x: targetBounds.x,
        y: targetBounds.y + Math.round(clampedPosition * targetBounds.height),
      };
    case 'right':
      return {
        x: targetBounds.x + targetBounds.width,
        y: targetBounds.y + Math.round(clampedPosition * targetBounds.height),
      };
    case 'top':
      return {
        x: targetBounds.x + Math.round(clampedPosition * targetBounds.width),
        y: targetBounds.y,
      };
    case 'bottom':
      return {
        x: targetBounds.x + Math.round(clampedPosition * targetBounds.width),
        y: targetBounds.y + targetBounds.height,
      };
  }
}

/**
 * Get opposite edge
 */
export function getOppositeEdge(edge: 'left' | 'right' | 'top' | 'bottom'): 'left' | 'right' | 'top' | 'bottom' {
  switch (edge) {
    case 'left': return 'right';
    case 'right': return 'left';
    case 'top': return 'bottom';
    case 'bottom': return 'top';
  }
}

/**
 * Check if point is within edge threshold
 */
export function isNearEdge(
  x: number,
  y: number,
  bounds: RectInt32,
  threshold: number
): { atEdge: boolean; edge?: 'left' | 'right' | 'top' | 'bottom'; position: number } {
  // Check left edge
  if (x - bounds.x <= threshold) {
    const position = (y - bounds.y) / bounds.height;
    return { atEdge: true, edge: 'left', position: Math.max(0, Math.min(1, position)) };
  }
  // Check right edge
  if (bounds.x + bounds.width - x <= threshold) {
    const position = (y - bounds.y) / bounds.height;
    return { atEdge: true, edge: 'right', position: Math.max(0, Math.min(1, position)) };
  }
  // Check top edge
  if (y - bounds.y <= threshold) {
    const position = (x - bounds.x) / bounds.width;
    return { atEdge: true, edge: 'top', position: Math.max(0, Math.min(1, position)) };
  }
  // Check bottom edge
  if (bounds.y + bounds.height - y <= threshold) {
    const position = (x - bounds.x) / bounds.width;
    return { atEdge: true, edge: 'bottom', position: Math.max(0, Math.min(1, position)) };
  }
  return { atEdge: false, position: 0 };
}