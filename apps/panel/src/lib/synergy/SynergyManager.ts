/**
 * Synergy Manager - Client-side logic for Panel
 * Handles Synergy protocol messages, cursor tracking, and layout management
 */

import { EventEmitter } from 'events';
import type {
  SynergyConfig,
  ScreenLayout,
  Screen,
  ScreenPosition,
  RectInt32,
  CursorPositionPayload,
  CursorWarpPayload,
  ScreenSwitchPayload,
  KeyEventPayload,
  LayoutSyncPayload,
  ConfigUpdatePayload,
  HeartbeatPayload,
  EdgeDetectionResult,
  SynergyPeerState,
  WarpPosition,
} from './types';
import { SynergyMessageType } from './types';
import { SynergyProtocol, SynergyMessageRouter, serialize, deserialize } from './protocol';

type SynergyEventMap = {
  cursorPosition: [CursorPositionPayload];
  cursorWarp: [CursorWarpPayload];
  screenSwitch: [ScreenSwitchPayload];
  keyEvent: [KeyEventPayload];
  layoutSync: [LayoutSyncPayload];
  configUpdate: [SynergyConfig];
  heartbeat: [HeartbeatPayload];
  peerConnected: [SynergyPeerState];
  peerDisconnected: [string];
  enabledChanged: [boolean];
  layoutChanged: [ScreenLayout];
  error: [Error];
};

export class SynergyManager extends EventEmitter<SynergyEventMap> {
  private config: SynergyConfig;
  private currentLayout: ScreenLayout | null = null;
  private currentScreenId: string | null = null;
  private router: SynergyMessageRouter;
  private peers: Map<string, SynergyPeerState> = new Map();
  private isEnabled = false;
  private sendMessageCallback: ((data: Uint8Array) => void) | null = null;
  private heartbeatInterval: ReturnType<typeof setInterval> | null = null;
  private lastCursorPosition: { x: number; y: number } = { x: 0, y: 0 };
  private lastCursorUpdate: number = 0;
  private cursorUpdateThrottle: ReturnType<typeof setTimeout> | null = null;

  constructor(config?: Partial<SynergyConfig>) {
    super();
    this.config = {
      ...SynergyDefaults.defaultConfig(),
      ...config,
    };
    this.router = new SynergyMessageRouter();
    this.setupHandlers();
  }

  private setupHandlers(): void {
    this.router.on(SynergyMessageType.CursorPosition, async (payload, messageId) => {
      const cursorPos = JSON.parse(new TextDecoder().decode(payload)) as CursorPositionPayload;
      this.handleCursorPosition(cursorPos);
    });

    this.router.on(SynergyMessageType.CursorWarp, async (payload, messageId) => {
      const warp = JSON.parse(new TextDecoder().decode(payload)) as CursorWarpPayload;
      this.emit('cursorWarp', warp);
    });

    this.router.on(SynergyMessageType.ScreenSwitch, async (payload, messageId) => {
      const switchMsg = JSON.parse(new TextDecoder().decode(payload)) as ScreenSwitchPayload;
      this.handleScreenSwitch(switchMsg);
    });

    this.router.on(SynergyMessageType.KeyEvent, async (payload, messageId) => {
      const keyEvent = JSON.parse(new TextDecoder().decode(payload)) as KeyEventPayload;
      this.emit('keyEvent', keyEvent);
    });

    this.router.on(SynergyMessageType.LayoutSync, async (payload, messageId) => {
      const layoutMsg = JSON.parse(new TextDecoder().decode(payload)) as LayoutSyncPayload;
      if (layoutMsg.layout) {
        this.currentLayout = layoutMsg.layout;
        this.emit('layoutChanged', layoutMsg.layout);
      }
    });

    this.router.on(SynergyMessageType.ConfigUpdate, async (payload, messageId) => {
      const configMsg = JSON.parse(new TextDecoder().decode(payload)) as ConfigUpdatePayload;
      if (configMsg.config) {
        this.updateConfig(configMsg.config);
      }
    });

    this.router.on(SynergyMessageType.Heartbeat, async (payload, messageId) => {
      const heartbeat = JSON.parse(new TextDecoder().decode(payload)) as HeartbeatPayload;
      this.handleHeartbeat(heartbeat);
    });
  }

