// Meetings (docs/adr/010-toplanti.md): the control plane says who may be in
// which and keeps the chat; picture and sound go through LiveKit.

import { getValidAccessToken } from '@/lib/auth';
import { controlPlaneSocketUrl } from '@/lib/controlPlane';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** The query parameter that opens a meeting: <panel>/?toplanti=abc-defg-hij */
export const MEETING_PARAM = 'toplanti';

/** When a planned meeting is held. */
export interface Plan {
  /** The first time. */
  firstAt: string;
  minutes: number;
  /** Where the time of day stays the same all year: Europe/Istanbul. */
  zone: string;
  repeat: '' | 'daily' | 'weekly' | 'monthly';
  /** 2: every other day, week or month. */
  every: number;
  /** Of a weekly one: 1 is Monday, 7 is Sunday. */
  days: number[];
  /** The last day there may be one, as 2027-01-31; '' for no end. */
  until: string;
}

export interface Meeting {
  id: string;
  title: string;
  hostName: string;
  /** This account runs the meeting: its creator, or an admin. */
  isHost: boolean;
  createdAt: string;
  /** The time it is on, or next; the last one when all are over. null for one started right away. */
  startsAt: string | null;
  plan: Plan | null;
  /** null until the host ends it */
  endedAt: string | null;
  /** How many devices are in it now. */
  people: number;
  /** It is being recorded now. */
  recording: boolean;
  /** How many recordings of it this account can watch; known in the list only. */
  recordings: number;
  /** People without an account can ask to come in; only its host learns this, and how many wait. */
  guestLink: boolean;
  waiting: number;
  /** Set for a call: the conversation it is in. */
  chatId: string | null;
}

export interface MeetingList {
  /** The server has what meetings need (LiveKit, storage). */
  available: boolean;
  /** LiveKit answers. */
  mediaUp: boolean;
  /** Accounts for meetings only cannot start one. */
  canCreate: boolean;
  /** The panel's https address, '' if there is none. */
  secureUrl: string;
  meetings: Meeting[];
}

export interface Person {
  id: string;
  name: string;
  email: string;
}

export interface ChatMessage {
  id: number;
  userId: string;
  name: string;
  text: string;
  sentAt: string;
}

/** How this browser last joined a meeting, and looks at them. */
export interface MeetingPrefs {
  name?: string;
  microphone: boolean;
  camera: boolean;
  microphoneId?: string;
  cameraId?: string;
  speakerId?: string;
  /** What is behind this person is blurred in their camera. */
  blur?: boolean;
  /** The page of meetings shows a calendar, not a list. */
  calendar?: boolean;
}

export class MeetingError extends Error {
  constructor(
    message: string,
    public code: string,
    public status: number,
  ) {
    super(message);
  }
}

const MESSAGES: Record<string, string> = {
  meeting_not_found: 'Böyle bir toplantı yok. Kodu kontrol edin; toplantı silinmiş de olabilir.',
  ended: 'Bu toplantı bitti.',
  removed: 'Toplantıyı yöneten kişi sizi çıkardı; bu toplantıya yeniden katılamazsınız.',
  door: 'Dışarıdan gelenleri bu toplantıya yöneten kişi tek tek alıyor. Ondan misafir linkini isteyip o linkle katılın.',
  not_host: 'Bunu yalnız toplantıyı yöneten kişi yapabilir.',
  not_joined: 'Önce toplantıya katılın.',
  guest: 'Bu hesap toplantılara katılabilir ama toplantı açamaz.',
  bad_request: 'Sunucu bu bilgiyi kabul etmedi.',
  not_in_meeting: 'Bu kişi artık toplantıda değil.',
  media_down: 'Toplantı sunucusu yanıt vermiyor. Biraz sonra yeniden deneyin.',
  no_recordings: 'Bu sunucuda toplantı kaydı kapalı.',
  recording_not_found: 'Kayıt bulunamadı; silinmiş olabilir.',
  recording: 'Bu kayıt sürüyor; önce kaydı durdurun.',
  no_link: 'Bu link bir toplantı açmıyor. Sizi çağıran kişiden yeni bir link isteyin.',
  no_guest: 'Toplantı sizi tanımıyor. Sayfayı yenileyip yeniden katılın.',
  refused: 'Toplantıyı yöneten kişi sizi içeri almadı.',
  too_many: 'Çok sık denendi. Biraz sonra yeniden deneyin.',
  quota: 'Toplantıyı kuran kişinin üyeliğine ayrılan yer doldu; eski kayıtlar silinince yeniden kayıt yapılabilir.',
  disk_full: 'Sunucuda kayıt için yer yok: en az 2 GB boş yer gerekiyor.',
};

