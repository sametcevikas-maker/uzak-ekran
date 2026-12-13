import { getValidAccessToken } from '@/lib/auth';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** How a node sends to a peer, as meshd reports it. */
export type MeshPath = 'direct' | 'derp' | 'none';

/** One node's view of one peer. */
export interface MeshPeerPath {
  nodeId: string;
  name: string;
  path: MeshPath;
  /** The peer's UDP address on a direct path. */
  addr: string;
  /** Disco round trip on a direct path, in milliseconds. */
  latencyMs: number | null;
  /** Relay used when there is no direct path. */
  derp: string;
  active: boolean;
  lastHandshake: string | null;
  rxBytes: number;
  txBytes: number;
}

export interface MeshRelay {
  url: string;
  home: boolean;
  connected: boolean;
}

/** A mesh node with its last path report. */
export interface MeshNodePaths {
  nodeId: string;
  name: string;
  addresses: string[];
  online: boolean;
  /** null: the node has not reported since the control plane started. */
  reportedAt: string | null;
  /** The report is old (or the node is offline); its paths may be out of date. */
  stale: boolean;
  relays: MeshRelay[];
  peers: MeshPeerPath[];
}

export interface MeshPaths {
  /** Why the mesh is off on this control plane; null when it is on. */
  disabled: string | null;
  nodes: MeshNodePaths[];
}

export type MeshPathsResult =
  | { ok: true; data: MeshPaths }
  | { ok: false; reason: 'signed-out' | 'unsupported' | 'unreachable' | 'error'; status?: number };

function str(v: any): string {
  return typeof v === 'string' ? v : '';
}

function num(v: any): number {
  return typeof v === 'number' && Number.isFinite(v) ? v : 0;
}

function toPath(v: any): MeshPath {
  return v === 'direct' || v === 'derp' ? v : 'none';
}

/** Parses GET /api/v1/mesh/paths. Unknown or missing fields get safe defaults. */
export function toMeshPaths(raw: any): MeshPaths {
  const nodes: any[] = Array.isArray(raw?.nodes) ? raw.nodes : [];
  return {
    disabled: str(raw?.disabled) || null,
    nodes: nodes.map((n) => ({
      nodeId: str(n?.node_id),
      name: str(n?.name) || str(n?.node_id),
      addresses: Array.isArray(n?.addresses) ? n.addresses.filter((a: any) => typeof a === 'string') : [],
      online: n?.online === true,
      reportedAt: str(n?.reported_at) || null,
      stale: n?.stale === true,
      relays: (Array.isArray(n?.derp) ? n.derp : []).map((d: any) => ({
        url: str(d?.url),
        home: d?.home === true,
        connected: d?.connected === true,
      })),
      peers: (Array.isArray(n?.peers) ? n.peers : []).map((p: any) => ({
        nodeId: str(p?.node_id),
        name: str(p?.name) || str(p?.node_id),
        path: toPath(p?.path),
        addr: str(p?.addr),
        latencyMs: num(p?.latency_ms) > 0 ? num(p.latency_ms) : null,
        derp: str(p?.derp),
        active: p?.active === true,
        lastHandshake: str(p?.last_handshake) || null,
        rxBytes: num(p?.rx_bytes),
        txBytes: num(p?.tx_bytes),
      })),
    })),
  };
}

/** Fetches every node's paths from the control plane. */
export async function fetchMeshPaths(): Promise<MeshPathsResult> {
  const token = await getValidAccessToken();
  if (!token) return { ok: false, reason: 'signed-out' };
  let res: Response;
  try {
    res = await fetch(`${API_BASE}/mesh/paths`, {
      headers: { Authorization: `Bearer ${token}` },
      cache: 'no-store',
    });
  } catch {
    return { ok: false, reason: 'unreachable' };
  }
  // A control plane from before path reports has no such route.
  if (res.status === 404) return { ok: false, reason: 'unsupported', status: 404 };
  if (!res.ok) return { ok: false, reason: 'error', status: res.status };
  try {
    return { ok: true, data: toMeshPaths(await res.json()) };
  } catch {
    return { ok: false, reason: 'error', status: res.status };
  }
}

/**
 * The path between two nodes. Each side picks its own path, so the two
 * directions can differ for a while (for example one side has found the
 * direct path and the other still sends through the relay): that is 'mixed'.
 * 'unknown': neither side has a current report.
 */
export type LinkPath = MeshPath | 'mixed' | 'unknown';

export interface MeshLinkEnd {
  nodeId: string;
  name: string;
  online: boolean;
}

export interface MeshLink {
  key: string;
  a: MeshLinkEnd;
  b: MeshLinkEnd;
  /** A's view of B, or null when A has not reported B. */
  ab: MeshPeerPath | null;
  /** B's view of A. */
  ba: MeshPeerPath | null;
  /** True when that side's report is current (not stale). */
  abFresh: boolean;
  baFresh: boolean;
  path: LinkPath;
  /** Lowest current direct-path latency of the two sides. */
  latencyMs: number | null;
  /** Most recent WireGuard handshake seen by either side. */
  lastHandshake: string | null;
}

