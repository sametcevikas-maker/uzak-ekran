'use client';

import { useCallback } from 'react';
import { useWebRTC } from '@/components/WebRTCProvider';
import { getValidAccessToken } from '@/lib/auth';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

/** Where the normal mode's signaling runs. */
export const signalingUrl = () => process.env.NEXT_PUBLIC_SOCKET_URL?.replace('http', 'ws') || 'ws://localhost:8080';

/** Connects in the normal mode and opens the remote screen. */
export function useOpenComputer() {
  const { setSelectedComputerId, addNotification } = useAppStore();
  const { connect } = useWebRTC();

  return useCallback(
    async (computer: Computer) => {
      try {
        const authToken = await getValidAccessToken();
        if (!authToken) {
          addNotification({
            type: 'warning',
            title: 'Oturum Sona Erdi',
            message: 'Lütfen tekrar giriş yapın.',
          });
          return;
        }
        await connect(computer.id, signalingUrl(), authToken);
        // Open the remote screen view for this computer.
        setSelectedComputerId(computer.id);
      } catch {
        addNotification({
          type: 'error',
          title: 'Bağlantı Hatası',
          message: `${computer.name} ile bağlantı kurulamadı.`,
        });
      }
    },
    [addNotification, connect, setSelectedComputerId],
  );
}
