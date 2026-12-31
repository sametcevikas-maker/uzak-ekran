import { getValidAccessToken } from '@/lib/auth';
import { useAppStore } from '@/store';
import type { Company } from '@/types';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** What an account may do (ADR-016), from the least to the most. */
export type Role = 'meeting' | 'member' | 'company_admin' | 'admin';

export const ROLES: Record<Role, { label: string; about: string }> = {
  member: { label: 'Kullanıcı', about: 'Yalnız seçtiğiniz bilgisayarları görür ve onlara bağlanır.' },
  meeting: { label: 'Yalnız toplantı', about: 'Sohbete ve toplantılara katılır; bilgisayarları görmez, onlara bağlanamaz.' },
  company_admin: { label: 'Firma yöneticisi', about: 'Firmanın bütün bilgisayarlarına bağlanır; firmaya bilgisayar ve hesap ekler, siler.' },
  admin: { label: 'Sunucu yöneticisi', about: 'Bütün firmaları, bilgisayarları ve hesapları yönetir.' },
};

/** The role of an account, the least of those with computers when this panel does not know it. */
export const roleOf = (role: string | undefined): Role => (role && role in ROLES ? (role as Role) : 'member');

/** What an account is given. The computers only count for a member, and only without allComputers. */
export interface Access {
  role: Role;
  /** Every computer of the company, also the ones added later. */
  allComputers: boolean;
  /** Computer IDs. */
  computers: string[];
}

/** A panel sign-in account, from GET /api/v1/auth/users. */
export interface Account extends Access {
  id: string;
  email: string;
  /** The same as the email for an account without a name. */
  name?: string;
  /** ID of its company. */
  company: string;
  /** Defined on the server (.env or config); cannot be deleted here. */
  builtin: boolean;
  phone?: string;
  /** It was made without showing that the email is theirs. */
  unverified: boolean;
  /** Signing in takes a code besides the password. */
  twoFactor: boolean;
}

export interface Accounts {
  users: Account[];
  /** Whether the signed-in account may add, change and delete accounts. */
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
  too_many_accounts: 'Üyeliğinize en çok bu kadar hesap eklenebilir; önce kullanmadığınız birini silin.',
  account_not_found: 'Hesap bulunamadı (silinmiş olabilir).',
  builtin_account: 'Bu hesap sunucu ayarında tanımlı; buradan değiştirilemez.',
  own_account: 'Kendi yetkinizi ve firmanızı değiştiremezsiniz; başka bir yönetici yapabilir.',
  bad_role: 'Bu yetki bu firmada verilemez.',
  bad_computer: 'Seçilen bilgisayarlardan biri artık bu firmada değil. Sayfayı yenileyip yeniden seçin.',
  company_not_found: 'Firma bulunamadı (silinmiş olabilir).',
  signed_up: 'Kendisi üye olan bir hesabın firması değiştirilemez. Bilgisayarlarına ID ile izin isteyin.',
  not_admin: 'Bunu yalnız yönetici yapabilir.',
  not_on: 'İki adımlı giriş zaten kapalı.',
  storage_required: 'Hesap eklemek için sunucuda kalıcı depolama açık olmalı.',
  storage: 'Sunucu veritabanına yazamadı; değişiklik yapılmadı.',
};

/** Asks the control plane; `messages` says what its error codes mean, beside the ones known here. */
export async function request(path: string, init?: RequestInit, messages: Record<string, string> = {}): Promise<unknown> {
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
    let message = messages[code] ?? MESSAGES[code] ?? `Sunucu ${res.status} döndü.`;
    // An older control plane answers 404 without a code.
    if (!code && res.status === 404) message = 'Control plane bu sürümde bunu desteklemiyor.';
    throw new AccountsApiError(message, res.status);
  }
  return body;
}

interface ApiAccount {
  id: string;
  email: string;
  name?: string;
  role?: string;
  company?: string;
  all_computers?: boolean;
  computers?: string[] | null;
  builtin?: boolean;
  phone?: string;
  unverified?: boolean;
  two_factor?: boolean;
}

const toAccount = (u: ApiAccount): Account => ({
  id: u.id,
  email: u.email,
  name: u.name,
  role: roleOf(u.role),
  company: u.company ?? MAIN_COMPANY,
  allComputers: !!u.all_computers,
  computers: u.computers ?? [],
  builtin: !!u.builtin,
  phone: u.phone,
  unverified: !!u.unverified,
  twoFactor: !!u.two_factor,
});

