'use client';

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, ReactNode } from 'react';
import { io, type Socket } from 'socket.io-client';
import { mayUseComputers, useAppStore } from '@/store';
import { closeSocket } from '@/lib/signaling';
import { refreshSession } from '@/lib/auth';
import { controlPlaneUrl } from '@/lib/controlPlane';
import { SHARING_CHANGED } from '@/lib/sharing';
import type { Computer } from '@/types';

// The server ends a connection it has just let in no more often than this.
const ENDED_AGAIN_MS = 10_000;

interface SocketContextValue {
  socket: Socket | null;
  connected: boolean;
  connect: (url: string, token: string) => void;
  disconnect: () => void;
  emit: (event: string, data: any) => void;
  on: (event: string, handler: (data: any) => void) => void;
  off: (event: string, handler?: (data: any) => void) => void;
}

/** The notice that the server cannot be reached; it goes once it can. */
const AWAY = 'server-away';

const SocketContext = createContext<SocketContextValue | null>(null);

/**
 * Keeps one Socket.IO connection to the control plane while signed in.
 *
 * The socket reconnects on its own (for example after a control plane
 * restart), so connect() never opens a second one while the first is
 * connected or still retrying; a token change only updates the token the
 * next (re)connect sends.
 */
export function SocketProvider({ children }: { children: ReactNode }) {
  const socketRef = useRef<Socket | null>(null);
  const urlRef = useRef<string | null>(null);
  const tokenRef = useRef<string | null>(null);
  const askedRef = useRef(0);
  const [connected, setConnected] = useState(false);
  const allowed = useAppStore(mayUseComputers);
  const token = useAppStore((s) => s.auth.token);

  const disconnect = useCallback(() => {
    const socket = socketRef.current;
    socketRef.current = null;
    urlRef.current = null;
    if (socket) closeSocket(socket);
    setConnected(false);
  }, []);

  const connect = useCallback((url: string, token: string) => {
    tokenRef.current = token;

    const existing = socketRef.current;
    if (existing && urlRef.current === url && (existing.connected || existing.active)) {
      return;
    }
    // A socket for another server, or one that stopped retrying (the server
    // closed it), is replaced; never left running next to the new one.
    if (existing) closeSocket(existing);

    // Connect to the signaling namespace; the token goes in the v4 auth payload.
    // auth is a function so every reconnect sends the latest token.
    const signalingUrl = url.replace(/\/$/, '') + '/signaling';
    const socket = io(signalingUrl, {
      auth: (cb) => cb({ token: tokenRef.current }),
      transports: ['websocket', 'polling'],
      reconnection: true,
      // Keep retrying until the control plane is back; one socket, 5 s apart at most.
      reconnectionAttempts: Infinity,
      reconnectionDelay: 1000,
      reconnectionDelayMax: 5000,
      timeout: 10000,
    });
    socketRef.current = socket;
    urlRef.current = url;

    // One notification per outage, not one per reconnection attempt.
    let errorShown = false;

    socket.on('connect', () => {
      console.log('Socket connected');
      errorShown = false;
      const { notifications, removeNotification } = useAppStore.getState();
      notifications.filter((n) => n.key === AWAY).forEach((n) => removeNotification(n.id));
      setConnected(true);
    });

    socket.on('disconnect', (reason: string) => {
      console.log('Socket disconnected:', reason);
      setConnected(false);
      // The server ended it: the account has a new password, or is gone. New
      // tokens open another socket; without them this signs out.
      if (reason === 'io server disconnect' && Date.now() - askedRef.current > ENDED_AGAIN_MS) {
        askedRef.current = Date.now();
        void refreshSession();
      }
    });

    socket.on('connect_error', (error: Error) => {
      console.error('Socket connection error:', error);
      if (errorShown) return;
      errorShown = true;
      useAppStore.getState().addNotification({
        key: AWAY,
        type: 'error',
        title: 'Bağlantı Hatası',
        message: 'Sunucuya bağlanılamadı. Yeniden deneniyor...',
      });
    });

    // Computer events
    socket.on('computers:list', (computers: Computer[]) => {
      useAppStore.getState().setComputers(computers);
    });

    socket.on('computer:added', (computer: Computer) => {
      useAppStore.getState().updateComputer(computer.id, computer);
    });

    socket.on('computer:updated', (update: { id: string; data: Partial<Computer> }) => {
      useAppStore.getState().updateComputer(update.id, update.data);
    });

    socket.on('computer:removed', (_id: string) => {
      // Computer removed - could show notification
    });

    socket.on('computer:status', (update: { id: string; online: boolean; stats?: any }) => {
      useAppStore.getState().updateComputer(update.id, { online: update.online, stats: update.stats });
    });

    // Permissions between accounts: it only says that something is new.
    const sharingChanged = () => window.dispatchEvent(new Event(SHARING_CHANGED));
    socket.on('sharing-changed', sharingChanged);
    socket.on('connect', sharingChanged);

    // Error events
    socket.on('error', (error: { code: string; message: string }) => {
      useAppStore.getState().addNotification({
        type: 'error',
        title: 'Hata',
        message: error.message,
      });
    });
  }, []);

  const emit = useCallback((event: string, data: any) => {
    socketRef.current?.emit(event, data);
  }, []);

  const on = useCallback((event: string, handler: (data: any) => void) => {
    socketRef.current?.on(event, handler);
  }, []);

  const off = useCallback((event: string, handler?: (data: any) => void) => {
    socketRef.current?.off(event, handler);
  }, []);

  // Connect while signed in; a refreshed token reuses the open socket.
  useEffect(() => {
    if (allowed && token) {
      connect(controlPlaneUrl(), token);
    } else {
      disconnect();
    }
  }, [allowed, token, connect, disconnect]);

  // Close the socket when the provider goes away.
  useEffect(() => disconnect, [disconnect]);

  const socket = socketRef.current;
  const value = useMemo(
    () => ({ socket, connected, connect, disconnect, emit, on, off }),
    [socket, connected, connect, disconnect, emit, on, off]
  );

  return (
    <SocketContext.Provider value={value}>
      {children}
    </SocketContext.Provider>
  );
}

export function useSocket() {
  const context = useContext(SocketContext);
  if (!context) {
    throw new Error('useSocket must be used within a SocketProvider');
  }
  return context;
}
