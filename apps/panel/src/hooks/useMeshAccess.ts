'use client';

import { useEffect } from 'react';
import { mayUseComputers, useAppStore } from '@/store';
import { loadMeshAccess } from '@/lib/meshAccess';

const POLL_MS = 15_000;

/**
 * Keeps the store's mesh access state (nodes waiting for approval) fresh
 * while signed in, so the sidebar can show how many wait.
 */
export function useMeshAccess() {
  const allowed = useAppStore(mayUseComputers);

  useEffect(() => {
    if (!allowed) return;
    loadMeshAccess();
    const timer = setInterval(loadMeshAccess, POLL_MS);
    return () => clearInterval(timer);
  }, [allowed]);
}
