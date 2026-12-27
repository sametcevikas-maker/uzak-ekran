import type { Computer } from '@/types';
import { getValidAccessToken } from '@/lib/auth';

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
  };
}

/**
 * A phone that joined the mesh through one of the computers (ADR-012). It is
 * registered like a computer but has no agent, so nothing can connect to it.
 */
export const isPhone = (computer: Pick<Computer, 'os'>) => computer.os === 'telefon';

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