  /**
   * Set the callback for sending messages to the agent
   */
  setSendCallback(callback: (data: Uint8Array) => void): void {
    this.sendMessageCallback = callback;
  }

  /**
   * Enable Synergy mode
   */
  enable(): void {
    if (this.isEnabled) return;
    this.isEnabled = true;
    this.config.enabled = true;
    this.startHeartbeat();
    this.emit('enabledChanged', true);
  }

  /**
   * Disable Synergy mode
   */
  disable(): void {
    if (!this.isEnabled) return;
    this.isEnabled = false;
    this.config.enabled = false;
    this.stopHeartbeat();
    this.emit('enabledChanged', false);
  }

  /**
   * Toggle Synergy mode
   */
  toggle(): void {
    if (this.isEnabled) this.disable();
    else this.enable();
  }

  /**
   * Update configuration
   */
  updateConfig(config: Partial<SynergyConfig>): void {
    this.config = { ...this.config, ...config };
    this.emit('configUpdate', this.config);
  }

  /**
   * Get current configuration
   */
  getConfig(): SynergyConfig {
    return { ...this.config };
  }

  /**
   * Set the current screen layout
   */
  setLayout(layout: ScreenLayout): void {
    this.currentLayout = layout;
    this.currentScreenId = layout.currentScreenId;
    this.config.layout = layout;
    this.emit('layoutChanged', layout);
    this.broadcastLayoutSync();
  }

  /**
   * Get current layout
   */
  getLayout(): ScreenLayout | null {
    return this.currentLayout;
  }

  /**
   * Set current active screen
   */
  setCurrentScreen(screenId: string): void {
    if (this.currentLayout && this.currentLayout.screens.some((s) => s.id === screenId)) {
      this.currentScreenId = screenId;
      this.currentLayout.currentScreenId = screenId;
      this.broadcastLayoutSync();
    }
  }

  /**
   * Register a remote peer
   */
  registerPeer(peer: SynergyPeerState): void {
    this.peers.set(peer.computerId, peer);
    this.emit('peerConnected', peer);
  }

  /**
   * Unregister a remote peer
   */
  unregisterPeer(computerId: string): void {
    this.peers.delete(computerId);
    this.emit('peerDisconnected', computerId);
  }

  /**
   * Get all registered peers
   */
  getPeers(): SynergyPeerState[] {
    return Array.from(this.peers.values());
  }

  /**
   * Handle incoming cursor position from peer
   */
  private handleCursorPosition(cursorPos: CursorPositionPayload): void {
    const peer = this.peers.get(cursorPos.screenId);
    if (peer) {
      peer.cursorPosition = { x: cursorPos.x, y: cursorPos.y };
      peer.lastSeen = Date.now();
    }
    this.emit('cursorPosition', cursorPos);
  }

  /**
   * Handle screen switch from peer
   */
  private handleScreenSwitch(switchMsg: ScreenSwitchPayload): void {
    if (switchMsg.fromScreenId === this.currentScreenId) {
      this.currentScreenId = switchMsg.toScreenId;
      if (this.currentLayout) {
        this.currentLayout.currentScreenId = switchMsg.toScreenId;
      }
      this.emit('screenSwitch', switchMsg);
    }
  }

  /**
   * Handle heartbeat from peer
   */
  private handleHeartbeat(heartbeat: HeartbeatPayload): void {
    const peer = this.peers.get(heartbeat.clientId);
    if (peer) {
      peer.lastSeen = heartbeat.timestamp;
    }
  }

  /**
   * Send cursor position to peers
   */
  sendCursorPosition(x: number, y: number): void {
    if (!this.isEnabled || !this.currentScreenId || !this.sendMessageCallback) return;

    const data = SynergyProtocol.createCursorPosition(this.currentScreenId, x, y);
    this.sendMessageCallback(data);
  }

  /**
   * Send cursor warp to target
   */
  sendCursorWarp(targetScreenId: string, x: number, y: number, relative: boolean, sourceScreenId: string): void {
    if (!this.isEnabled || !this.sendMessageCallback) return;

    const data = SynergyProtocol.createCursorWarp(targetScreenId, x, y, relative, sourceScreenId);
    this.sendMessageCallback(data);
  }

  /**
   * Send screen switch notification
   */
  sendScreenSwitch(fromScreenId: string, toScreenId: string, edge: string, warpX: number, warpY: number): void {
    if (!this.isEnabled || !this.sendMessageCallback) return;

    const data = SynergyProtocol.createScreenSwitch(fromScreenId, toScreenId, edge, warpX, warpY);
    this.sendMessageCallback(data);
  }

