import { getValidAccessToken } from '@/lib/auth';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** Fired on window after a key was created, so an open list reloads. */
export const ENROLLMENT_CHANGED = 'enrollment-changed';

export type KeyStatus = 'active' | 'used' | 'expired' | 'revoked';

/** A one-time enrollment key, from GET /api/v1/enrollment-keys. Never the key itself. */
export interface EnrollmentKey {
  id: string;
  label: string;
  createdBy: string;
  createdAt: string;
  expiresAt: string;
  usedAt: string | null;
  /** Node ID of the computer that used it. */
  usedBy: string;
  /** ID of the company its computer joins. */
  company?: string;
  status: KeyStatus;
}

/**
 * How a new computer gets in: "key" (shared UZEK_ENROLLMENT_KEY, or a one-time
 * key), "one_time" (one-time keys only), "open" (no key, development), "closed".
 */
export type EnrollmentMode = 'key' | 'one_time' | 'open' | 'closed';

export interface Enrollment {
  keys: EnrollmentKey[];
  mode: EnrollmentMode;
  /** false when the control plane has no storage and so no one-time keys. */
  available: boolean;
}

/** A computer deleted in the panel, from GET /api/v1/blocked-nodes. */
export interface BlockedComputer {
  id: string;
  nodeId: string;
  hostname: string;
  blockedBy: string;
  blockedAt: string;
  company?: string;
}

interface ApiKey {
  id: string;
  label?: string;
  created_by?: string;
  created_at?: string;
  expires_at?: string;
  used_at?: string | null;
  used_by?: string;
  status?: string;
  company?: string;
}

interface ApiBlocked {
  id: string;
  node_id?: string;
  hostname?: string;
  blocked_by?: string;
  blocked_at?: string;
  company?: string;
}

export class EnrollmentApiError extends Error {
  constructor(message: string, public status: number) {
    super(message);
  }
}

const MESSAGES: Record<string, string> = {
  storage_required: 'Tek kullanımlık anahtar için sunucuda kalıcı depolama açık olmalı (storage.path ya da UZEK_DB_PATH).',
  key_used: 'Anahtar bu arada kullanılmış. O bilgisayarı istemiyorsanız aşağıdan silin.',
  key_not_found: 'Anahtar bulunamadı.',
  too_many_computers: 'Üyeliğinize en çok bu kadar bilgisayar eklenebilir; önce kullanmadığınız birini silin.',
  too_many_keys: 'Bugün çok fazla kayıt anahtarı üretildi; yarın yeniden deneyin.',
  company_not_found: 'Firma bulunamadı (silinmiş olabilir).',
  storage: 'Sunucu veritabanına yazamadı; değişiklik yapılmadı.',
};

async function request(path: string, init?: RequestInit): Promise<unknown> {
  const token = await getValidAccessToken();
  if (!token) throw new EnrollmentApiError('Oturum kapalı.', 401);
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      ...init,
      headers: { ...(init?.headers ?? {}), Authorization: `Bearer ${token}` },
      cache: 'no-store',
    });
  } catch {
    throw new EnrollmentApiError('Sunucuya ulaşılamadı.', 0);
  }
  let body: unknown = null;
  try {
    body = await res.json();
  } catch {
    // empty or non-JSON body
  }
  if (!res.ok) {
    const code = (body as { code?: string } | null)?.code ?? '';
    let message = MESSAGES[code] ?? `Sunucu ${res.status} döndü.`;
    if (!MESSAGES[code]) {
      if (res.status === 401 || res.status === 403) message = 'Bu işlem için yetkiniz yok.';
      // An older control plane answers 404 without a code.
      if (res.status === 404 && !code && !path.startsWith('/nodes/')) message = 'Control plane bu sürümde tek kullanımlık anahtarı desteklemiyor.';
      else if (res.status === 404) message = 'Bilgisayar bulunamadı (silinmiş olabilir).';
    }
    throw new EnrollmentApiError(message, res.status);
  }
  return body;
}

function toKey(k: ApiKey): EnrollmentKey {
  return {
    id: k.id,
    label: k.label ?? '',
    createdBy: k.created_by ?? '',
    createdAt: k.created_at ?? '',
    expiresAt: k.expires_at ?? '',
    usedAt: k.used_at ?? null,
    usedBy: k.used_by ?? '',
    status: (k.status as KeyStatus) ?? 'expired',
    company: k.company,
  };
}

export async function fetchEnrollment(): Promise<Enrollment> {
  const body = (await request('/enrollment-keys')) as { keys?: ApiKey[] | null; mode?: EnrollmentMode; available?: boolean } | null;
  return { keys: (body?.keys ?? []).map(toKey), mode: body?.mode ?? 'key', available: !!body?.available };
}

/**
 * Creates a key for one new computer, of the given company or else the caller's own.
 * `key` is shown once and cannot be read again.
 */
export async function createEnrollmentKey(label: string, expiresInSeconds: number, company?: string): Promise<{ key: string; info: EnrollmentKey }> {
  const body = (await request('/enrollment-keys', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ label, expires_in: expiresInSeconds, company }),
  })) as { key: string; info: ApiKey };
  return { key: body.key, info: toKey(body.info) };
}

export async function revokeEnrollmentKey(id: string): Promise<void> {
  await request(`/enrollment-keys/${encodeURIComponent(id)}`, { method: 'DELETE' });
}

export async function fetchBlockedComputers(): Promise<BlockedComputer[]> {
  const body = (await request('/blocked-nodes')) as { nodes?: ApiBlocked[] | null } | null;
  return (body?.nodes ?? []).map((b) => ({
    id: b.id,
    nodeId: b.node_id ?? '',
    hostname: b.hostname ?? '',
    blockedBy: b.blocked_by ?? '',
    blockedAt: b.blocked_at ?? '',
    company: b.company,
  }));
}

export async function unblockComputer(id: string): Promise<void> {
  await request(`/blocked-nodes/${encodeURIComponent(id)}`, { method: 'DELETE' });
}

/** Deletes a computer; its agent cannot enroll itself again until it is let back in. */
export async function deleteComputer(nodeId: string): Promise<void> {
  await request(`/nodes/${encodeURIComponent(nodeId)}`, { method: 'DELETE' });
}

/** PowerShell command that installs the agent from its unpacked package. */
export function installCommand(controlPlaneUrl: string, key: string): string {
  return `.\\kur.cmd -ControlPlaneUrl ${controlPlaneUrl} -KayitAnahtari ${key}`;
}

/** The same for somebody with an account: asks for its password on that computer instead of a key. */
export function accountInstallCommand(controlPlaneUrl: string, email: string): string {
  return `.\\kur.cmd -ControlPlaneUrl ${controlPlaneUrl} -Eposta ${email}`;
}

/** PowerShell command (administrator) that gives an installed agent a new key. */
export function registerCommand(key: string): string {
  return `& "$env:ProgramFiles\\UzakEkran\\UzakEkran.Agent.exe" register --enrollment-key ${key} --save`;
}

/**
 * Copies text. navigator.clipboard only exists on https and localhost, and the
 * panel is often opened over plain http on the local network, so fall back to
 * the old copy command. Returns whether it worked.
 */
export async function copyText(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // no permission: try the fallback
  }
  const focused = document.activeElement as HTMLElement | null;
  const area = document.createElement('textarea');
  area.value = text;
  area.style.position = 'fixed';
  area.style.opacity = '0';
  document.body.appendChild(area);
  area.focus();
  area.select();
  try {
    return document.execCommand('copy');
  } catch {
    return false;
  } finally {
    area.remove();
    focused?.focus();
  }
}