/** What a guest holds in place of an account (lib/guests.ts); for as long as the page is open. */
let guestPass: string | null = null;
export const enterAsGuest = (pass: string | null) => {
  guestPass = pass;
};

/** Asks the control plane's /meetings API, or, for a guest, the part of it that is for guests. */
export async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  if (guestPass) return ask(method, `/guests/meetings${path}`, body, guestPass);
  const token = await getValidAccessToken();
  if (!token) throw new MeetingError('Oturum kapalı.', 'signed_out', 401);
  return ask(method, `/meetings${path}`, body, token);
}

/** `keepalive`: also when the page is closing. */
export async function ask<T>(method: string, path: string, body: unknown, token: string | null, keepalive = false): Promise<T> {
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      method,
      headers: { ...(token ? { Authorization: `Bearer ${token}` } : {}), ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: 'no-store',
      keepalive,
    });
  } catch {
    throw new MeetingError('Sunucuya ulaşılamadı.', 'unreachable', 0);
  }
  const answer = res.status === 204 ? null : await res.json().catch(() => null);
  if (!res.ok) {
    const code = (answer as { code?: string } | null)?.code ?? '';
    // An older control plane answers 404 without a code.
    if (!code && res.status === 404) throw new MeetingError('Control plane bu sürümde toplantıyı desteklemiyor.', 'unsupported', 404);
    throw new MeetingError(MESSAGES[code] ?? `Sunucu ${res.status} döndü.`, code, res.status);
  }
  return answer as T;
}

export interface MeetingRow {
  id: string;
  title: string;
  host_name: string;
  is_host: boolean;
  created_at: string;
  starts_at: string | null;
  ended_at: string | null;
  people: number;
  recording?: boolean;
  recordings?: number;
  plan?: { first_at: string; minutes: number; zone: string; repeat: Plan['repeat']; every: number; days: number[]; until: string };
  guest_link?: boolean;
  waiting?: number;
  chat_id?: string;
}

export const toMeeting = (m: MeetingRow): Meeting => ({
  id: m.id,
  title: m.title,
  hostName: m.host_name,
  isHost: m.is_host,
  createdAt: m.created_at,
  startsAt: m.starts_at,
  plan: m.plan ? { firstAt: m.plan.first_at, minutes: m.plan.minutes, zone: m.plan.zone, repeat: m.plan.repeat, every: m.plan.every, days: m.plan.days, until: m.plan.until } : null,
  endedAt: m.ended_at,
  people: m.people,
  recording: !!m.recording,
  recordings: m.recordings ?? 0,
  guestLink: !!m.guest_link,
  waiting: m.waiting ?? 0,
  chatId: m.chat_id ?? null,
});

interface MessageRow {
  id: number;
  user_id: string;
  name: string;
  text: string;
  sent_at: string;
}

const toMessage = (m: MessageRow): ChatMessage => ({ id: m.id, userId: m.user_id, name: m.name, text: m.text, sentAt: m.sent_at });

const at = (id: string) => `/${encodeURIComponent(id)}`;

export async function fetchMeetings(): Promise<MeetingList> {
  const body = await request<{
    available: boolean;
    media?: boolean;
    can_create?: boolean;
    secure_url?: string;
    meetings: MeetingRow[] | null;
  }>('GET', '');
  return {
    available: body.available,
    mediaUp: !!body.media,
    canCreate: !!body.can_create,
    secureUrl: body.secure_url ?? '',
    meetings: (body.meetings ?? []).map(toMeeting),
  };
}

/**
 * What somebody with the link sees before joining. `name` is what the account is
 * called; `invited` are the others who see the meeting, which only its host learns.
 */
export async function fetchMeeting(id: string): Promise<{ meeting: Meeting; name: string; secureUrl: string; invited: string[] }> {
  const body = await request<{ meeting: MeetingRow; name: string; secure_url: string; invited?: string[] | null }>('GET', at(id));
  return { meeting: toMeeting(body.meeting), name: body.name, secureUrl: body.secure_url, invited: body.invited ?? [] };
}

/** Opens one for right now; for later, see lib/calendar.ts. */
export async function startMeeting(title: string): Promise<Meeting> {
  return toMeeting((await request<{ meeting: MeetingRow }>('POST', '', { title })).meeting);
}

export async function fetchPeople(): Promise<Person[]> {
  return (await request<{ people: Person[] | null }>('GET', '/people')).people ?? [];
}

export const deleteMeeting = (id: string) => request<null>('DELETE', at(id));
export const endMeeting = (id: string) => request<null>('POST', `${at(id)}/end`);

