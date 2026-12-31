import { request } from '@/lib/accounts';
import { applyTokens, submitForm, type TokenResponse } from '@/lib/auth';

// Two-step sign-in (ADR-022): a code from an app on the phone besides the password.

const BAD_CODE = 'Kod yanlış ya da süresi geçmiş. Her kod bir kez kullanılır; uygulamada yeni kod çıkınca onu yazın.';
const TOO_MANY_CODES = 'Son 24 saatte çok fazla yanlış kod yazıldı. Yarın tekrar deneyin ya da şifrenizi değiştirin.';

/** Signs in with the ticket that the password got and a code: of the app, or a recovery code. */
export async function signInWithCode(ticket: string, code: string): Promise<void> {
  const messages = { bad_code: BAD_CODE, too_many_codes: TOO_MANY_CODES, ticket_expired: 'Süre doldu. Lütfen şifrenizle yeniden girin.' };
  applyTokens((await submitForm('/auth/login/code', { ticket, code }, messages, 'Giriş başarısız. Lütfen tekrar deneyin.')) as TokenResponse);
}

const MESSAGES: Record<string, string> = {
  bad_code: BAD_CODE,
  too_many_codes: TOO_MANY_CODES,
  wrong_password: 'Şifreniz yanlış.',
  too_many_tries: 'Şifre çok kez yanlış girildi. Lütfen 15 dakika sonra tekrar deneyin.',
  setup_expired: 'Karekodun süresi doldu. Baştan başlayın.',
  already_on: 'İki adımlı giriş zaten açık.',
  not_on: 'İki adımlı giriş zaten kapalı.',
};

export interface TwoFactorState {
  /** false when the control plane has no storage to keep it in. */
  available: boolean;
  enabled: boolean;
  /** ISO time. */
  since?: string;
  /** Recovery codes that were not used yet. */
  recoveryLeft: number;
}

export async function twoFactorState(): Promise<TwoFactorState> {
  const body = (await request('/auth/two-factor')) as { available?: boolean; enabled?: boolean; since?: string; recovery_left?: number } | null;
  return { available: !!body?.available, enabled: !!body?.enabled, since: body?.since, recoveryLeft: body?.recovery_left ?? 0 };
}

const post = (path: string, body: unknown) =>
  request(`/auth/two-factor${path}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }, MESSAGES);

export interface TwoFactorSetup {
  /** What the QR code says; a link that opens the app on the phone itself. */
  uri: string;
  /** For typing it into the app. */
  secret: string;
}

/** Starts turning it on. Nothing changes before enableTwoFactor. */
export const setUpTwoFactor = (password: string) => post('/setup', { password }) as Promise<TwoFactorSetup>;

/** Turns it on with the first code of the app. Returns the recovery codes, which are shown only now. */
export const enableTwoFactor = async (code: string) => ((await post('/enable', { code })) as { recovery_codes: string[] }).recovery_codes;

/** Replaces the recovery codes. */
export const newRecoveryCodes = async (password: string, code: string) =>
  ((await post('/recovery', { password, code })) as { recovery_codes: string[] }).recovery_codes;

export const disableTwoFactor = async (password: string, code: string) => void (await post('/disable', { password, code }));
