'use client';

import { useEffect } from 'react';
import { useAppStore } from '@/store';
import { fetchComputers } from '@/lib/computers';

const POLL_MS = 10_000;

/** Reads the list once, keeping the runtime fields (connection state, stats) of known computers. */
export async function refreshComputers(isStale: () => boolean = () => false) {
  const computers = await fetchComputers();
  if (isStale() || !computers) return;
  const { computers: known, setComputers } = useAppStore.getState();
  const current = new Map(known.map((c) => [c.id, c]));
  setComputers(computers.map((c) => ({ ...current.get(c.id), ...c })));
}

/**
 * Keeps the store's computer list in sync with the control plane while
 * signed in. The server does not push the list over Socket.IO, so it is
 * polled from GET /nodes.
 */
export function useComputerList() {
  const authenticated = useAppStore((s) => s.auth.authenticated);

  useEffect(() => {
    if (!authenticated) return;
    let cancelled = false;

    const load = () => refreshComputers(() => cancelled);

    load();
    const timer = setInterval(load, POLL_MS);
    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [authenticated]);
}