/** Lets this browser in. The answer is what LiveKit asks for. */
export const joinMeeting = (id: string, name: string) =>
  request<{ token: string; identity: string }>('POST', `${at(id)}/join`, { name, device: deviceId() });

/** The emails of the accounts that are in a meeting now, by their id. */
export const fetchEmails = async (id: string) => (await request<{ emails: Record<string, string> }>('GET', `${at(id)}/emails`)).emails;

export async function fetchMessages(id: string): Promise<ChatMessage[]> {
  return ((await request<{ messages: MessageRow[] | null }>('GET', `${at(id)}/messages`)).messages ?? []).map(toMessage);
}

export async function sendMessage(id: string, name: string, text: string): Promise<ChatMessage> {
  return toMessage((await request<{ message: MessageRow }>('POST', `${at(id)}/messages`, { name, text })).message);
}

export const raiseHand = (id: string, raised: boolean) => request<null>('PUT', `${at(id)}/hand`, { device: deviceId(), raised });

export const muteParticipant = (id: string, identity: string, track: string) =>
  request<null>('POST', `${at(id)}/participants/${encodeURIComponent(identity)}/mute`, { track });

export const removeParticipant = (id: string, identity: string) =>
  request<null>('DELETE', `${at(id)}/participants/${encodeURIComponent(identity)}`);

/** Where LiveKit's signaling is reached: through the control plane. */
export const meetingServerUrl = () => `${controlPlaneSocketUrl()}/livekit`;

/**
 * Tells this tab from the account's others. It outlives a reload, so that a
 * page that comes back replaces the one it was instead of standing next to it.
 */
export function deviceId(): string {
  const KEY = 'uzek-meeting-device';
  let id = sessionStorage.getItem(KEY);
  if (!id) {
    id = Array.from(crypto.getRandomValues(new Uint8Array(8)), (b) => b.toString(16).padStart(2, '0')).join('');
    sessionStorage.setItem(KEY, id);
  }
  return id;
}

/** A chat message from the server's data packet; null for anything else. */
export function parseChatPacket(payload: Uint8Array): ChatMessage | null {
  try {
    const row = JSON.parse(new TextDecoder().decode(payload)) as MessageRow;
    return typeof row.id === 'number' && typeof row.text === 'string' ? toMessage(row) : null;
  } catch {
    return null;
  }
}

/** Adds messages to a list, each once, in the order they were sent. */
export function mergeMessages(known: ChatMessage[], added: ChatMessage[]): ChatMessage[] {
  const byId = new Map(known.map((m) => [m.id, m]));
  for (const m of added) byId.set(m.id, m);
  return Array.from(byId.values()).sort((a, b) => a.id - b.id);
}

const MEETING_ID = /^[a-z]{3}-[a-z]{4}-[a-z]{3}$/;

