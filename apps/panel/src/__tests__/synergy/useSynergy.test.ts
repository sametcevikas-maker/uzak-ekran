import { act, renderHook, waitFor } from '@testing-library/react';
import { useSynergy } from '@/hooks/useSynergy';
import type { SynergyConfig, ScreenLayout, Screen, SynergyPeerState, EdgeDetectionResult } from '@/lib/synergy/types';
import '@testing-library/jest-dom';

// Mock the SynergyManager module - must be done before imports
jest.mock('@/lib/synergy/SynergyManager', () => {
  const createMockManager = () => ({
    enable: jest.fn(),
    disable: jest.fn(),
    toggle: jest.fn(),
    updateConfig: jest.fn(),
    setLayout: jest.fn(),
    setCurrentScreen: jest.fn(),
    registerPeer: jest.fn(),
    unregisterPeer: jest.fn(),
    handleIncomingMessage: jest.fn(),
    updateCursorPosition: jest.fn(),
    sendKeyEvent: jest.fn(),
    setSendCallback: jest.fn(),
    getConfig: jest.fn(() => null),
    getPeers: jest.fn(() => []),
    destroy: jest.fn(),
    on: jest.fn(),
  });

  let currentMock: ReturnType<typeof createMockManager> | null = null;

  return {
    SynergyManager: jest.fn((config) => {
      currentMock = createMockManager();
      currentMock.getConfig.mockReturnValue(config ?? null);
      return currentMock;
    }),
    __getCurrentMock: () => currentMock,
    __resetMock: () => { currentMock = null; },
  };
});

import { SynergyManager } from '@/lib/synergy/SynergyManager';

// Yardımcılar yalnızca yukarıdaki sahte modülde var; tipleri gerçek modülde olmadığı için requireMock ile alınır.
const { __getCurrentMock, __resetMock } = jest.requireMock('@/lib/synergy/SynergyManager') as {
  __getCurrentMock: () => any;
  __resetMock: () => void;
};

