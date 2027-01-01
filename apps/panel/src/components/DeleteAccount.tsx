'use client';

import { useEffect, useState } from 'react';
import { Trash2 } from 'lucide-react';
import { Field, Problem, SecondStepField, Submit } from '@/components/AuthFields';
import { FormError } from '@/lib/auth';
import { deleteOwnAccount, leaveState, noteDeletion, type LeaveState } from '@/lib/leave';
import { leavePush } from '@/lib/push';
import { useAppStore } from '@/store';

const CANCEL = 'shrink-0 rounded-lg border border-border px-4 py-2 text-sm hover:bg-accent';

const Part = ({ children }: { children: React.ReactNode }) => <div className="border-t border-border pt-6">{children}</div>;

/** What goes with the account, and what stays. */
function Consequences({ last, computers }: LeaveState) {
  return (
    <ul className="list-disc space-y-1 pl-5 text-sm text-muted-foreground">
      {last ? (
        <>
          {computers > 0 && <li>{computers} bilgisayarınız da silinir. Yeniden eklemek için yeni bir kayıt anahtarı gerekir.</li>}
          <li>Toplantı kayıtlarınız ve ID ile verdiğiniz izinler silinir.</li>
        </>
      ) : (
        <li>Firmanın bilgisayarları, toplantı kayıtları ve öbür hesapları kalır.</li>
      )}
      <li>Sohbet ve toplantılarınızdan, karşı tarafta kimsede hesabı kalmayanlar silinir; başkalarında olanlar onlarda durur.</li>
    </ul>
  );
}

/** Deleting the account that is signed in (ADR-017), for whoever signed up. */
export function DeleteAccount() {
  const twoFactor = useAppStore((s) => !!s.auth.user?.twoFactorEnabled);
  const [state, setState] = useState<LeaveState | null>(null);
  const [open, setOpen] = useState(false);
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  // Also set when the server asks for a code this panel did not know of.
  const [codeAsked, setCodeAsked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  // A control plane without this, or one out of reach, offers nothing.
  const load = () => leaveState().then(setState, () => {});

  useEffect(() => {
    void load();
  }, []);

  // The accounts of a company that the server's admin made are theirs to delete.
  if (!state || (!state.deletable && state.reason !== 'last_admin')) return null;

  const close = () => {
    setOpen(false);
    setPassword('');
    setCode('');
    setError('');
  };

  if (!open) {
    return (
      <Part>
        <button
          type="button"
          onClick={() => {
            // The company's accounts may have changed on this very page.
            void load();
            setOpen(true);
          }}
          className="flex items-center gap-2 rounded-lg border border-red-200 px-4 py-2 text-sm text-red-700 hover:bg-red-50 dark:border-red-800 dark:text-red-300 dark:hover:bg-red-950/40"
        >
          <Trash2 className="h-4 w-4" />
          Hesabımı sil
        </button>
      </Part>
    );
  }

  if (!state.deletable) {
    return (
      <Part>
        <div className="max-w-sm space-y-3">
          <p className="text-sm">
            Firmada başka yönetici yok. Hesabınızı silmek için önce başka birini firma yöneticisi yapın ya da öbür hesapları silin.
          </p>
          <button type="button" onClick={close} className={CANCEL}>
            Kapat
          </button>
        </div>
      </Part>
    );
  }

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError('');
    try {
      await deleteOwnAccount(password, code);
    } catch (err) {
      const refused = err instanceof FormError ? err.code : '';
      if (refused === 'code_required') setCodeAsked(true);
      if (refused === 'last_admin') void load();
      setError(err instanceof FormError ? err.message : 'Hesap silinemedi. Lütfen tekrar deneyin.');
      setBusy(false);
      return;
    }
    noteDeletion();
    await leavePush();
    const store = useAppStore.getState();
    store.setMeetingId(null);
    store.logout();
    window.location.reload();
  };

  return (
    <Part>
      <form onSubmit={submit} className="max-w-sm space-y-4" aria-label="Hesabımı sil">
        <p className="text-sm font-medium">Hesabınız kalıcı olarak silinir; bu geri alınamaz.</p>
        <Consequences {...state} />
        <Problem text={error} />
        <Field label="Şifreniz" type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" autoFocus />
        {(twoFactor || codeAsked) && <SecondStepField value={code} onChange={setCode} focus={false} />}
        <div className="flex gap-2">
          <Submit busy={busy}>Hesabımı kalıcı olarak sil</Submit>
          <button type="button" onClick={close} className={CANCEL}>
            Vazgeç
          </button>
        </div>
      </form>
    </Part>
  );
}