  /**
   * Send key event (for focus follows mouse)
   */
  sendKeyEvent(keyCode: number, modifiers: string[], down: boolean): void {
    if (!this.isEnabled || !this.config.focusFollowsMouse || !this.sendMessageCallback) return;

    const data = SynergyProtocol.createKeyEvent(keyCode, modifiers, down);
    this.sendMessageCallback(data);
  }

  /**
   * Broadcast layout sync to peers
   */
  broadcastLayoutSync(): void {
    if (this.currentLayout && this.sendMessageCallback) {
      const data = SynergyProtocol.createLayoutSync(this.currentLayout);
      this.sendMessageCallback(data);
    }
  }

  /**
   * Process incoming message from data channel
   */
  handleIncomingMessage(data: Uint8Array): void {
    const result = deserialize(data);
    if (!result) return;

    this.router.route(result.type, new TextEncoder().encode(result.payload), result.messageId);
  }

  /**
   * Start heartbeat interval
   */
  private startHeartbeat(): void {
    if (this.heartbeatInterval) return;

    this.heartbeatInterval = setInterval(() => {
      if (this.isEnabled && this.sendMessageCallback) {
        const clientId = 'panel-' + (navigator.userAgent?.slice(0, 8) ?? 'unknown');
        const data = SynergyProtocol.createHeartbeat(clientId);
        this.sendMessageCallback(data);

        // Clean up stale peers
        const now = Date.now();
        for (const [computerId, peer] of Array.from(this.peers.entries())) {
          if (now - peer.lastSeen > 15000) { // 15 second timeout
            this.peers.delete(computerId);
            this.emit('peerDisconnected', computerId);
          }
        }
      }
    }, 5000);
  }

  /**
   * Stop heartbeat interval
   */
  private stopHeartbeat(): void {
    if (this.heartbeatInterval) {
      clearInterval(this.heartbeatInterval);
      this.heartbeatInterval = null;
    }
  }

  /**
   * Check if cursor is near screen edge
   * Returns edge detection result if at edge with adjacent screen
   */
  checkEdge(cursorX: number, cursorY: number): EdgeDetectionResult | null {
    if (!this.config.enabled || !this.config.warpEnabled) return null;
    if (!this.currentLayout || !this.currentScreenId) return null;

    // Debounce check
    const now = Date.now();
    if (now - (this.lastCursorUpdate ?? 0) < this.config.debounceMs) {
      if (
        Math.abs(cursorX - this.lastCursorPosition.x) < 2 &&
        Math.abs(cursorY - this.lastCursorPosition.y) < 2
      ) {
        return null;
      }
    }

    const currentScreen = this.currentLayout.screens.find((s) => s.id === this.currentScreenId);
    if (!currentScreen) return null;

    const bounds = currentScreen.bounds;
    const threshold = this.config.edgeThreshold;

    // Check edges
    let edge: 'left' | 'right' | 'top' | 'bottom' | null = null;
    let position = 0.5;

    if (cursorX - bounds.left <= threshold) {
      edge = 'left';
      position = bounds.height > 0 ? (cursorY - bounds.top) / bounds.height : 0.5;
    } else if (bounds.right - cursorX <= threshold) {
      edge = 'right';
      position = bounds.height > 0 ? (cursorY - bounds.top) / bounds.height : 0.5;
    } else if (cursorY - bounds.top <= threshold) {
      edge = 'top';
      position = bounds.width > 0 ? (cursorX - bounds.left) / bounds.width : 0.5;
    } else if (bounds.bottom - cursorY <= threshold) {
      edge = 'bottom';
      position = bounds.width > 0 ? (cursorX - bounds.left) / bounds.width : 0.5;
    }

    if (!edge) return null;

    position = Math.max(0, Math.min(1, position));

    // Find adjacent screen
    const targetScreen = this.getAdjacentScreen(this.currentScreenId, edge);
    if (!targetScreen) return null;

    // Calculate target position
    const targetBounds = targetScreen.bounds;
    const oppositeEdge = this.getOppositeEdge(edge);
    const warpPosition = this.calculateWarpPosition(edge, position, targetBounds, oppositeEdge);

    this.lastCursorPosition = { x: cursorX, y: cursorY };
    this.lastCursorUpdate = now;

    return {
      atEdge: true,
      edge,
      targetScreenId: targetScreen.id,
      positionOnEdge: position,
      targetPosition: warpPosition,
    };
  }

