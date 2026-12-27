import type { Computer } from '@/types';
import { getValidAccessToken } from '@/lib/auth';
import { controlPlaneUrl } from '@/lib/controlPlane';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** Panel to agent, on the "input" channel: starts or stops recording. */
const RECORDING_CONTROL = 0x34;

/** What the agent says about recording (agent: RecordingMessages). */
export interface RecordingStatus {
  /** Counts the recordings since the agent started. */
  number: number;
  on: boolean;
  /** Pictures are being written now; false before the first one and while nobody is connected. */
  running: boolean;
  elapsedMs: number;
  /** Why the last one ended; null while one is on and before the first. */
  end: 'stopped' | 'no_viewer' | 'disk_full' | 'agent_closed' | 'failed' | null;
  /** The last recording's id; null when it ended before its first picture. */
  saved: string | null;
  /** When this was said (Date.now()). */
  at: number;
}

export const recordingControl = (start: boolean): ArrayBuffer => new Uint8Array([RECORDING_CONTROL, start ? 1 : 0]).buffer;

/** Reads the agent's message, without its type byte. */
export function parseRecordingStatus(json: Uint8Array, now = Date.now()): RecordingStatus | null {
  try {
    const m = JSON.parse(new TextDecoder().decode(json)) as RecordingStatus;
    if (typeof m.on !== 'boolean' || typeof m.elapsedMs !== 'number') return null;
    return { ...m, at: now };
  } catch {
    return null;
  }
}

/** How long the recording is by now. */
export const recordedMs = (status: RecordingStatus, now = Date.now()) =>
  status.elapsedMs + (status.on && status.running ? Math.max(0, now - status.at) : 0);

/** 151000 -> "2:31". */
export function formatLength(ms: number): string {
  const seconds = Math.floor(ms / 1000);
  const two = (n: number) => String(n).padStart(2, '0');
  const [h, m, s] = [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60];
  return h > 0 ? `${h}:${two(m)}:${two(s)}` : `${m}:${two(s)}`;
}

/** What to tell the user when a recording is over. */
export function recordingEndNotice(status: RecordingStatus, computerName: string): { type: 'success' | 'warning' | 'error'; title: string; message: string } {
  const why = {
    stopped: '',
    no_viewer: ' İki dakika kimse bağlı olmadığı için durdu.',
    disk_full: ' Diskte 2 GB’tan az yer kaldığı için durdu.',
    agent_closed: ' Ajan kapandığı için durdu.',
    failed: ' Dosyaya yazılamadığı için durdu.',
  }[status.end ?? 'stopped'] ?? '';
  if (!status.saved) {
    return { type: status.end === 'stopped' ? 'warning' : 'error', title: 'Kayıt alınamadı', message: `${computerName}:${why || ' Görüntü gelmeden durduruldu.'}` };
  }
  return {
    type: status.end === 'stopped' ? 'success' : 'warning',
    title: 'Kayıt bitti',
    message: `${computerName}, ${formatLength(status.elapsedMs)}.${why} Kayıtlar sayfasından izleyebilirsiniz.`,
  };
}

/** A finished recording. It stays on the computer it was made on (docs/adr/009). */
export interface Recording {
  id: string;
  startedAt: string;
  durationMs: number;
  sizeBytes: number;
  width: number;
  height: number;
  type: 'video/mp4' | 'video/webm';
}

/** Whether the computer's agent can record; it says so when it connects. */
export const canRecord = (computer: Pick<Computer, 'metadata'>) => computer.metadata?.recordings === 'true';

const ERRORS: Record<string, string> = {
  node_not_found: 'Bilgisayar bulunamadı.',
  not_supported: 'Bu bilgisayarın ajanı kayıt yapamıyor; güncellenmesi gerekiyor.',
  agent_offline: 'Bilgisayar bağlı değil.',
  agent_timeout: 'Bilgisayar yanıt vermedi.',
  agent_failed: 'Bilgisayar kaydı okuyamadı ya da silemedi.',
  recording_not_found: 'Kayıt bulunamadı; silinmiş olabilir.',
};

async function request<T>(method: string, path: string): Promise<T> {
  const token = await getValidAccessToken();
  if (!token) throw new Error('Oturum kapalı.');
  let res: Response;
  try {
    res = await fetch(API_BASE + path, { method, headers: { Authorization: `Bearer ${token}` }, cache: 'no-store' });
  } catch {
    throw new Error('Sunucuya ulaşılamadı.');
  }
  const body = (await res.json().catch(() => ({}))) as T & { code?: string };
  if (!res.ok) throw new Error(ERRORS[body.code ?? ''] ?? `Sunucu isteği reddetti (${res.status}).`);
  return body;
}

const path = (nodeId: string, recordingId = '') =>
  `/nodes/${encodeURIComponent(nodeId)}/recordings${recordingId && `/${encodeURIComponent(recordingId)}`}`;

export async function fetchRecordings(nodeId: string): Promise<Recording[]> {
  return (await request<{ recordings: Recording[] }>('GET', path(nodeId))).recordings;
}

export async function deleteRecording(nodeId: string, recordingId: string): Promise<void> {
  await request('DELETE', path(nodeId, recordingId));
}

/** What a downloaded video is called: "PCASZYHOME 2026-12-25 23.15.mp4". */
export function videoFileName(what: string, startedAt: string, extension: string): string {
  const d = new Date(startedAt);
  const two = (n: number) => String(n).padStart(2, '0');
  const time = `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())} ${two(d.getHours())}.${two(d.getMinutes())}`;
  return `${what.replace(/[\\/:*?"<>|%#]/g, '_')} ${time}.${extension}`;
}

export const recordingFileName = (recording: Recording, computerName: string) =>
  videoFileName(computerName, recording.startedAt, recording.type === 'video/webm' ? 'webm' : 'mp4');

/**
 * An address a player can read the recording from; it works for a few hours
 * after its last use. It goes straight to the control plane, as signaling does:
 * the panel's own server stops passing a video on after 30 idle seconds without
 * telling the browser, and a player paused for longer then waits forever.
 */
export async function recordingUrl(nodeId: string, recording: Recording, computerName: string): Promise<string> {
  const { link } = await request<{ link: string }>('POST', `${path(nodeId, recording.id)}/link`);
  return `${controlPlaneUrl()}/api/v1/recordings/play/${link}/${encodeURIComponent(recordingFileName(recording, computerName))}`;
}
