'use client';

import { useEffect, useState } from 'react';
import { useAppStore } from '@/store';
import { fetchLatestAgent } from '@/lib/agentUpdate';

const POLL_MS = 10 * 60_000; // the control plane asks GitHub no more often

/** The newest agent release, "" until the control plane has told. */
export function useAgentRelease(): string {
  const authenticated = useAppStore((s) => s.auth.authenticated);
  const [latest, setLatest] = useState('');

  useEffect(() => {
    if (!authenticated) return;
    let cancelled = false;
    const load = async () => {
      const version = await fetchLatestAgent();
      if (!cancelled && version) setLatest(version);
    };
    void load();
    const timer = setInterval(load, POLL_MS);
    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [authenticated]);

  return latest;
}
