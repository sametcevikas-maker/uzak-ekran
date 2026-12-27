import type { Computer } from '@/types';
import { getValidAccessToken } from '@/lib/auth';
import type { DesktopComputer } from '@/lib/desktop';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** Node as the control plane's GET /api/v1/nodes returns it. */
interface ApiNode {
  id: string;
  public_key?: string;
  name?: string;
  hostname?: string;
  os?: string;
  arch?: string;
  version?: string;
  endpoints?: string[] | null;
  derp_region?: string;
  tags?: string[] | null;
  capabilities?: string[] | null;
  last_seen?: string;
  registered_at?: string;
  metadata?: Record<string, string> | null;
  online?: boolean;
  company?: string;
  number?: string;
  shared?: { owner?: string; expires_at?: string };
  signed_in?: { email: string; name?: string };
}

export function toComputer(n: ApiNode): Computer {
  return {
    id: n.id,
    name: n.name || n.hostname || n.id,
    hostname: n.hostname ?? '',
    os: n.os ?? '',
    arch: n.arch ?? '',
    version: n.version ?? '',
    publicKey: n.public_key ?? '',
    endpoints: n.endpoints ?? [],
    derpRegion: n.derp_region ?? '',
    tags: n.tags ?? [],
    capabilities: n.capabilities ?? [],
    lastSeen: n.last_seen ?? '',
    registeredAt: n.registered_at ?? '',
    online: !!n.online,
    metadata: n.metadata ?? {},
    company: n.company,
    number: n.number,
    shared: n.shared && { owner: n.shared.owner ?? '', expiresAt: n.shared.expires_at },
    signedIn: n.signed_in && { email: n.signed_in.email, name: n.signed_in.name ?? '' },
  };
}

/**
 * A phone that joined the mesh through one of the computers (ADR-012). It is
 * registered like a computer but has no agent, so nothing can connect to it.
 */
export const isPhone = (computer: Pick<Computer, 'os'>) => computer.os === 'telefon';

/**
 * Has no agent, only the mesh: a phone, or a machine that runs meshd by itself,
 * like the rented server (ADR-019). meshd names itself mesh-<host>-<8 hex>.
 */
export const isMeshOnly = (computer: Pick<Computer, 'id' | 'os'>) => isPhone(computer) || /^mesh-.+-[0-9a-f]{8}$/.test(computer.id);

/** Fetches the registered computers, or null when signed out or unreachable. */
export async function fetchComputers(): Promise<Computer[] | null> {
  const token = await getValidAccessToken();
  if (!token) return null;
  let res: Response;
  try {
    res = await fetch(`${API_BASE}/nodes`, {
      headers: { Authorization: `Bearer ${token}` },
      cache: 'no-store',
    });
  } catch {
    return null;
  }
  if (!res.ok) return null;
  const body = (await res.json()) as { nodes?: ApiNode[] | null };
  return (body.nodes ?? []).map(toComputer);
}

/** Best effort: an older control plane does not know this, and the window repeats it. */
async function account(id: string, token: string, init: RequestInit): Promise<void> {
  try {
    await fetch(`${API_BASE}/nodes/${encodeURIComponent(id)}/account`, { ...init, headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${token}` } });
  } catch {
    // unreachable
  }
}

/** Tells the control plane that this account is signed in in the program's window on a computer. */
export async function signedInHere({ id, at, signature }: DesktopComputer): Promise<void> {
  const token = await getValidAccessToken();
  if (token) await account(id, token, { method: 'PUT', body: JSON.stringify({ at, signature }) });
}

/** The account whose token this is has signed out there. */
export const signedOutHere = (id: string, token: string) => account(id, token, { method: 'DELETE', keepalive: true });
