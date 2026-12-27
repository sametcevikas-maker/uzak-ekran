import { applyTokens, submitForm, type TokenResponse } from '@/lib/auth';

// Making an account of one's own (ADR-017).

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

const post = (path: string, body: unknown) =>
  submitForm(`/auth/signup${path}`, body, MESSAGES, 'Üyelik tamamlanamadı. Lütfen tekrar deneyin.');

export interface SignUpState {
  /** People can sign up. */
  open: boolean;
  /** The server mails a code to who forgot their password. */
  reset: boolean;
  /** There is a text on what the server does with personal data. */
  notice: boolean;
}

/** What the server offers to who is not signed in. An older control plane says nothing of it. */
export async function signUpState(): Promise<SignUpState> {
  try {
    const res = await fetch('/api/control-plane/auth/signup', { cache: 'no-store' });
    const state = res.ok ? ((await res.json()) as Partial<SignUpState>) : {};
    return { open: state.open === true, reset: state.reset === true, notice: state.notice === true };
  } catch {
    return { open: false, reset: false, notice: false };
  }
}

/** The text on personal data, or null when it cannot be had now. */
export async function readNotice(): Promise<string | null> {
  try {
    const res = await fetch('/api/control-plane/auth/notice', { cache: 'no-store' });
    return res.ok ? ((await res.json()) as { text: string }).text : null;
  } catch {
    return null;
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
