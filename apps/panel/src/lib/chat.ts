// Conversations (docs/adr/011-sohbet.md): people, messages, files and the
// calls that ring. The control plane keeps them; it sends what changes through
// a WebSocket (hooks/useChatConnection).

import { getValidAccessToken } from '@/lib/auth';
import { controlPlaneUrl } from '@/lib/controlPlane';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** The longest message the server takes. */
export const MAX_TEXT = 8000;
/** Files in one message. */
export const MAX_FILES = 10;

export interface ChatPerson {
  id: string;
  name: string;
  email: string;
  /** An account for meetings only. */
  guest: boolean;
  online: boolean;
}

export interface ChatMember extends ChatPerson {
  /** The account was deleted; only in a conversation of two. */
  gone: boolean;
  /** The last message this person has seen. */
  read: number;
}

export interface ChatFile {
  id: string;
  name: string;
  size: number;
  /** Set only for what a browser may show: pictures, video, sound. */
  type: string;
}

export type CallState = 'ringing' | 'active' | 'ended' | 'missed' | 'declined' | 'canceled';

/** A call as it stands in the conversation. */
export interface CallRecord {
  meeting: string;
  video: boolean;
  state: CallState;
  answered: string | null;
  ended: string | null;
}

export interface GroupEvent {
  what: 'created' | 'added' | 'removed' | 'left' | 'renamed';
  names: string[];
  title: string;
}

export interface Message {
  id: number;
  chatId: string;
  userId: string;
  name: string;
  text: string;
  files: ChatFile[];
  call: CallRecord | null;
  event: GroupEvent | null;
  sentAt: string;
  editedAt: string | null;
  deletedAt: string | null;
}

/** A call that rings or goes on. */
export interface LiveCall {
  meeting: string;
  by: string;
  byName: string;
  video: boolean;
  state: 'ringing' | 'active';
  /** It rings for this account. */
  rings: boolean;
}

export interface Chat {
  id: string;
  group: boolean;
  title: string;
  createdBy: string;
  createdAt: string;
  members: ChatMember[];
  last: Message | null;
  unread: number;
  call: LiveCall | null;
}

export interface ChatOverview {
  /** The server keeps conversations. */
  available: boolean;
  /** Calls work: the server has a media server for meetings. */
  calls: boolean;
  /** Accounts for meetings only answer; they cannot start a conversation. */
  canStart: boolean;
  /** The largest file, in bytes. */
  maxFile: number;
  /** The panel's https address, '' if there is none. */
  secureUrl: string;
  /** What a browser subscribes to for notifications (lib/push.ts); '' on a server that sends none. */
  pushKey: string;
  people: ChatPerson[];
  chats: Chat[];
}

export class ChatError extends Error {
  constructor(
    message: string,
    public code: string,
    public status: number,
  ) {
    super(message);
  }
}

const MESSAGES: Record<string, string> = {
  chat_not_found: 'Bu sohbet artık yok ya da siz içinde değilsiniz.',
  guest: 'Bu hesap yalnız kendisine açılan sohbetlerde yazabilir.',
  not_yours: 'Bunu yalnız sahibi yapabilir.',
  alone: 'Bu sohbette sizden başka kimse kalmadı.',
  too_large: 'Dosya çok büyük.',
  full: 'Sunucuda dosyalara ayrılan yer doldu.',
  quota: 'Üyeliğinize ayrılan yer doldu. Gönderdiğiniz eski dosyaları ya da toplantı kayıtlarını silerek yer açabilirsiniz.',
  no_calls: 'Sunucuda arama açık değil.',
  call_over: 'Arama bitmiş.',
  bad_request: 'Sunucu bunu kabul etmedi.',
  internal: 'Sunucuda bir hata oldu.',
};

function failure(status: number, code: string): ChatError {
  // An older control plane answers 404 without a code.
  if (!code && status === 404) return new ChatError('Control plane bu sürümde sohbeti desteklemiyor.', 'unsupported', 404);
  return new ChatError(MESSAGES[code] ?? `Sunucu ${status} döndü.`, code, status);
}

