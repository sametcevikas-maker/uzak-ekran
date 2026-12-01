'use client';

import { createContext, useContext, useEffect, useRef, useState, ReactNode } from 'react';
import io from 'socket.io-client';
type Socket = ReturnType<typeof io>;
import { useAppStore } from '@/store';
import type { Computer, Notification } from '@/types';

interface SocketContextValue {
  socket: Socket | null;
  connected: boolean;
  connect: (url: string, token: string) => void;
  disconnect: () => void;
  emit: (event: string, data: any) => void;
  on: (event: string, handler: (data: any) => void) => void;
  off: (event: string, handler?: (data: any) => void) => void;
}

const SocketContext = createContext<SocketContextValue | null>(null);

export function SocketProvider({ children }: { children: ReactNode }) {
  const socketRef = useRef<Socket | null>(null);
  const [connected, setConnected] = useState(false);
  const { setComputers, updateComputer, addNotification, auth } = useAppStore();

  const connect = (url: string, token: string) => {
    if (socketRef.current?.connected) {
      return;
    }

    // Connect to the signaling namespace with token in query string
    const signalingUrl = url.replace(/\/$/, '') + '/signaling?token=' + encodeURIComponent(token);
    const socket = io(signalingUrl, {
      transports: ['websocket', 'polling'],
      reconnection: true,
      reconnectionAttempts: 10,
      reconnectionDelay: 1000,
      reconnectionDelayMax: 5000,
      timeout: 10000,
    });

    socket.on('connect', () => {
      console.log('Socket connected');
      setConnected(true);
    });

    socket.on('disconnect', (reason: string) => {
      console.log('Socket disconnected:', reason);
      setConnected(false);
    });

    socket.on('connect_error', (error: Error) => {
      console.error('Socket connection error:', error);
      addNotification({
        type: 'error',
        title: 'Bağlantı Hatası',
        message: 'Sunucuya bağlanılamadı. Yeniden deneniyor...',
      });
    });

    // Computer events
    socket.on('computers:list', (computers: Computer[]) => {
      setComputers(computers);
    });

    socket.on('computer:added', (computer: Computer) => {
      updateComputer(computer.id, computer);
    });

    socket.on('computer:updated', (update: { id: string; data: Partial<Computer> }) => {
      updateComputer(update.id, update.data);
    });

    socket.on('computer:removed', (id: string) => {
      // Computer removed - could show notification
    });

    socket.on('computer:status', (update: { id: string; online: boolean; stats?: any }) => {
      updateComputer(update.id, { online: update.online, stats: update.stats });
    });

    // Invite code events
    socket.on('invite:created', (data: { code: string; expiresAt: string }) => {
      addNotification({
        type: 'success',
        title: 'Davet Kodu Oluşturuldu',
        message: `Kod: ${data.code} (${new Date(data.expiresAt).toLocaleTimeString()} kadar geçerli)`,
      });
    });

    // Error events
    socket.on('error', (error: { code: string; message: string }) => {
      addNotification({
        type: 'error',
        title: 'Hata',
        message: error.message,
      });
    });

    socketRef.current = socket;
  };

  const disconnect = () => {
    if (socketRef.current) {
      socketRef.current.disconnect();
      socketRef.current = null;
      setConnected(false);
    }
  };

  const emit = (event: string, data: any) => {
    socketRef.current?.emit(event, data);
  };

  const on = (event: string, handler: (data: any) => void) => {
    socketRef.current?.on(event, handler);
  };

  const off = (event: string, handler?: (data: any) => void) => {
    socketRef.current?.off(event, handler);
  };

  // Auto-connect when auth changes
  useEffect(() => {
    if (auth.authenticated && auth.token) {
      const url = process.env.NEXT_PUBLIC_SOCKET_URL || 'http://localhost:8080';
      connect(url, auth.token);
    } else {
      disconnect();
    }

    return () => disconnect();
  }, [auth.authenticated, auth.token]);

  const value = {
    socket: socketRef.current,
    connected,
    connect,
    disconnect,
    emit,
    on,
    off,
  };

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