describe('useSynergy', () => {
  let mockManager: ReturnType<typeof createMockManager>;

  beforeEach(() => {
    jest.clearAllMocks();
    __resetMock();
  });

  describe('Initialization', () => {
    it('initializes with default state', () => {
      const { result } = renderHook(() => useSynergy());

      expect(result.current.isEnabled).toBe(false);
      expect(result.current.config).toBeNull();
      expect(result.current.layout).toBeNull();
      expect(result.current.currentScreenId).toBeNull();
      expect(result.current.peers).toEqual([]);
      expect(result.current.lastEdgeResult).toBeNull();
    });

    it('creates SynergyManager with initial config', () => {
      const initialConfig = { edgeThreshold: 10, debounceMs: 100 };
      renderHook(() => useSynergy(initialConfig));

      expect(SynergyManager).toHaveBeenCalledWith(initialConfig);
    });

    it('sets up event listeners on mount', () => {
      renderHook(() => useSynergy());

      const createdMock = __getCurrentMock();
      expect(createdMock).not.toBeNull();
      expect(createdMock!.on).toHaveBeenCalledWith('enabledChanged', expect.any(Function));
      expect(createdMock!.on).toHaveBeenCalledWith('layoutChanged', expect.any(Function));
      expect(createdMock!.on).toHaveBeenCalledWith('peerConnected', expect.any(Function));
      expect(createdMock!.on).toHaveBeenCalledWith('peerDisconnected', expect.any(Function));
      expect(createdMock!.on).toHaveBeenCalledWith('screenSwitch', expect.any(Function));
    });

    it('destroys manager on unmount', () => {
      const { unmount } = renderHook(() => useSynergy());
      unmount();

      const createdMock = __getCurrentMock();
      expect(createdMock!.destroy).toHaveBeenCalled();
    });
  });

  describe('State Updates via Events', () => {
    const setupHook = () => {
      const { result } = renderHook(() => useSynergy());
      const createdMock = __getCurrentMock()!;
      return { result, createdMock };
    };

    it('updates isEnabled when enabledChanged event fires', () => {
      const { result, createdMock } = setupHook();

      expect(result.current.isEnabled).toBe(false);

      const enabledChangedHandler = (createdMock.on as jest.Mock).mock.calls
        .find(call => call[0] === 'enabledChanged')?.[1];

      act(() => {
        enabledChangedHandler?.(true);
      });

      expect(result.current.isEnabled).toBe(true);
    });

    it('updates config when enabledChanged event fires', () => {
      const { result, createdMock } = setupHook();

      const mockConfig = { enabled: true, edgeThreshold: 5 } as SynergyConfig;
      createdMock.getConfig.mockReturnValue(mockConfig);

      const enabledChangedHandler = (createdMock.on as jest.Mock).mock.calls
        .find(call => call[0] === 'enabledChanged')?.[1];

      act(() => {
        enabledChangedHandler?.(true);
      });

      expect(result.current.config).toEqual(mockConfig);
    });

    it('updates layout and currentScreenId when layoutChanged event fires', () => {
      const { result, createdMock } = setupHook();

      const mockLayout = {
        screens: [{ id: 'screen-1' } as Screen],
        currentScreenId: 'screen-1',
        version: 1,
      } as ScreenLayout;

      const layoutChangedHandler = (createdMock.on as jest.Mock).mock.calls
        .find(call => call[0] === 'layoutChanged')?.[1];

      act(() => {
        layoutChangedHandler?.(mockLayout);
      });

      expect(result.current.layout).toEqual(mockLayout);
      expect(result.current.currentScreenId).toBe('screen-1');
    });

    it('updates peers when peerConnected event fires', () => {
      const { result, createdMock } = setupHook();

      const mockPeers = [{ computerId: 'peer-1', screenId: 'screen-1', lastSeen: Date.now() }] as SynergyPeerState[];
      createdMock.getPeers.mockReturnValue(mockPeers);

      const peerConnectedHandler = (createdMock.on as jest.Mock).mock.calls
        .find(call => call[0] === 'peerConnected')?.[1];

      act(() => {
        peerConnectedHandler?.({ computerId: 'peer-1', screenId: 'screen-1', lastSeen: Date.now() });
      });

      expect(result.current.peers).toEqual(mockPeers);
    });

    it('updates peers when peerDisconnected event fires', () => {
      const { result, createdMock } = setupHook();

      const mockPeersWithPeer = [{ computerId: 'peer-1', screenId: 'screen-1', lastSeen: Date.now() }] as SynergyPeerState[];
      const mockPeersEmpty = [] as SynergyPeerState[];

      // First call returns peer, second call returns empty
      createdMock.getPeers
        .mockReturnValueOnce(mockPeersWithPeer)
        .mockReturnValueOnce(mockPeersEmpty);

      // First add a peer
      const peerConnectedHandler = (createdMock.on as jest.Mock).mock.calls
        .find(call => call[0] === 'peerConnected')?.[1];
      act(() => {
        peerConnectedHandler?.({ computerId: 'peer-1', screenId: 'screen-1', lastSeen: Date.now() });
      });
      expect(result.current.peers).toHaveLength(1);

      // Then disconnect
      const peerDisconnectedHandler = (createdMock.on as jest.Mock).mock.calls
        .find(call => call[0] === 'peerDisconnected')?.[1];
      act(() => {
        peerDisconnectedHandler?.('peer-1');
      });

      expect(result.current.peers).toEqual([]);
    });

    it('updates currentScreenId and lastEdgeResult on screenSwitch event', () => {
      const { result, createdMock } = setupHook();

      const screenSwitchHandler = (createdMock.on as jest.Mock).mock.calls
        .find(call => call[0] === 'screenSwitch')?.[1];

      const switchMsg = {
        fromScreenId: 'screen-1',
        toScreenId: 'screen-2',
        edge: 'right',
        warpPosition: { x: 1920, y: 540 },
      };

      act(() => {
        screenSwitchHandler?.(switchMsg);
      });

      expect(result.current.currentScreenId).toBe('screen-2');
      expect(result.current.lastEdgeResult).toEqual({
        atEdge: true,
        edge: 'right',
        targetScreenId: 'screen-2',
        positionOnEdge: 0.5,
        targetPosition: { x: 1920, y: 540 },
      });
    });
  });

  describe('Actions', () => {
    const setupHook = () => {
      const { result } = renderHook(() => useSynergy());
      const createdMock = __getCurrentMock()!;
      return { result, createdMock };
    };

    it('enable calls manager.enable', () => {
      const { result, createdMock } = setupHook();

      act(() => {
        result.current.enable();
      });

      expect(createdMock.enable).toHaveBeenCalled();
    });

    it('disable calls manager.disable', () => {
      const { result, createdMock } = setupHook();

      act(() => {
        result.current.disable();
      });

      expect(createdMock.disable).toHaveBeenCalled();
    });

    it('toggle calls manager.toggle', () => {
      const { result, createdMock } = setupHook();

      act(() => {
        result.current.toggle();
      });

      expect(createdMock.toggle).toHaveBeenCalled();
    });

    it('updateConfig calls manager.updateConfig and updates local config', () => {
      const { result, createdMock } = setupHook();

      const updatedConfig = { edgeThreshold: 20 } as Partial<SynergyConfig>;
      const newFullConfig = { enabled: true, edgeThreshold: 20 } as SynergyConfig;
      createdMock.getConfig.mockReturnValue(newFullConfig);

      act(() => {
        result.current.updateConfig(updatedConfig);
      });

      expect(createdMock.updateConfig).toHaveBeenCalledWith(updatedConfig);
      expect(result.current.config).toEqual(newFullConfig);
    });

    it('setLayout calls manager.setLayout', () => {
      const { result, createdMock } = setupHook();
      const newLayout = { screens: [], currentScreenId: 'screen-1', version: 2 } as ScreenLayout;

      act(() => {
        result.current.setLayout(newLayout);
      });

      expect(createdMock.setLayout).toHaveBeenCalledWith(newLayout);
    });

    it('setCurrentScreen calls manager.setCurrentScreen and updates local state', () => {
      const { result, createdMock } = setupHook();

      act(() => {
        result.current.setCurrentScreen('screen-2');
      });

      expect(createdMock.setCurrentScreen).toHaveBeenCalledWith('screen-2');
      expect(result.current.currentScreenId).toBe('screen-2');
    });

    it('registerPeer calls manager.registerPeer', () => {
      const { result, createdMock } = setupHook();
      const peer = { computerId: 'peer-1', screenId: 'screen-1', lastSeen: Date.now() } as SynergyPeerState;

      act(() => {
        result.current.registerPeer(peer);
      });

      expect(createdMock.registerPeer).toHaveBeenCalledWith(peer);
    });

    it('unregisterPeer calls manager.unregisterPeer', () => {
      const { result, createdMock } = setupHook();

      act(() => {
        result.current.unregisterPeer('peer-1');
      });

      expect(createdMock.unregisterPeer).toHaveBeenCalledWith('peer-1');
    });

    it('handleMessage calls manager.handleIncomingMessage', () => {
      const { result, createdMock } = setupHook();
      const data = new Uint8Array([1, 2, 3, 4]);

      act(() => {
        result.current.handleMessage(data);
      });

      expect(createdMock.handleIncomingMessage).toHaveBeenCalledWith(data);
    });

    it('updateCursorPosition calls manager.updateCursorPosition', () => {
      const { result, createdMock } = setupHook();

      act(() => {
        result.current.updateCursorPosition(100, 200);
      });

      expect(createdMock.updateCursorPosition).toHaveBeenCalledWith(100, 200);
    });

    it('sendKeyEvent calls manager.sendKeyEvent', () => {
      const { result, createdMock } = setupHook();

      act(() => {
        result.current.sendKeyEvent(65, ['ctrl'], true);
      });

      expect(createdMock.sendKeyEvent).toHaveBeenCalledWith(65, ['ctrl'], true);
    });

    it('setSendCallback calls manager.setSendCallback', () => {
      const { result, createdMock } = setupHook();
      const callback = (data: Uint8Array) => {};

      act(() => {
        result.current.setSendCallback(callback);
      });

      expect(createdMock.setSendCallback).toHaveBeenCalledWith(callback);
    });
  });

  describe('Re-render Behavior', () => {
    it('returns stable function references', () => {
      const { result, rerender } = renderHook(() => useSynergy());

      const firstEnable = result.current.enable;
      const firstDisable = result.current.disable;
      const firstToggle = result.current.toggle;

      rerender();

      expect(result.current.enable).toBe(firstEnable);
      expect(result.current.disable).toBe(firstDisable);
      expect(result.current.toggle).toBe(firstToggle);
    });

    it('recreates manager when initialConfig changes', () => {
      const { rerender } = renderHook(
        ({ config }) => useSynergy(config),
        { initialProps: { config: { edgeThreshold: 5 } } }
      );

      expect(SynergyManager).toHaveBeenCalledTimes(1);

      rerender({ config: { edgeThreshold: 10 } });

      expect(SynergyManager).toHaveBeenCalledTimes(2);
      expect(SynergyManager).toHaveBeenLastCalledWith({ edgeThreshold: 10 });
    });
  });

  describe('Cleanup', () => {
    it('cleans up event listeners on unmount', () => {
      const { unmount } = renderHook(() => useSynergy());

      unmount();

      const createdMock = __getCurrentMock();
      expect(createdMock!.destroy).toHaveBeenCalled();
    });

    it('does not update state after unmount', () => {
      const { result, unmount } = renderHook(() => useSynergy());

      unmount();

      // Try to trigger an event after unmount
      const createdMock = __getCurrentMock();
      const enabledChangedHandler = (createdMock!.on as jest.Mock).mock.calls
        .find(call => call[0] === 'enabledChanged')?.[1];

      act(() => {
        enabledChangedHandler?.(true);
      });

      // State should not update (no error thrown)
      expect(result.current.isEnabled).toBe(false);
    });
  });
});

// Type helper for createMockManager
function createMockManager() {
  return {
    enable: jest.fn(),
    disable: jest.fn(),
    toggle: jest.fn(),
    updateConfig: jest.fn(),
    setLayout: jest.fn(),
    setCurrentScreen: jest.fn(),
    registerPeer: jest.fn(),
    unregisterPeer: jest.fn(),
    handleIncomingMessage: jest.fn(),
    updateCursorPosition: jest.fn(),
    sendKeyEvent: jest.fn(),
    setSendCallback: jest.fn(),
    getConfig: jest.fn(() => null),
    getPeers: jest.fn(() => []),
    destroy: jest.fn(),
    on: jest.fn(),
  };
}