/** Combines the two directions' paths; null means that side has no current report. */
export function combinePaths(ab: MeshPath | null, ba: MeshPath | null): LinkPath {
  const known = [ab, ba].filter((p): p is MeshPath => p !== null);
  if (known.length === 0) return 'unknown';
  const used = known.filter((p) => p !== 'none');
  if (used.length === 0) return 'none';
  if (used.every((p) => p === used[0])) return used[0];
  return 'mixed';
}

function later(x: string | null, y: string | null): string | null {
  if (!x) return y;
  if (!y) return x;
  return Date.parse(x) >= Date.parse(y) ? x : y;
}

/**
 * Turns the nodes' reports into one row per pair of nodes that know each
 * other (a pair appears when at least one side reports the other). Pairs of
 * online nodes come first, then by name.
 */
export function buildLinks(nodes: MeshNodePaths[]): MeshLink[] {
  const byId = new Map(nodes.map((n) => [n.nodeId, n]));
  const links = new Map<string, MeshLink>();
  for (const n of nodes) {
    for (const p of n.peers) {
      const other = byId.get(p.nodeId);
      if (!other || other.nodeId === n.nodeId) continue;
      // Order the pair by name so that A/B do not swap between refreshes.
      const [first, second] =
        n.name.localeCompare(other.name, 'tr') < 0 || (n.name === other.name && n.nodeId < other.nodeId)
          ? [n, other]
          : [other, n];
      const key = `${first.nodeId}|${second.nodeId}`;
      let link = links.get(key);
      if (!link) {
        link = {
          key,
          a: { nodeId: first.nodeId, name: first.name, online: first.online },
          b: { nodeId: second.nodeId, name: second.name, online: second.online },
          ab: null,
          ba: null,
          abFresh: false,
          baFresh: false,
          path: 'unknown',
          latencyMs: null,
          lastHandshake: null,
        };
        links.set(key, link);
      }
      if (n === first) {
        link.ab = p;
        link.abFresh = !n.stale && n.reportedAt !== null;
      } else {
        link.ba = p;
        link.baFresh = !n.stale && n.reportedAt !== null;
      }
    }
  }
  for (const link of Array.from(links.values())) {
    const ab = link.ab && link.abFresh ? link.ab : null;
    const ba = link.ba && link.baFresh ? link.ba : null;
    link.path = combinePaths(ab?.path ?? null, ba?.path ?? null);
    const latencies = [ab, ba]
      .filter((p): p is MeshPeerPath => p !== null && p.path === 'direct' && p.latencyMs !== null)
      .map((p) => p.latencyMs as number);
    link.latencyMs = latencies.length ? Math.min(...latencies) : null;
    link.lastHandshake = later(link.ab?.lastHandshake ?? null, link.ba?.lastHandshake ?? null);
  }
  return Array.from(links.values()).sort((x, y) => {
    const xo = x.a.online && x.b.online ? 0 : 1;
    const yo = y.a.online && y.b.online ? 0 : 1;
    if (xo !== yo) return xo - yo;
    return x.a.name.localeCompare(y.a.name, 'tr') || x.b.name.localeCompare(y.b.name, 'tr');
  });
}

export interface MeshSummary {
  nodes: number;
  online: number;
  direct: number;
  relayed: number;
  noPath: number;
}

/** Counts for the header: relayed includes mixed links. */
export function summarize(nodes: MeshNodePaths[], links: MeshLink[]): MeshSummary {
  return {
    nodes: nodes.length,
    online: nodes.filter((n) => n.online).length,
    direct: links.filter((l) => l.path === 'direct').length,
    relayed: links.filter((l) => l.path === 'derp' || l.path === 'mixed').length,
    noPath: links.filter((l) => l.path === 'none' || l.path === 'unknown').length,
  };
}

/** "5 sn önce", "3 dk önce", "2 sa önce", "4 gün önce". */
export function formatAgo(iso: string | null, now: number = Date.now()): string {
  if (!iso) return 'hiç';
  const t = Date.parse(iso);
  if (Number.isNaN(t)) return 'bilinmiyor';
  const s = Math.max(0, Math.round((now - t) / 1000));
  if (s < 60) return `${s} sn önce`;
  const m = Math.floor(s / 60);
  if (m < 60) return `${m} dk önce`;
  const h = Math.floor(m / 60);
  if (h < 48) return `${h} sa önce`;
  return `${Math.floor(h / 24)} gün önce`;
}

export function formatLatency(ms: number | null): string {
  if (ms === null) return '—';
  return ms < 10 ? `${ms.toFixed(1)} ms` : `${Math.round(ms)} ms`;
}

export function formatBytes(bytes: number): string {
  if (!bytes) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  const i = Math.min(units.length - 1, Math.floor(Math.log(bytes) / Math.log(1024)));
  const v = bytes / Math.pow(1024, i);
  return `${i === 0 ? v : v.toFixed(1)} ${units[i]}`;
}

/** Relay host for display: wss://derp.example.com/derp -> derp.example.com */
export function relayHost(url: string): string {
  try {
    return new URL(url).host || url;
  } catch {
    return url;
  }
}
