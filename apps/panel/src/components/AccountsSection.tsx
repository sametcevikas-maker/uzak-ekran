'use client';

import { useCallback, useEffect, useState } from 'react';
import { AlertTriangle, Loader2, Plus, Users } from 'lucide-react';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { addAccount, deleteAccount, fetchAccounts, type Accounts } from '@/lib/accounts';

const INPUT = 'w-full rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-primary';

/** Who may sign in to the panel. Kept on the server, unlike the other settings. */
export function AccountsSection() {
  const [accounts, setAccounts] = useState<Accounts | null>(null);
  const [error, setError] = useState('');
  const [done, setDone] = useState('');
  const [busy, setBusy] = useState(false);
  const [email, setEmail] = useState('');
  const [name, setName] = useState('');
  const [meetingsOnly, setMeetingsOnly] = useState(false);
  const [password, setPassword] = useState('');
  const [repeat, setRepeat] = useState('');

  const load = useCallback(async () => {
    try {
      setAccounts(await fetchAccounts());
    } catch (err) {
      setError((err as Error).message);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  async function act(action: () => Promise<void>, message: string): Promise<boolean> {
    setBusy(true);
    setError('');
    setDone('');
    let ok = false;
    try {
      await action();
      ok = true;
      setDone(message);
    } catch (err) {
      setError((err as Error).message);
    }
    await load();
    setBusy(false);
    return ok;
  }

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    const address = email.trim().toLowerCase();
    setDone('');
    if (password.length < 8) return setError('Şifre en az 8 karakter olmalı.');
    if (password !== repeat) return setError('İki şifre aynı değil.');
    if (await act(() => addAccount({ email: address, password, name: name.trim(), meetingsOnly }), `${address} eklendi. Bu e-posta ve şifreyle giriş yapabilirsiniz.`)) {
      setEmail('');
      setName('');
      setPassword('');
      setRepeat('');
    }
  }

  return (
    <section className="bg-card border border-border rounded-xl p-6 space-y-6">
      <div className="space-y-1">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Users className="w-5 h-5" />
          Giriş hesapları
        </h3>
        <p className="text-sm text-muted-foreground">
          Panele bu e-postalarla girilir. &quot;Yalnız toplantı&quot; dışındaki her hesap bütün bilgisayarlara bağlanabilir. Sunucuda saklanır.
        </p>
      </div>

      {!accounts && !error && <Loader2 className="w-5 h-5 animate-spin" aria-label="Yükleniyor" />}

      {accounts && (
        <ul className="divide-y divide-border">
          {accounts.users.map((u) => (
            <li key={u.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
              <div className="min-w-0">
                <p className="font-medium break-all">{u.email}</p>
                <p className="text-sm text-muted-foreground break-words">
                  {[
                    u.name !== u.email && u.name,
                    u.role === 'meeting' && 'Yalnız toplantı',
                    u.builtin ? 'Sunucu ayarında tanımlı' : 'Panelden eklendi',
                  ]
                    .filter(Boolean)
                    .join(' · ')}
                </p>
              </div>
              {accounts.canManage && !u.builtin && (
                <ConfirmButton
                  label="Sil"
                  confirmLabel="Evet, sil"
                  name={u.email}
                  disabled={busy}
                  onConfirm={() => void act(() => deleteAccount(u.id), `${u.email} silindi.`)}
                />
              )}
            </li>
          ))}
        </ul>
      )}

      {accounts && !accounts.canManage && (
        <p className="text-sm text-muted-foreground">Hesapları yalnız sunucu ayarındaki yönetici hesabı ekleyip silebilir.</p>
      )}
      {accounts && accounts.canManage && !accounts.available && (
        <p className="text-sm text-muted-foreground">Hesap eklemek için sunucuda kalıcı depolama açık olmalı.</p>
      )}

      {accounts?.canManage && accounts.available && (
        <form onSubmit={submit} className="space-y-4" noValidate>
          <h4 className="font-medium">Yeni hesap</h4>
          <label className="block">
            <span className="block text-sm font-medium mb-1">Yeni e-posta</span>
            <input
              type="email"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              autoComplete="off"
              autoCapitalize="none"
              spellCheck={false}
              required
              className={INPUT}
            />
          </label>
          <label className="block">
            <span className="block text-sm font-medium mb-1">Adı (isteğe bağlı)</span>
            <input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} autoComplete="off" className={INPUT} />
          </label>
          <div className="grid gap-4 sm:grid-cols-2">
            <label className="block">
              <span className="block text-sm font-medium mb-1">Yeni şifre</span>
              <input
                type="password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                autoComplete="new-password"
                required
                className={INPUT}
              />
            </label>
            <label className="block">
              <span className="block text-sm font-medium mb-1">Yeni şifre (tekrar)</span>
              <input
                type="password"
                value={repeat}
                onChange={(e) => setRepeat(e.target.value)}
                autoComplete="new-password"
                required
                className={INPUT}
              />
            </label>
          </div>
          <label className="flex cursor-pointer items-start gap-3">
            <input type="checkbox" checked={meetingsOnly} onChange={(e) => setMeetingsOnly(e.target.checked)} className="mt-1 h-4 w-4 accent-primary" />
            <span>
              <span className="block text-sm font-medium">Yalnız toplantı</span>
              <span className="block text-sm text-muted-foreground">Toplantılara katılır; bilgisayarları görmez, onlara bağlanamaz.</span>
            </span>
          </label>
          <button
            type="submit"
            disabled={busy || !email.trim() || !password || !repeat}
            className="inline-flex items-center gap-2 rounded-lg bg-primary px-4 py-2 text-primary-foreground hover:bg-primary/90 disabled:opacity-50"
          >
            {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <Plus className="w-4 h-4" />}
            Hesap ekle
          </button>
        </form>
      )}

      {error && (
        <p role="alert" className="flex items-start gap-2 text-sm text-red-600 dark:text-red-400">
          <AlertTriangle className="mt-0.5 h-4 w-4 flex-shrink-0" />
          {error}
        </p>
      )}
      {done && <p role="status" className="text-sm text-green-700 dark:text-green-400">{done}</p>}
    </section>
  );
}