const signedOut = () => new ChatError('Oturum kapalı.', 'signed_out', 401);
const unreachable = () => new ChatError('Sunucuya ulaşılamadı.', 'unreachable', 0);

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const token = await getValidAccessToken();
  if (!token) throw signedOut();
  let res: Response;
  try {
    res = await fetch(`${API_BASE}/chat${path}`, {
      method,
      headers: { Authorization: `Bearer ${token}`, ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: 'no-store',
    });
  } catch {
    throw unreachable();
  }
  const answer = res.status === 204 ? null : await res.json().catch(() => null);
  if (!res.ok) throw failure(res.status, (answer as { code?: string } | null)?.code ?? '');
  return answer as T;
}

export interface MessageRow {
  id: number;
  chat_id: string;
  user_id: string;
  name: string;
  text: string;
  files?: ChatFile[];
  call?: { meeting: string; video: boolean; state: CallState; answered?: string; ended?: string };
  event?: { what: GroupEvent['what']; names?: string[]; title?: string };
  sent_at: string;
  edited_at?: string;
  deleted_at?: string;
}

export interface ChatRow {
  id: string;
  group: boolean;
  title: string;
  created_by: string;
  created_at: string;
  members: ChatMember[];
  last: MessageRow | null;
  unread: number;
  call: { meeting: string; by: string; by_name: string; video: boolean; state: 'ringing' | 'active'; rings: boolean } | null;
}

export const toMessage = (m: MessageRow): Message => ({
  id: m.id,
  chatId: m.chat_id,
  userId: m.user_id,
  name: m.name,
  text: m.text,
  files: m.files ?? [],
  call: m.call ? { meeting: m.call.meeting, video: m.call.video, state: m.call.state, answered: m.call.answered ?? null, ended: m.call.ended ?? null } : null,
  event: m.event ? { what: m.event.what, names: m.event.names ?? [], title: m.event.title ?? '' } : null,
  sentAt: m.sent_at,
  editedAt: m.edited_at ?? null,
  deletedAt: m.deleted_at ?? null,
});

export const toChat = (c: ChatRow): Chat => ({
  id: c.id,
  group: c.group,
  title: c.title,
  createdBy: c.created_by,
  createdAt: c.created_at,
  members: c.members,
  last: c.last && toMessage(c.last),
  unread: c.unread,
  call: c.call && { meeting: c.call.meeting, by: c.call.by, byName: c.call.by_name, video: c.call.video, state: c.call.state, rings: c.call.rings },
});

const at = (id: string) => `/chats/${encodeURIComponent(id)}`;

export async function fetchChats(): Promise<ChatOverview> {
  const body = await request<{
    available: boolean;
    calls?: boolean;
    can_start?: boolean;
    max_file?: number;
    secure_url?: string;
    push_key?: string;
    people: ChatPerson[] | null;
    chats: ChatRow[] | null;
  }>('GET', '');
  return {
    available: body.available,
    calls: !!body.calls,
    canStart: !!body.can_start,
    maxFile: body.max_file ?? 0,
    secureUrl: body.secure_url ?? '',
    pushKey: body.push_key ?? '',
    people: body.people ?? [],
    chats: (body.chats ?? []).map(toChat),
  };
}

/** The conversation with one person; the same one every time. */
export const startChat = async (person: string) => toChat((await request<{ chat: ChatRow }>('POST', '/chats', { person })).chat);
export const startGroup = async (title: string, people: string[]) => toChat((await request<{ chat: ChatRow }>('POST', '/chats', { title, people })).chat);
export const renameGroup = (id: string, title: string) => request<null>('PUT', at(id), { title });
export const addPeople = (id: string, people: string[]) => request<null>('POST', `${at(id)}/people`, { people });
/** Takes somebody out of a group; oneself: leaves it. */
export const removePerson = (id: string, user: string) => request<null>('DELETE', `${at(id)}/people/${encodeURIComponent(user)}`);

/** Messages before `before`, or the newest ones. `more`: there are older ones. */
export async function fetchMessages(id: string, before = 0): Promise<{ messages: Message[]; more: boolean }> {
  const page = await request<{ messages: MessageRow[] | null; more: boolean }>('GET', `${at(id)}/messages${before ? `?before=${before}` : ''}`);
  return { messages: (page.messages ?? []).map(toMessage), more: page.more };
}

