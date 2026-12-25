'use client';

import { useCallback } from 'react';
import { useWebRTC } from '@/components/WebRTCProvider';
import { getValidAccessToken } from '@/lib/auth';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

/** Where the normal mode's signaling runs. */
export const signalingUrl = () => process.env.NEXT_PUBLIC_SOCKET_URL?.replace('http', 'ws') || 'ws://localhost:8080';

/** Starts a session in the normal mode. False, with a notification, when that was not possible. */
export function useConnectComputer() {
  const addNotification = useAppStore((s) => s.addNotification);
  const { connect } = useWebRTC();

  return useCallback(
    async (computer: Computer): Promise<boolean> => {
      try {
        const authToken = await getValidAccessToken();
        if (!authToken) {
          addNotification({
            type: 'warning',
            title: 'Oturum Sona Erdi',
            message: 'Lütfen tekrar giriş yapın.',
          });
          return false;
        }
        await connect(computer.id, signalingUrl(), authToken);
        return true;
      } catch {
        addNotification({
          type: 'error',
          title: 'Bağlantı Hatası',
          message: `${computer.name} ile bağlantı kurulamadı.`,
        });
        return false;
      }
    },
    [addNotification, connect],
  );
}

/** Connects in the normal mode and opens the remote screen. */
export function useOpenComputer() {
  const setSelectedComputerId = useAppStore((s) => s.setSelectedComputerId);
  const connectComputer = useConnectComputer();

  return useCallback(
    async (computer: Computer) => {
      // Open the remote screen view for this computer.
      if (await connectComputer(computer)) setSelectedComputerId(computer.id);
    },
    [connectComputer, setSelectedComputerId],
  );
}
