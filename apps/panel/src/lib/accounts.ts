import { getValidAccessToken } from '@/lib/auth';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** A panel sign-in account, from GET /api/v1/auth/users. */
export interface Account {
  id: string;
  email: string;
  /** The same as the email for an account without a name. */
  name?: string;
  /** 'admin', 'member' or 'meeting': joins meetings and nothing else. */
  role: string;
  /** Defined on the server (.env or config); cannot be deleted here. */
  builtin: boolean;
}

export interface Accounts {
  users: Account[];
  /** Whether the signed-in account may add and delete accounts. */
  canManage: boolean;
  /** false when the control plane has no storage to keep accounts in. */
  available: boolean;
}

export class AccountsApiError extends Error {
  constructor(message: string, public status: number) {
    super(message);
  }
}

const MESSAGES: Record<string, string> = {
  email_taken: 'Bu e-posta ile zaten bir hesap var.',
  invalid_email: 'E-posta adresi geçerli değil.',
  bad_name: 'Ad en çok 60 karakter olabilir.',
  bad_password: 'Şifre en az 8 karakter olmalı (en çok 72).',
  too_many: 'Daha fazla hesap eklenemez; önce birini silin.',
  account_not_found: 'Hesap bulunamadı (silinmiş olabilir).',
  builtin_account: 'Bu hesap sunucu ayarında tanımlı; buradan silinemez.',
  not_admin: 'Hesapları yalnız yönetici hesabı ekleyip silebilir.',
  storage_required: 'Hesap eklemek için sunucuda kalıcı depolama açık olmalı.',
  storage: 'Sunucu veritabanına yazamadı; değişiklik yapılmadı.',
};

async function request(path: string, init?: RequestInit): Promise<unknown> {
  const token = await getValidAccessToken();
  if (!token) throw new AccountsApiError('Oturum kapalı.', 401);
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      ...init,
      headers: { ...(init?.headers ?? {}), Authorization: `Bearer ${token}` },
      cache: 'no-store',
    });
  } catch {
    throw new AccountsApiError('Sunucuya ulaşılamadı.', 0);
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
    // An older control plane answers 404 without a code.
    if (!code && res.status === 404) message = 'Control plane bu sürümde hesap eklemeyi desteklemiyor.';
    throw new AccountsApiError(message, res.status);
  }
  return body;
}

export async function fetchAccounts(): Promise<Accounts> {
  const body = (await request('/auth/users')) as { users?: Account[] | null; can_manage?: boolean; available?: boolean } | null;
  return { users: body?.users ?? [], canManage: !!body?.can_manage, available: !!body?.available };
}

export interface NewAccount {
  email: string;
  password: string;
  /** What others see in meetings. */
  name?: string;
  /** May join meetings, and see no computer. */
  meetingsOnly?: boolean;
}

export async function addAccount({ email, password, name, meetingsOnly }: NewAccount): Promise<void> {
  await request('/auth/users', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ email, password, ...(name ? { name } : {}), ...(meetingsOnly ? { role: 'meeting' } : {}) }),
  });
}

export async function deleteAccount(id: string): Promise<void> {
  await request(`/auth/users/${encodeURIComponent(id)}`, { method: 'DELETE' });
}