export const sendMessage = async (id: string, text: string, files: string[]) =>
  toMessage((await request<{ message: MessageRow }>('POST', `${at(id)}/messages`, { text, files })).message);
export const editMessage = async (message: number, text: string) =>
  toMessage((await request<{ message: MessageRow }>('PUT', `/messages/${message}`, { text })).message);
export const deleteMessage = (message: number) => request<null>('DELETE', `/messages/${message}`);
export const markRead = (id: string, message: number) => request<null>('PUT', `${at(id)}/read`, { message });

export const startCall = async (id: string, video: boolean) => (await request<{ meeting: string }>('POST', `${at(id)}/call`, { video })).meeting;
export const answerCall = async (id: string) => (await request<{ meeting: string }>('POST', `${at(id)}/call/answer`)).meeting;
export const declineCall = (id: string) => request<null>('POST', `${at(id)}/call/decline`);
export const endCall = (id: string) => request<null>('POST', `${at(id)}/call/end`);

/**
 * Sends a file to the server; a message then carries it. Straight to the
 * control plane, like recordings: the panel's own server drops slow transfers.
 */
export async function uploadFile(chat: string, file: File, onProgress: (sent: number) => void, signal: AbortSignal): Promise<ChatFile> {
  const token = await getValidAccessToken();
  if (!token) throw signedOut();
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest(); // fetch does not tell how much has been sent
    xhr.open('POST', `${controlPlaneUrl()}/api/v1/chat${at(chat)}/files?name=${encodeURIComponent(file.name)}`);
    xhr.setRequestHeader('Authorization', `Bearer ${token}`);
    xhr.setRequestHeader('Content-Type', file.type || 'application/octet-stream');
    xhr.responseType = 'json';
    xhr.upload.onprogress = (e) => onProgress(e.loaded);
    xhr.onload = () => {
      const answer = xhr.response as { file?: ChatFile; code?: string } | null;
      if (xhr.status === 201 && answer?.file) resolve(answer.file);
      else reject(failure(xhr.status, answer?.code ?? ''));
    };
    xhr.onerror = () => reject(unreachable());
    xhr.onabort = () => reject(new ChatError('Vazgeçildi.', 'aborted', 0));
    signal.addEventListener('abort', () => xhr.abort());
    if (signal.aborted) return xhr.onabort(new ProgressEvent('abort'));
    xhr.send(file);
  });
}

/** Takes back a file that was not sent in a message. */
export const discardFile = (id: string) => request<null>('DELETE', `/files/${encodeURIComponent(id)}`);

/** Links open a file for six hours; one is used again for less than that. */
const LINK_MS = 5 * 60 * 60_000;
const links = new Map<string, { url: Promise<string>; until: number }>();

/** An address the browser can open the file from. */
export function fileUrl(file: ChatFile): Promise<string> {
  const known = links.get(file.id);
  if (known && known.until > Date.now()) return known.url;
  const url = request<{ link: string }>('POST', `/files/${encodeURIComponent(file.id)}/link`).then(
    ({ link }) => `${controlPlaneUrl()}/api/v1/chat/open/${link}/${encodeURIComponent(file.name)}`,
  );
  links.set(file.id, { url, until: Date.now() + LINK_MS });
  url.catch(() => links.delete(file.id));
  return url;
}

/** After the control plane started again, its old links do not work. */
export const forgetFileUrls = () => links.clear();

/** Adds messages to a list, each once and in its newest form, in the order they were sent. */
export function mergeMessages(known: Message[], added: Message[]): Message[] {
  const byId = new Map(known.map((m) => [m.id, m]));
  for (const m of added) byId.set(m.id, m);
  return Array.from(byId.values()).sort((a, b) => a.id - b.id);
}

/** When something last happened in a conversation. */
export const lastTime = (chat: Chat) => Date.parse(chat.last?.sentAt ?? chat.createdAt);

/** The other one in a conversation of two. */
export const otherOf = (chat: Chat, me?: string): ChatMember | undefined => (chat.group ? undefined : chat.members.find((m) => m.id !== me));