/** The name somebody was given, '' for an account that only has an email. */
export const givenName = (u: Pick<Account, 'name' | 'email'>) => (u.name && u.name !== u.email ? u.name : '');

/** The role with the computers it needs, as the control plane takes them. */
const accessBody = ({ role, allComputers, computers }: Access) =>
  role === 'member' ? { role, all_computers: allComputers, computers: allComputers ? [] : computers } : { role };

const json = (method: string, body: unknown): RequestInit => ({
  method,
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify(body),
});

export async function fetchAccounts(): Promise<Accounts> {
  const body = (await request('/auth/users')) as { users?: ApiAccount[] | null; can_manage?: boolean; available?: boolean } | null;
  return { users: (body?.users ?? []).map(toAccount), canManage: !!body?.can_manage, available: !!body?.available };
}

export interface NewAccount {
  email: string;
  password: string;
  /** What others see in meetings. */
  name?: string;
  company: string;
  access: Access;
}

export async function addAccount({ email, password, name, company, access }: NewAccount): Promise<void> {
  await request('/auth/users', json('POST', { email, password, ...(name ? { name } : {}), company, ...accessBody(access) }));
}

/** What to change about an account; what is left out stays as it is. */
export interface AccountChange {
  /** Empty: the account has no name any more. */
  name?: string;
  /** Another company, where the account has none of its old computers. */
  company?: string;
  access?: Access;
}

/** Takes effect at once, also for what the account has open. */
export async function updateAccount(id: string, { access, ...rest }: AccountChange): Promise<void> {
  await request(`/auth/users/${encodeURIComponent(id)}`, json('PUT', { ...rest, ...(access ? accessBody(access) : {}) }));
}

export async function deleteAccount(id: string): Promise<void> {
  await request(`/auth/users/${encodeURIComponent(id)}`, { method: 'DELETE' });
}

/** Lets somebody who lost their phone and recovery codes in with the password alone. */
export async function turnTwoFactorOff(id: string): Promise<void> {
  await request(`/auth/users/${encodeURIComponent(id)}/two-factor`, { method: 'DELETE' });
}

/** The company that is always there: of who runs the server. */
export const MAIN_COMPANY = 'main';

const COMPANY_MESSAGES: Record<string, string> = {
  bad_name: 'Firma adı 1-120 karakter olmalı.',
  name_taken: 'Bu adla bir firma zaten var.',
  too_many: 'Daha fazla firma eklenemez.',
  company_in_use: 'Firmada hesap ya da bilgisayar var. Önce onları silin ya da taşıyın.',
  main_company: 'Ana firma silinemez.',
  storage_required: 'Firma eklemek için sunucuda kalıcı depolama açık olmalı.',
  node_not_found: 'Bilgisayar bulunamadı (silinmiş olabilir).',
  not_operator: 'Firmaları yalnız sunucu yöneticisi değiştirebilir.',
};

/** Reads the companies into the store. An older control plane has none, and says so with a 404. */
export async function loadCompanies(): Promise<void> {
  try {
    const body = (await request('/companies')) as { companies?: Company[] | null } | null;
    useAppStore.getState().setCompanies(body?.companies ?? []);
  } catch (error) {
    if (error instanceof AccountsApiError && error.status === 404) useAppStore.getState().setCompanies([]);
  }
}

/** Changes the companies, and reads them again whatever came of it. */
async function changeCompanies(path: string, init: RequestInit): Promise<void> {
  try {
    await request(path, init, COMPANY_MESSAGES);
  } finally {
    await loadCompanies();
  }
}

export const addCompany = (name: string) => changeCompanies('/companies', json('POST', { name }));
export const renameCompany = (id: string, name: string) => changeCompanies(`/companies/${encodeURIComponent(id)}`, json('PUT', { name }));
export const deleteCompany = (id: string) => changeCompanies(`/companies/${encodeURIComponent(id)}`, { method: 'DELETE' });

/** Moves a computer to another company. The accounts of the old one lose it. */
export const moveComputer = (nodeId: string, company: string) =>
  changeCompanies(`/nodes/${encodeURIComponent(nodeId)}/company`, json('PUT', { company }));
