/**
 * Synergy Protocol v2 - Core Types
 * Shared between agent (C#) and panel (TypeScript)
 */
/**
 * Synergy protocol message types
 */
export var SynergyMessageType;
(function (SynergyMessageType) {
    /** Cursor position update */
    SynergyMessageType["CursorPosition"] = "cursor-position";
    /** Cursor warp command */
    SynergyMessageType["CursorWarp"] = "cursor-warp";
    /** Screen switch notification */
    SynergyMessageType["ScreenSwitch"] = "screen-switch";
    /** Keyboard event */
    SynergyMessageType["KeyEvent"] = "key-event";
    /** Mouse event */
    SynergyMessageType["MouseEvent"] = "mouse-event";
    /** Layout synchronization */
    SynergyMessageType["LayoutSync"] = "layout-sync";
    /** Configuration update */
    SynergyMessageType["ConfigUpdate"] = "config-update";
    /** Heartbeat */
    SynergyMessageType["Heartbeat"] = "heartbeat";
    /** Acknowledgment */
    SynergyMessageType["Ack"] = "ack";
    /** Error */
    SynergyMessageType["Error"] = "error";
})(SynergyMessageType || (SynergyMessageType = {}));
/**
 * Default Synergy configuration
 */
export const DEFAULT_SYNERGY_CONFIG = {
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
export function createDefaultLayout(computerId, screenName = 'Primary') {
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
export function calculateWarpPosition(sourceEdge, sourcePosition, // 0.0 to 1.0 along edge
targetBounds, targetEdge) {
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
export function getOppositeEdge(edge) {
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
export function isNearEdge(x, y, bounds, threshold) {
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