/** What a conversation is called for this account: a group's name, or the other person's. */
export const chatName = (chat: Chat, me?: string): string => (chat.group ? chat.title : otherOf(chat, me)?.name || 'Adsız');

/** Every word that was typed is in one of the texts. */
export function matches(query: string, ...texts: string[]): boolean {
  const plain = (s: string) => s.toLocaleLowerCase('tr');
  return plain(query).split(/\s+/).every((word) => texts.some((t) => plain(t).includes(word)));
}

/** How long people talked: "1:05"; '' if they did not. */
function callLength(call: CallRecord): string {
  if (!call.answered || !call.ended) return '';
  const seconds = Math.max(0, Math.round((Date.parse(call.ended) - Date.parse(call.answered)) / 1000));
  const two = (n: number) => String(n).padStart(2, '0');
  const [h, m, s] = [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60];
  return h > 0 ? `${h}:${two(m)}:${two(s)}` : `${m}:${two(s)}`;
}

/** What became of a call, for whoever reads the conversation. `mine`: this account called. */
export function callText(call: CallRecord, mine: boolean): string {
  const what = call.video ? 'Görüntülü arama' : 'Sesli arama';
  switch (call.state) {
    case 'ringing':
      return `${what}, çalıyor`;
    case 'active':
      return `${what} sürüyor`;
    case 'ended':
      return [what, callLength(call)].filter(Boolean).join(', ');
    case 'declined':
      return `${what}, reddedildi`;
    case 'canceled':
      return mine ? `${what}, vazgeçildi` : `Cevapsız ${what.toLocaleLowerCase('tr')}`;
    case 'missed':
      return mine ? `${what}, yanıt yok` : `Cevapsız ${what.toLocaleLowerCase('tr')}`;
  }
}

/** What happened to a group: "Ali gruba ekledi: Ayşe". `mine`: this account did it. */
export function eventText(event: GroupEvent, name: string, mine: boolean): string {
  const names = event.names.join(', ');
  switch (event.what) {
    case 'created':
      return `${mine ? 'Grubu kurdunuz' : `${name} grubu kurdu`}: ${event.title}`;
    case 'added':
      return `${mine ? 'Gruba eklediniz' : `${name} gruba ekledi`}: ${names}`;
    case 'removed':
      return `${mine ? 'Gruptan çıkardınız' : `${name} gruptan çıkardı`}: ${names}`;
    case 'left':
      return mine ? 'Gruptan ayrıldınız' : `${name} gruptan ayrıldı`;
    case 'renamed':
      return `${mine ? 'Grubun adını değiştirdiniz' : `${name} grubun adını değiştirdi`}: ${event.title}`;
  }
}

/** A message in one line, for the list and for notifications. */
export function messagePreview(m: Message, me?: string): string {
  if (m.deletedAt) return 'Mesaj silindi';
  if (m.event) return eventText(m.event, m.name, m.userId === me);
  if (m.call) return callText(m.call, m.userId === me);
  const text = m.text.replace(/\s+/g, ' ');
  if (text) return text;
  return m.files.length > 1 ? `${m.files.length} dosya` : m.files[0]?.type.startsWith('image/') ? 'Fotoğraf' : `Dosya: ${m.files[0]?.name ?? ''}`;
}

const sameDay = (a: Date, b: Date) => a.toDateString() === b.toDateString();

/** "Bugün", "Dün", "Cuma", "12 Aralık", "12 Aralık 2025" */
export function dayName(date: Date, now = new Date()): string {
  const yesterday = new Date(now);
  yesterday.setDate(now.getDate() - 1);
  if (sameDay(date, now)) return 'Bugün';
  if (sameDay(date, yesterday)) return 'Dün';
  if (date < now && now.getTime() - date.getTime() < 6 * 86_400_000) return date.toLocaleDateString('tr-TR', { weekday: 'long' });
  return date.toLocaleDateString('tr-TR', { day: 'numeric', month: 'long', year: date.getFullYear() === now.getFullYear() ? undefined : 'numeric' });
}

export const clockTime = (date: Date) => date.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });

/** For the list: the time today, the day before that. */
export function shortTime(iso: string, now = new Date()): string {
  const date = new Date(iso);
  return sameDay(date, now) ? clockTime(date) : dayName(date, now);
}
