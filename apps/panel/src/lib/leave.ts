import { request } from '@/lib/accounts';
import { FormError, getValidAccessToken, submitForm } from '@/lib/auth';

// Deleting one's own account (ADR-017).

export interface LeaveState {
  deletable: boolean;
  /** Why not, as the control plane says it; '' when it is. */
  reason: string;
  /** The only account of its company: the company's computers go with it. */
  last: boolean;
  /** How many computers go; only with last. */
  computers: number;
}

export async function leaveState(): Promise<LeaveState> {
  const body = (await request('/auth/account')) as { deletable?: boolean; reason?: string; last?: boolean; computers?: number } | null;
  return { deletable: !!body?.deletable, reason: body?.reason ?? '', last: !!body?.last, computers: body?.computers ?? 0 };
}

const MESSAGES: Record<string, string> = {
  wrong_password: 'Şifreniz yanlış.',
  too_many_tries: 'Şifre çok kez yanlış girildi. Lütfen 15 dakika sonra tekrar deneyin.',
  code_required: 'İki adımlı giriş açık: telefonunuzdaki uygulamadaki kodu da yazın.',
  bad_code: 'Kod yanlış ya da süresi geçmiş. Her kod bir kez kullanılır; uygulamada yeni kod çıkınca onu yazın.',
  too_many_codes: 'Son 24 saatte çok fazla yanlış kod yazıldı. Yarın tekrar deneyin.',
  last_admin: 'Firmada başka yönetici yok. Önce başka birini firma yöneticisi yapın ya da öbür hesapları silin.',
  not_member: 'Bu hesabı sunucunun yöneticisi yönetir; silmesini ondan isteyin.',
  builtin_account: 'Bu hesap sunucunun ayar dosyasında tanımlı; buradan silinemez.',
  storage_required: 'Sunucuda kalıcı depolama kapalı; hesap silinemiyor.',
  storage: 'Sunucu veritabanına yazamadı; hesap silinmedi.',
};

/** Deletes the account that is signed in. code is the second step's, '' without one. */
export async function deleteOwnAccount(password: string, code: string): Promise<void> {
  const token = await getValidAccessToken();
  if (!token) throw new FormError('Oturum kapalı.', '');
  await submitForm('/auth/account/delete', { password, code }, MESSAGES, 'Hesap silinemedi. Lütfen tekrar deneyin.', { token });
}

// The page loads anew after a deletion; the sign-in screen still says what happened.
const NOTE = 'uzek-account-deleted';
let note: boolean | undefined;

export const noteDeletion = () => sessionStorage.setItem(NOTE, '1');

/** Whether this tab's account was just deleted. The same answer until the page loads again. */
export function justDeleted(): boolean {
  if (note === undefined) {
    note = sessionStorage.getItem(NOTE) === '1';
    sessionStorage.removeItem(NOTE);
  }
  return note;
}
