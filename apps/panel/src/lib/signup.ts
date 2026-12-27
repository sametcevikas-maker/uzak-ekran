import { applyTokens, type TokenResponse } from '@/lib/auth';

// Making an account of one's own (ADR-017). Same rewrite as lib/auth.ts.
const API_BASE = '/api/control-plane/auth/signup';

export type SignUpKind = 'personal' | 'company';

export interface SignUpForm {
  kind: SignUpKind;
  name: string;
  email: string;
  password: string;
  phone: string;
  company: string;
}

const MESSAGES: Record<string, string> = {
  signup_closed: 'Bu sunucuda üyelik kapalı. Hesabı yöneticiniz açar.',
  name_required: 'Adınızı ve soyadınızı yazın.',
  bad_name: 'Ad en çok 60 karakter olabilir.',
  company_required: 'Kurumsal üyelikte firma adı zorunludur.',
  bad_company: 'Firma adı en çok 120 karakter olabilir.',
  invalid_email: 'E-posta adresi geçerli değil.',
  bad_password: 'Şifre en az 8 karakter olmalı (en çok 72).',
  bad_phone: 'Telefon numarası geçerli değil.',
  email_taken: 'Bu e-posta ile zaten bir hesap var. Giriş yapabilirsiniz.',
  too_many_signups: 'Kısa sürede çok fazla üyelik denendi. Lütfen bir saat sonra tekrar deneyin.',
  too_many_codes: 'Bu e-postaya çok fazla kod istendi. Lütfen bir saat sonra tekrar deneyin.',
  too_many: 'Sunucu şu anda yeni üye alamıyor.',
  mail_failed: 'Doğrulama kodu gönderilemedi. Lütfen daha sonra tekrar deneyin.',
  bad_code: 'Kod yanlış. E-postadaki 6 haneyi kontrol edin.',
  code_expired: 'Kodun süresi doldu ya da çok kez yanlış girildi. Yeni kod isteyin.',
  storage: 'Sunucu veritabanına yazamadı; hesap açılmadı.',
};

export class SignUpError extends Error {
  constructor(message: string, public code: string) {
    super(message);
  }
}

async function post(path: string, body: unknown): Promise<unknown> {
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
  } catch {
    throw new SignUpError('Sunucuya ulaşılamadı.', '');
  }
  const answer = (await res.json().catch(() => null)) as { code?: string } | null;
  if (!res.ok) {
    const code = answer?.code ?? '';
    throw new SignUpError(MESSAGES[code] ?? 'Üyelik tamamlanamadı. Lütfen tekrar deneyin.', code);
  }
  return answer;
}

/** Whether people can sign up here. An older control plane has no such thing. */
export async function signUpOpen(): Promise<boolean> {
  try {
    const res = await fetch(API_BASE, { cache: 'no-store' });
    return res.ok && ((await res.json()) as { open?: boolean }).open === true;
  } catch {
    return false;
  }
}

/** Sends the form. Returns the ID to verify with the mailed code, or null when that is not needed: then this signs in. */
export async function signUp(form: SignUpForm): Promise<string | null> {
  const answer = (await post('', { ...form, company: form.kind === 'company' ? form.company : '' })) as Partial<TokenResponse> & { id?: string };
  if (answer.id) return answer.id;
  applyTokens(answer as TokenResponse);
  return null;
}

/** Makes the account with the mailed code, and signs in. */
export async function verifySignUp(id: string, code: string): Promise<void> {
  applyTokens((await post('/verify', { id, code })) as TokenResponse);
}