  /**
   * Get adjacent screen in direction
   */
  private getAdjacentScreen(screenId: string, direction: string): Screen | null {
    if (!this.currentLayout) return null;

    const screen = this.currentLayout.screens.find((s) => s.id === screenId);
    if (!screen) return null;

    const pos = screen.position;
    let targetId: string | undefined;

    switch (direction) {
      case 'left':
        targetId = pos.leftOf;
        break;
      case 'right':
        targetId = pos.rightOf;
        break;
      case 'top':
        targetId = pos.above;
        break;
      case 'bottom':
        targetId = pos.below;
        break;
    }

    if (!targetId) return null;
    return this.currentLayout.screens.find((s) => s.id === targetId) ?? null;
  }

  /**
   * Calculate warp position on target screen
   */
  private calculateWarpPosition(
    sourceEdge: 'left' | 'right' | 'top' | 'bottom',
    sourcePosition: number,
    targetBounds: RectInt32,
    targetEdge: 'left' | 'right' | 'top' | 'bottom'
  ): WarpPosition {
    const clampedPosition = Math.max(0, Math.min(1, sourcePosition));

    switch (targetEdge) {
      case 'left':
        return {
          x: targetBounds.left,
          y: targetBounds.top + Math.round(clampedPosition * targetBounds.height),
        };
      case 'right':
        return {
          x: targetBounds.right,
          y: targetBounds.top + Math.round(clampedPosition * targetBounds.height),
        };
      case 'top':
        return {
          x: targetBounds.left + Math.round(clampedPosition * targetBounds.width),
          y: targetBounds.top,
        };
      case 'bottom':
        return {
          x: targetBounds.left + Math.round(clampedPosition * targetBounds.width),
          y: targetBounds.bottom,
        };
    }
  }

  /**
   * Get opposite edge
   */
  private getOppositeEdge(edge: string): 'left' | 'right' | 'top' | 'bottom' {
    switch (edge) {
      case 'left': return 'right';
      case 'right': return 'left';
      case 'top': return 'bottom';
      case 'bottom': return 'top';
      default: return 'right';
    }
  }

  /**
   * Handle edge crossing - initiate screen switch
   */
  async handleEdgeCrossing(edgeResult: EdgeDetectionResult): Promise<void> {
    if (!edgeResult.targetScreenId || !edgeResult.targetPosition || !this.currentScreenId) return;

    const fromScreenId = this.currentScreenId;
    const toScreenId = edgeResult.targetScreenId;
    const edge = edgeResult.edge ?? 'right';

    // Update local state
    this.currentScreenId = toScreenId;
    if (this.currentLayout) {
      this.currentLayout.currentScreenId = toScreenId;
    }

    // Notify peers
    this.sendScreenSwitch(
      fromScreenId,
      toScreenId,
      edge,
      edgeResult.targetPosition.x,
      edgeResult.targetPosition.y
    );

    // Send cursor warp to target
    this.sendCursorWarp(
      toScreenId,
      edgeResult.targetPosition.x,
      edgeResult.targetPosition.y,
      true,
      fromScreenId
    );

    this.emit('screenSwitch', {
      fromScreenId,
      toScreenId,
      edge,
      warpPosition: edgeResult.targetPosition,
    } as ScreenSwitchPayload);
  }

  /**
   * Throttled cursor position update
   */
  updateCursorPosition(x: number, y: number): void {
    if (this.cursorUpdateThrottle) return;

    this.cursorUpdateThrottle = setTimeout(() => {
      this.cursorUpdateThrottle = null;
      this.lastCursorPosition = { x, y };

      // Check for edge crossing
      const edgeResult = this.checkEdge(x, y);
      if (edgeResult?.atEdge && edgeResult.targetScreenId) {
        this.handleEdgeCrossing(edgeResult);
      } else {
        this.sendCursorPosition(x, y);
      }
    }, 16); // ~60fps
  }

  /**
   * Cleanup
   */
  destroy(): void {
    this.stopHeartbeat();
    this.router.clear();
    this.removeAllListeners();
  }
}

// Re-export defaults
import { SynergyDefaults } from './types';