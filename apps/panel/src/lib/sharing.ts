import { request } from '@/lib/accounts';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

// Permissions between accounts that have nothing to do with each other
// (ADR-017): one asks with the other's ID, the other allows it.

/** Fired on window when the control plane says that something here is new. */
export const SHARING_CHANGED = 'sharing-changed';

/** Fired on window to open the "connect by ID" dialog. */
export const CONNECT_BY_ID = 'connect-by-id';

/** An account or a computer, as the other side sees it. */
export interface Party {
  kind: 'account' | 'computer';
  name: string;
  email?: string;
  /** Nobody has checked that the email is theirs. */
  unverified?: boolean;
  /** Whose computer it is. */
  owner?: string;
}

export interface IncomingRequest {
  id: string;
  from: Party;
  to: Party;
  /** The computer asked for; none when the account was asked. */
  computer?: string;
  created_at: string;
}

export interface SentRequest {
  id: string;
  number: string;
  refused: boolean;
  created_at: string;
}

export interface Permission {
  id: string;
  to: Party;
  owner: string;
  /** For all computers of the owner, also the ones added later. */
  all: boolean;
  computers: { id: string; name: string }[];
  expires_at?: string;
  created_at: string;
  may_end: boolean;
}

/** GET /api/v1/sharing. */
export interface Sharing {
  /** false when the control plane has no storage to keep permissions in. */
  available: boolean;
  /** This account's own ID. */
  number: string;
  /** Whether this account decides who connects to its computers. */
  can_give: boolean;
  incoming: IncomingRequest[];
  sent: SentRequest[];
  given: Permission[];
  received: Permission[];
}

/** What is allowed: some computers, or all; hours is 0 for until it is taken back. */
export interface Allowed {
  all: boolean;
  computers: string[];
  hours: number;
}

export const DURATIONS = [
  { hours: 1, label: '1 saat' },
  { hours: 24, label: '1 gün' },
  { hours: 0, label: 'Süresiz' },
];

const MESSAGES: Record<string, string> = {
  unknown_id: 'Bu ID ile bir hesap ya da bilgisayar yok. Rakamları kontrol edin.',
  own_id: 'Bu ID zaten sizin hesabınızdan ya da firmanızdan.',
  cannot_grant: 'Bu hesap izin veremez. Bağlanmak istediğiniz bilgisayarın ID’sini isteyin.',
  refused: 'İsteğiniz kısa süre önce reddedildi. Yarın yeniden isteyebilirsiniz.',
  too_many: 'Bekleyen çok fazla istek ya da izin var. Önce birini silin.',
  too_many_tries: 'Çok fazla ID denendi. Lütfen bir saat sonra tekrar deneyin.',
  not_found: 'Bu istek ya da izin artık yok.',
  no_computers: 'En az bir bilgisayar seçin.',
  bad_computer: 'Seçilen bilgisayarlardan biri artık sizin değil. Sayfayı yenileyip yeniden seçin.',
  storage_required: 'İzin vermek için sunucuda kalıcı depolama açık olmalı.',
};

const post = (path: string, body: unknown = {}) =>
  request(`/sharing${path}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }, MESSAGES);
const remove = (path: string) => request(`/sharing${path}`, { method: 'DELETE' }, MESSAGES);

/** Reads everything into the store. Nothing on an older control plane, or while it cannot be reached. */
export async function loadSharing(): Promise<void> {
  try {
    const sharing = (await request('/sharing')) as Sharing | null;
    if (sharing?.available !== undefined) useAppStore.getState().setSharing(sharing);
  } catch {
    // The last answer stays; the next event or visit asks again.
  }
}

/** Does something, and reads the result whatever came of it. */
async function change<T>(action: Promise<unknown>): Promise<T> {
  try {
    return (await action) as T;
  } finally {
    await loadSharing();
  }
}

/** Asks for permission. `computers` are those one may connect to already. */
export async function askFor(number: string): Promise<{ allowed: boolean; id?: string; computers: string[] }> {
  const answer = await change<{ allowed?: boolean; id?: string; computers?: string[] }>(post('/requests', { number }));
  return { allowed: !!answer.allowed, id: answer.id, computers: answer.computers ?? [] };
}

export const withdraw = (id: string) => change<void>(remove(`/requests/${encodeURIComponent(id)}`));
export const accept = (id: string, allowed: Allowed) => change<void>(post(`/requests/${encodeURIComponent(id)}/accept`, allowed));
export const refuse = (id: string) => change<void>(post(`/requests/${encodeURIComponent(id)}/refuse`));

/** Whose ID this is, before something is allowed to them. */
export const lookUp = async (number: string): Promise<Party> => ((await post('/lookup', { number })) as { party: Party }).party;
export const give = (number: string, allowed: Allowed) => change<void>(post('/grants', { number, ...allowed }));
export const endPermission = (id: string) => change<void>(remove(`/grants/${encodeURIComponent(id)}`));

/** 123456789 as 123 456 789, also while it is being typed. */
export const formatNumber = (number: string) =>
  number
    .replace(/\D/g, '')
    .slice(0, 9)
    .replace(/(\d{3})(?=\d)/g, '$1 ');

export const isNumber = (number: string) => number.replace(/\D/g, '').length === 9;

/** "Ayşe (ayse@example.com)", or the computer and whose it is. */
export function partyName(p: Party): string {
  const more = p.kind === 'account' ? (p.email !== p.name ? p.email : '') : p.owner;
  return more ? `${p.name} (${more})` : p.name;
}

/** "bitiş: 28 Ara 14:05", or "süresiz" for one without an end. */
export function untilText(expiresAt?: string): string {
  if (!expiresAt) return 'süresiz';
  return `bitiş: ${new Date(expiresAt).toLocaleString('tr-TR', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}`;
}

/** The computers this account may let others connect to. */
export const ownComputers = (computers: Computer[]) => computers.filter((c) => !c.shared && c.os !== 'telefon');
