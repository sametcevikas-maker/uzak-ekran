import { useAppStore } from '@/store';
import { getValidAccessToken } from '@/lib/auth';

/** What a control plane from before /ice-servers left the panel to use. */
export const DEFAULT_ICE_SERVERS: RTCIceServer[] = [
  { urls: 'stun:stun.l.google.com:19302' },
  { urls: 'stun:stun1.l.google.com:19302' },
];

/** A session does not wait longer than this for the list. */
const TIMEOUT_MS = 3000;

let known: { account: string | undefined; servers: RTCIceServer[]; until: number } | null = null;

/**
 * The STUN and TURN servers a session with a computer may use (control plane:
 * internal/ice). The TURN credentials in it are this account's and run out, so
 * it is asked for again after a while. Never fails: without an answer a session
 * still finds every direct way there is.
 */
export async function iceServers(): Promise<RTCIceServer[]> {
  const account = useAppStore.getState().auth.user?.id;
  if (known && known.account === account && Date.now() < known.until) return known.servers;
  try {
    const { servers, expiresIn } = await inTime(ask());
    known = { account, servers, until: Date.now() + (expiresIn * 1000) / 2 };
    return servers;
  } catch (error) {
    console.warn('No ICE servers from the control plane; using the default ones', error);
    return DEFAULT_ICE_SERVERS;
  }
}

async function ask(): Promise<{ servers: RTCIceServer[]; expiresIn: number }> {
  const token = await getValidAccessToken();
  if (!token) throw new Error('signed out');
  // Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
  const res = await fetch('/api/control-plane/ice-servers', { headers: { Authorization: `Bearer ${token}` } });
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  const body = await res.json();
  if (!Array.isArray(body.iceServers) || typeof body.expiresIn !== 'number') throw new Error('unexpected answer');
  return { servers: body.iceServers, expiresIn: body.expiresIn };
}

function inTime<T>(work: Promise<T>): Promise<T> {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(`no answer in ${TIMEOUT_MS / 1000} s`)), TIMEOUT_MS);
    work.then(resolve, reject).finally(() => clearTimeout(timer));
  });
}