/** The meeting in something a person typed or pasted: a code or a link. */
export function parseMeetingCode(text: string): string | null {
  const typed = text.trim();
  const fromLink = /[?&]toplanti=([^&#\s]+)/.exec(typed)?.[1];
  const letters = (fromLink ?? typed).toLowerCase().replace(/[\s-]/g, '');
  const id = `${letters.slice(0, 3)}-${letters.slice(3, 7)}-${letters.slice(7)}`;
  return MEETING_ID.test(id) ? id : null;
}

/** The link to share: the https address when there is one, since cameras need it. */
export const meetingLink = (id: string, secureUrl: string) =>
  `${(secureUrl || window.location.origin).replace(/\/+$/, '')}/?${MEETING_PARAM}=${id}`;

/** The year only when it is not this one: a mistyped year must not look like this year's date. */
export function formatMeetingTime(date: string): string {
  const d = new Date(date);
  const year = d.getFullYear() === new Date().getFullYear() ? undefined : 'numeric';
  return d.toLocaleString('tr-TR', { weekday: 'short', day: 'numeric', month: 'long', year, hour: '2-digit', minute: '2-digit' });
}

/** A date with its year, for when the year may be what is wrong. */
export const formatFullTime = (date: Date) =>
  date.toLocaleString('tr-TR', { day: 'numeric', month: 'long', year: 'numeric', hour: '2-digit', minute: '2-digit' });

/** The value a datetime-local field takes: local time, to the minute. */
export function toTimeField(date: Date): string {
  const two = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${two(date.getMonth() + 1)}-${two(date.getDate())}T${two(date.getHours())}:${two(date.getMinutes())}`;
}

/** What the plan form opens with: the next full or half hour. */
export function nextHalfHour(now: Date): Date {
  const next = new Date(now);
  next.setMinutes(now.getMinutes() < 30 ? 30 : 60, 0, 0);
  return next;
}

/** What to paste into a mail or a message. */
export const invitation = (m: Meeting, secureUrl: string, repeats = '') =>
  [m.title, m.startsAt && [formatMeetingTime(m.startsAt), repeats].filter(Boolean).join(' · '), meetingLink(m.id, secureUrl)].filter(Boolean).join('\n');

/** A planned meeting stays among the coming ones at least this long after its time. */
const LATE_MS = 60 * 60_000;
const stillComing = (m: Meeting, now: number) => !!m.startsAt && Date.parse(m.startsAt) + Math.max(LATE_MS, (m.plan?.minutes ?? 0) * 60_000) > now;

/** The lists the meetings page shows, each in the order people look for things in it. */
export function groupMeetings(meetings: Meeting[], now: number): { live: Meeting[]; coming: Meeting[]; past: Meeting[] } {
  const live: Meeting[] = [];
  const coming: Meeting[] = [];
  const past: Meeting[] = [];
  for (const m of meetings) {
    if (m.people > 0 && !m.endedAt) live.push(m);
    else if (!m.endedAt && stillComing(m, now)) coming.push(m);
    else past.push(m);
  }
  coming.sort((a, b) => Date.parse(a.startsAt!) - Date.parse(b.startsAt!));
  return { live, coming, past };
}

/** "Ayşe Kaya" -> "AK" */
export function initials(name: string): string {
  const words = name.split(/\s+/).filter((w) => w && !w.startsWith('(')); // not "(misafir)"
  return [words[0], words.length > 1 ? words[words.length - 1] : ''].map((w) => (w ? Array.from(w)[0].toLocaleUpperCase('tr') : '')).join('') || '?';
}

/** A color that stays with a person, dark enough for white letters. */
export function personColor(id: string): string {
  let hash = 0;
  for (const c of id) hash = (hash * 31 + c.charCodeAt(0)) >>> 0;
  return `hsl(${hash % 360} 55% 36%)`;
}

/** How many columns show `count` 16:9 pictures largest in this space. */
export function gridColumns(count: number, width: number, height: number, gap = 8): number {
  let best = 1;
  let bestWidth = 0;
  for (let columns = 1; columns <= count; columns++) {
    const rows = Math.ceil(count / columns);
    const tile = Math.min((width - gap * (columns - 1)) / columns, (((height - gap * (rows - 1)) / rows) * 16) / 9);
    if (tile > bestWidth) {
      best = columns;
      bestWidth = tile;
    }
  }
  return best;
}

/**
 * Who gets a tile when there are more people than places: yourself and whoever
 * spoke last. They keep the order they came in, so that tiles do not jump
 * whenever somebody else speaks.
 */
export function visiblePeople<T extends { isLocal: boolean; lastSpokeAt?: Date }>(people: T[], limit: number): T[] {
  if (people.length <= limit) return people;
  const rank = (p: T) => (p.isLocal ? Infinity : p.lastSpokeAt?.getTime() ?? 0);
  const chosen = new Set([...people].sort((a, b) => rank(b) - rank(a)).slice(0, limit));
  return people.filter((p) => chosen.has(p));
}

/** Splits text into plain parts and http(s) links. */
export function splitLinks(text: string): { text: string; link: boolean }[] {
  return text
    .split(/(https?:\/\/[^\s<>"]*[^\s<>".,;:!?)\]}'])/)
    .map((part, i) => ({ text: part, link: i % 2 === 1 }))
    .filter((part) => part.text !== '');
}

/** The browser gives cameras and microphones to this page: not over plain http. */
export const devicesAllowed = () => typeof navigator !== 'undefined' && !!navigator.mediaDevices?.getUserMedia;

/** iPhones and iPads cannot share their screen from a browser. */
export const screenShareAllowed = () => typeof navigator !== 'undefined' && !!navigator.mediaDevices?.getDisplayMedia;

/** Why a camera or a microphone did not open. */
export function deviceProblem(error: unknown, what: 'Kamera' | 'Mikrofon'): string {
  const name = error instanceof Error ? error.name : '';
  if (name === 'NotAllowedError' || name === 'SecurityError')
    return `${what} izni verilmedi. Adres çubuğundaki simgeden bu sayfaya izin verin.`;
  if (name === 'NotFoundError' || name === 'OverconstrainedError') return `${what} bulunamadı.`;
  if (name === 'NotReadableError' || name === 'AbortError') return `${what} açılamadı; başka bir program kullanıyor olabilir.`;
  return `${what} açılamadı.`;
}
