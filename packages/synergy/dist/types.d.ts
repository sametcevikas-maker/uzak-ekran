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
export declare enum SynergyMessageType {
    /** Cursor position update */
    CursorPosition = "cursor-position",
    /** Cursor warp command */
    CursorWarp = "cursor-warp",
    /** Screen switch notification */
    ScreenSwitch = "screen-switch",
    /** Keyboard event */
    KeyEvent = "key-event",
    /** Mouse event */
    MouseEvent = "mouse-event",
    /** Layout synchronization */
    LayoutSync = "layout-sync",
    /** Configuration update */
    ConfigUpdate = "config-update",
    /** Heartbeat */
    Heartbeat = "heartbeat",
    /** Acknowledgment */
    Ack = "ack",
    /** Error */
    Error = "error"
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
    warpPosition: {
        x: number;
        y: number;
    };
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
    positionOnEdge: number;
    targetPosition?: {
        x: number;
        y: number;
    };
}
/**
 * Synergy client state
 */
export interface SynergyClientState {
    config: SynergyConfig;
    currentScreenId: string;
    cursorPosition: {
        x: number;
        y: number;
    };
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
    cursorPosition?: {
        x: number;
        y: number;
    };
}
/**
 * Default Synergy configuration
 */
export declare const DEFAULT_SYNERGY_CONFIG: SynergyConfig;
/**
 * Create a default screen layout for a single monitor
 */
export declare function createDefaultLayout(computerId: string, screenName?: string): ScreenLayout;
/**
 * Calculate position on target edge based on source position
 */
export declare function calculateWarpPosition(sourceEdge: 'left' | 'right' | 'top' | 'bottom', sourcePosition: number, // 0.0 to 1.0 along edge
targetBounds: RectInt32, targetEdge: 'left' | 'right' | 'top' | 'bottom'): {
    x: number;
    y: number;
};
/**
 * Get opposite edge
 */
export declare function getOppositeEdge(edge: 'left' | 'right' | 'top' | 'bottom'): 'left' | 'right' | 'top' | 'bottom';
/**
 * Check if point is within edge threshold
 */
export declare function isNearEdge(x: number, y: number, bounds: RectInt32, threshold: number): {
    atEdge: boolean;
    edge?: 'left' | 'right' | 'top' | 'bottom';
    position: number;
};
//# sourceMappingURL=types.d.ts.map