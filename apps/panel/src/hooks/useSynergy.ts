/**
 * useSynergy Hook - React hook for Synergy state management
 */

import { useState, useEffect, useCallback, useRef } from 'react';
import { SynergyManager } from '@/lib/synergy/SynergyManager';
import type { SynergyConfig, ScreenLayout, Screen, SynergyPeerState, EdgeDetectionResult } from '@/lib/synergy/types';

export function useSynergy(initialConfig?: Partial<SynergyConfig>) {
  const managerRef = useRef<SynergyManager | null>(null);
  const [isEnabled, setIsEnabled] = useState(false);
  const [config, setConfig] = useState<SynergyConfig | null>(null);
  const [layout, setLayout] = useState<ScreenLayout | null>(null);
  const [currentScreenId, setCurrentScreenId] = useState<string | null>(null);
  const [peers, setPeers] = useState<SynergyPeerState[]>([]);
  const [lastEdgeResult, setLastEdgeResult] = useState<EdgeDetectionResult | null>(null);

  // Initialize manager
  useEffect(() => {
    const manager = new SynergyManager(initialConfig);
    managerRef.current = manager;

    // Set up event listeners
    manager.on('enabledChanged', (enabled) => {
      setIsEnabled(enabled);
      setConfig(manager.getConfig());
    });

    manager.on('layoutChanged', (newLayout) => {
      setLayout(newLayout);
      setCurrentScreenId(newLayout.currentScreenId);
    });

    manager.on('peerConnected', (peer) => {
      setPeers(manager.getPeers());
    });

    manager.on('peerDisconnected', () => {
      setPeers(manager.getPeers());
    });

    manager.on('screenSwitch', (switchMsg) => {
      setCurrentScreenId(switchMsg.toScreenId);
      setLastEdgeResult({
        atEdge: true,
        edge: switchMsg.edge as 'left' | 'right' | 'top' | 'bottom',
        targetScreenId: switchMsg.toScreenId,
        positionOnEdge: 0.5,
        targetPosition: switchMsg.warpPosition,
      });
    });

    // Initialize with current config
    setConfig(manager.getConfig());

    return () => {
      manager.destroy();
    };
  }, [initialConfig]);

  // Set send callback for WebRTC data channel
  const setSendCallback = useCallback((callback: (data: Uint8Array) => void) => {
    managerRef.current?.setSendCallback(callback);
  }, []);

  // Enable/disable Synergy
  const enable = useCallback(() => {
    managerRef.current?.enable();
  }, []);

  const disable = useCallback(() => {
    managerRef.current?.disable();
  }, []);

  const toggle = useCallback(() => {
    managerRef.current?.toggle();
  }, []);

  // Update config
  const updateConfig = useCallback((newConfig: Partial<SynergyConfig>) => {
    managerRef.current?.updateConfig(newConfig);
    setConfig(managerRef.current?.getConfig() ?? null);
  }, []);

  // Set layout
  const setLayoutData = useCallback((newLayout: ScreenLayout) => {
    managerRef.current?.setLayout(newLayout);
  }, []);

  // Set current screen
  const setCurrentScreen = useCallback((screenId: string) => {
    managerRef.current?.setCurrentScreen(screenId);
    setCurrentScreenId(screenId);
  }, []);

  // Register/unregister peer
  const registerPeer = useCallback((peer: SynergyPeerState) => {
    managerRef.current?.registerPeer(peer);
  }, []);

  const unregisterPeer = useCallback((computerId: string) => {
    managerRef.current?.unregisterPeer(computerId);
  }, []);

  // Handle incoming message from data channel
  const handleMessage = useCallback((data: Uint8Array) => {
    managerRef.current?.handleIncomingMessage(data);
  }, []);

  // Update cursor position (throttled)
  const updateCursorPosition = useCallback((x: number, y: number) => {
    managerRef.current?.updateCursorPosition(x, y);
  }, []);

  // Send key event
  const sendKeyEvent = useCallback((keyCode: number, modifiers: string[], down: boolean) => {
    managerRef.current?.sendKeyEvent(keyCode, modifiers, down);
  }, []);

  return {
    // State
    isEnabled,
    config,
    layout,
    currentScreenId,
    peers,
    lastEdgeResult,

    // Actions
    enable,
    disable,
    toggle,
    updateConfig,
    setLayout: setLayoutData,
    setCurrentScreen,
    registerPeer,
    unregisterPeer,
    handleMessage,
    updateCursorPosition,
    sendKeyEvent,
    setSendCallback,
  };
}