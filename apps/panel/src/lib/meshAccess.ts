import { getValidAccessToken } from '@/lib/auth';
import { useAppStore } from '@/store';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** A node's mesh access state, from GET /api/v1/mesh/nodes. */
export interface MeshNode {
  nodeId: string;
  name: string;
  hostname: string;
  os: string;
  version: string;
  addresses: string[];
  online: boolean;
  lastSeen: string;
  keyExpired: boolean;
  /** A panel user let the node into the mesh; until then it has no peers. */
  approved: boolean;
  approvedAt: string | null;
  approvedBy: string;
  /** Approved before, but enrolled again with another key: waits again. */
  identityChanged: boolean;
}

export interface MeshAccess {
  nodes: MeshNode[];
  /** false when the control plane runs with mesh.auto_approve. */
  requireApproval: boolean;
}

/** A mesh ACL rule, from GET /api/v1/policy. */
export interface AclRule {
  action: string;
  src: string[];
  dst: string[];
  ports: string[];
  protocol: string;
}

interface ApiMeshNode {
  node_id: string;
  name?: string;
  hostname?: string;
  os?: string;
  version?: string;
  addresses?: string[] | null;
  online?: boolean;
  last_seen?: string;
  key_expired?: boolean;
  approved?: boolean;
  approved_at?: string | null;
  approved_by?: string;
  identity_changed?: boolean;
}

export class MeshApiError extends Error {
  constructor(message: string, public status: number) {
    super(message);
  }
}

export function toMeshNode(n: ApiMeshNode): MeshNode {
  return {
    nodeId: n.node_id,
    name: n.name || n.hostname || n.node_id,
    hostname: n.hostname ?? '',
    os: n.os ?? '',
    version: n.version ?? '',
    addresses: n.addresses ?? [],
    online: !!n.online,
    lastSeen: n.last_seen ?? '',
    keyExpired: !!n.key_expired,
    approved: !!n.approved,
    approvedAt: n.approved_at ?? null,
    approvedBy: n.approved_by ?? '',
    identityChanged: !!n.identity_changed,
  };
}

async function request(path: string, init?: RequestInit): Promise<unknown> {
  const token = await getValidAccessToken();
  if (!token) throw new MeshApiError('Oturum kapalı.', 401);
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      ...init,
      headers: { ...(init?.headers ?? {}), Authorization: `Bearer ${token}` },
      cache: 'no-store',
    });
  } catch {
    throw new MeshApiError('Sunucuya ulaşılamadı.', 0);
  }
  let body: unknown = null;
  try {
    body = await res.json();
  } catch {
    // empty or non-JSON body
  }
  if (!res.ok) {
    const code = (body as { code?: string } | null)?.code;
    let message = `Sunucu ${res.status} döndü.`;
    if (code === 'not_in_mesh') message = 'Bu bilgisayar henüz mesh\'e bağlanmadı.';
    else if (code === 'node_unknown' || res.status === 404) message = 'Bilgisayar bulunamadı (silinmiş olabilir).';
    else if (res.status === 401 || res.status === 403) message = 'Bu işlem için yetkiniz yok.';
    throw new MeshApiError(message, res.status);
  }
  return body;
}

export async function fetchMeshAccess(): Promise<MeshAccess> {
  const body = (await request('/mesh/nodes')) as { nodes?: ApiMeshNode[] | null; require_approval?: boolean } | null;
  return {
    nodes: (body?.nodes ?? []).map(toMeshNode),
    // Older control planes do not send the field and have no approval step.
    requireApproval: !!body?.require_approval,
  };
}

/** Approves a node (approve) or takes its approval back. */
export async function setMeshApproval(nodeId: string, approve: boolean): Promise<MeshNode> {
  const action = approve ? 'approve' : 'revoke';
  const body = (await request(`/mesh/nodes/${encodeURIComponent(nodeId)}/${action}`, { method: 'POST' })) as ApiMeshNode;
  return toMeshNode(body);
}

export async function fetchAclRules(): Promise<AclRule[]> {
  const body = (await request('/policy')) as { rules?: Partial<AclRule>[] | null } | null;
  return (body?.rules ?? []).map((r) => ({
    action: r.action ?? '',
    src: r.src ?? [],
    dst: r.dst ?? [],
    ports: r.ports ?? [],
    protocol: r.protocol ?? '',
  }));
}

/** Loads the mesh nodes into the store; errors land in meshAccessError. */
export async function loadMeshAccess(): Promise<void> {
  const { setMeshAccess, setMeshAccessError } = useAppStore.getState();
  try {
    setMeshAccess(await fetchMeshAccess());
  } catch (err) {
    setMeshAccessError(err instanceof Error ? err.message : 'Mesh durumu alınamadı.');
  }
}

/** Nodes that wait for a panel user (only when approval is required). */
export function pendingMeshNodes(access: MeshAccess | null): MeshNode[] {
  if (!access || !access.requireApproval) return [];
  return access.nodes.filter((n) => !n.approved);
}

function describePattern(p: string): string {
  const lower = p.toLowerCase();
  if (lower === '*' || lower === 'all' || lower === 'autogroup:member') return 'tüm onaylı bilgisayarlar';
  if (lower.startsWith('tag:')) return `"${p.slice(4)}" etiketliler`;
  if (lower.startsWith('node:')) return `${p.slice(5)} bilgisayarı`;
  return p;
}

/** A one-line Turkish summary of a rule, e.g. "İzin: tüm onaylı bilgisayarlar → ..." */
export function describeRule(rule: AclRule): string {
  const verb = rule.action.toLowerCase() === 'deny' ? 'Engel' : 'İzin';
  const src = rule.src.map(describePattern).join(', ');
  const dst = rule.dst.map(describePattern).join(', ');
  const proto = !rule.protocol || rule.protocol === '*' ? '' : rule.protocol.toUpperCase();
  const ports = rule.ports.length === 0 || rule.ports.includes('*') ? 'tüm portlar' : `port ${rule.ports.join(', ')}`;
  return `${verb}: ${src} → ${dst} (${[proto, ports].filter(Boolean).join(' ')})`;
}
