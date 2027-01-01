import type { Computer } from '@/types';
import { getValidAccessToken } from '@/lib/auth';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** After this an update that never reported back no longer blocks a new one (agentupdate.go). */
const PENDING_MS = 15 * 60 * 1000;

/** What a computer's card says about its agent's version (docs/adr/008). */
export interface AgentUpdate {
  /** The running agent's version, "" when it has never said. */
  version: string;
  /** The version the "Güncelle" button installs, "" when there is none. */
  offer: string;
  note: { tone: 'info' | 'busy' | 'error'; text: string } | null;
}

/** N of "1.0.N", 0 for anything else. */
const build = (version: string) => Number(/^1\.0\.(\d+)$/.exec(version)?.[1] ?? 0);

const REASONS: Record<string, string> = {
  not_installed: 'ajan Program Files’a kurulu değil',
  not_elevated: 'ajan yönetici olarak çalışmıyor',
  no_updater: 'güncelleyici kurulu değil (kur.cmd bir kez çalıştırılmalı)',
  not_newer: 'kurulu sürüm daha eski değil',
  bad_version: 'sürüm numarası geçersiz',
};

const reasonText = (reason: string) => REASONS[reason] ?? reason;

export function agentUpdate(
  computer: Pick<Computer, 'online' | 'os' | 'metadata'>,
  latest: string,
  now = Date.now(),
): AgentUpdate {
  const meta = computer.metadata ?? {};
  const version = meta.agent_version ?? '';
  const state = meta.agent_update_state ?? '';
  const target = meta.agent_update_target ?? '';
  const message = meta.agent_update_message ?? '';

  const running = state === 'sent' || state === 'started';
  if (running && now - Date.parse(meta.agent_update_time ?? '') < PENDING_MS) {
    return { version, offer: '', note: { tone: 'busy', text: `${target} sürümüne güncelleniyor…` } };
  }

  const newer = version !== '' && build(latest) > build(version);
  const updatable = meta.agent_updatable === 'true';
  const offer = newer && updatable && computer.online ? latest : '';

  let note: AgentUpdate['note'] = null;
  // What happened to the last attempt, until that version or a later one runs.
  if (version !== '' && build(target) > build(version)) {
    if (state === 'rolled_back') {
      note = { tone: 'error', text: `${target} çalışmadı, eski sürüme dönüldü. ${message}`.trim() };
    } else if (state === 'failed') {
      note = { tone: 'error', text: `${target} kurulamadı: ${message}` };
    } else if (state === 'refused') {
      note = { tone: 'error', text: `Güncelleme reddedildi: ${reasonText(message)}` };
    } else if (running) {
      note = { tone: 'error', text: `${target} güncellemesinden yanıt gelmedi.` };
    }
  }
  if (!note && newer && !updatable) {
    note = { tone: 'info', text: `Panelden güncellenemiyor: ${reasonText(meta.agent_update_reason ?? '')}.` };
  }
  // An agent from before this feature reports no version at all.
  if (!note && version === '' && latest !== '' && computer.online && computer.os.toLowerCase() === 'windows') {
    note = { tone: 'info', text: 'Panelden güncelleyebilmek için bu bilgisayara bir kez elle kurulum gerekiyor.' };
  }
  return { version, offer, note };
}

const ERRORS: Record<string, string> = {
  not_latest: 'Bu arada daha yeni bir sürüm yayınlanmış; sayfayı yenileyin.',
  not_updatable: 'Bu bilgisayarın ajanı panelden güncellenemiyor.',
  not_newer: 'Bu bilgisayar zaten güncel.',
  update_running: 'Güncelleme zaten sürüyor.',
  agent_offline: 'Ajan bağlı değil.',
  node_not_found: 'Bilgisayar bulunamadı.',
};

async function request(path: string, init?: RequestInit): Promise<Response> {
  const token = await getValidAccessToken();
  if (!token) throw new Error('Oturum kapalı.');
  return fetch(`${API_BASE}${path}`, {
    ...init,
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    cache: 'no-store',
  });
}

export interface AgentRelease {
  /** "" when the control plane cannot tell. */
  version: string;
  /** Where the package for a new computer is, "" when there is none. */
  downloadUrl: string;
  /** Bytes. */
  downloadSize: number;
}

export const NO_RELEASE: AgentRelease = { version: '', downloadUrl: '', downloadSize: 0 };

/** The newest agent release the control plane knows. */
export async function fetchAgentRelease(): Promise<AgentRelease> {
  try {
    const res = await request('/agent-release', { method: 'GET' });
    if (!res.ok) return NO_RELEASE;
    const body = (await res.json()) as { version?: string; download_url?: string; download_size?: number };
    return { version: body.version ?? '', downloadUrl: body.download_url ?? '', downloadSize: body.download_size ?? 0 };
  } catch {
    // Unreachable, or a control plane from before this feature.
    return NO_RELEASE;
  }
}

/** Asks the computer's agent to install the version. Throws with a message for the user. */
export async function requestAgentUpdate(nodeId: string, version: string): Promise<void> {
  const res = await request(`/nodes/${encodeURIComponent(nodeId)}/update`, {
    method: 'POST',
    body: JSON.stringify({ version }),
  });
  if (res.ok) return;
  const body = (await res.json().catch(() => ({}))) as { code?: string };
  throw new Error(ERRORS[body.code ?? ''] ?? `Sunucu isteği reddetti (${res.status}).`);
}
