'use client';

import { useEffect, useState } from 'react';
import { useAppStore } from '@/store';
import { fetchAgentRelease, NO_RELEASE, type AgentRelease } from '@/lib/agentUpdate';

const POLL_MS = 10 * 60_000; // the control plane asks GitHub no more often

/** The newest agent release, empty until the control plane has told. */
export function useAgentRelease(): AgentRelease {
  const authenticated = useAppStore((s) => s.auth.authenticated);
  const [latest, setLatest] = useState(NO_RELEASE);

  useEffect(() => {
    if (!authenticated) return;
    let cancelled = false;
    const load = async () => {
      const release = await fetchAgentRelease();
      if (!cancelled && release.version) setLatest(release);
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
