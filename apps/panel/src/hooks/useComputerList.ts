'use client';

import { useEffect } from 'react';
import { useAppStore } from '@/store';
import { fetchComputers } from '@/lib/computers';

const POLL_MS = 10_000;

/**
 * Keeps the store's computer list in sync with the control plane while
 * signed in. The server does not push the list over Socket.IO, so it is
 * polled from GET /nodes.
 */
export function useComputerList() {
  const authenticated = useAppStore((s) => s.auth.authenticated);
  const setComputers = useAppStore((s) => s.setComputers);

  useEffect(() => {
    if (!authenticated) return;
    let cancelled = false;

    const load = async () => {
      const computers = await fetchComputers();
      if (!cancelled && computers) {
        // Keep runtime fields (connection state, stats) of known computers.
        const current = new Map(useAppStore.getState().computers.map((c) => [c.id, c]));
        setComputers(computers.map((c) => ({ ...current.get(c.id), ...c })));
      }
    };

    load();
    const timer = setInterval(load, POLL_MS);
    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [authenticated, setComputers]);
}
