import { FormError, getValidAccessToken, replaceSession, signedIn, submitForm, type TokenResponse } from '@/lib/auth';

// A new password: with a code from a mail, or with the old one.

const MESSAGES: Record<string, string> = {
  reset_closed: 'Bu sunucu e-posta göndermiyor. Yeni şifre için yöneticinize başvurun.',
  invalid_email: 'E-posta adresi geçerli değil.',
  too_many_resets: 'Çok fazla kod istendi. Lütfen bir saat sonra tekrar deneyin.',
  bad_password: 'Şifre en az 8 karakter olmalı (en çok 72).',
  bad_code: 'Kod yanlış. E-postadaki 6 haneyi kontrol edin.',
  code_expired: 'Kodun süresi doldu ya da çok kez yanlış girildi. Yeni kod isteyin.',
  wrong_password: 'Şu anki şifreniz yanlış.',
  too_many_tries: 'Şifre çok kez yanlış girildi. Lütfen 15 dakika sonra tekrar deneyin.',
  builtin_account: 'Bu hesabın şifresi yalnız sunucunun ayar dosyasında değiştirilir.',
  storage: 'Sunucu veritabanına yazamadı; şifre değişmedi.',
};

const FALLBACK = 'Şifre değiştirilemedi. Lütfen tekrar deneyin.';

/** Why a form about a password cannot be sent, or ''. */
export function passwordProblem(password: string, repeat: string): string {
  if (password.length < 8) return 'Şifre en az 8 karakter olmalı.';
  return password === repeat ? '' : 'İki şifre aynı değil.';
}

/** Has a code sent, if the email has an account: the server does not say. Returns the ID that goes with it. */
export async function forgotPassword(email: string): Promise<string> {
  return ((await submitForm('/auth/password/forgot', { email }, MESSAGES, FALLBACK)) as { id: string }).id;
}

/** Sets a password with the mailed code, and signs in, or returns a ticket for signInWithCode. */
export async function resetPassword(id: string, code: string, password: string): Promise<string | null> {
  return signedIn((await submitForm('/auth/password/reset', { id, code, password }, MESSAGES, FALLBACK)) as TokenResponse);
}

/** Changes the password of who is signed in. All their other sessions end. */
export async function changePassword(current: string, password: string): Promise<void> {
  const token = await getValidAccessToken();
  if (!token) throw new FormError('Oturum kapalı.', '');
  await replaceSession(submitForm('/auth/password', { current, password }, MESSAGES, FALLBACK, { method: 'PUT', token }) as Promise<TokenResponse>);
}
