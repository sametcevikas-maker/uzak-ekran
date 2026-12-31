'use client';

import { useCallback, useEffect, useState } from 'react';
import { AlertTriangle, Loader2, Plus, Users } from 'lucide-react';
import { AccessFields } from '@/components/AccessFields';
import { AccountEditor, CompanyField, NO_ACCESS } from '@/components/AccountEditor';
import { INPUT, PLAIN } from '@/components/chat/parts';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { useCompanies } from '@/hooks/useCompanies';
import {
  addAccount,
  deleteAccount,
  fetchAccounts,
  givenName,
  loadCompanies,
  MAIN_COMPANY,
  ROLES,
  turnTwoFactorOff,
  updateAccount,
  type Account,
  type AccountChange,
  type Accounts,
} from '@/lib/accounts';
import { refreshSession } from '@/lib/auth';
import { isOperator, useAppStore } from '@/store';

/** What a member sees, in a few words. */
function computersOf(u: Account): string {
  if (u.role !== 'member') return '';
  if (u.allComputers) return 'bütün bilgisayarlar';
  return u.computers.length > 0 ? `${u.computers.length} bilgisayar` : 'bilgisayar verilmedi';
}

/** Who may sign in to the panel. Kept on the server, unlike the other settings. */
export function AccountsSection() {
  const [accounts, setAccounts] = useState<Accounts | null>(null);
  const [error, setError] = useState('');
  const [done, setDone] = useState('');
  const [busy, setBusy] = useState(false);
  const [email, setEmail] = useState('');
  const [name, setName] = useState('');
  const [access, setNewAccess] = useState(NO_ACCESS);
  // ID of the account that is being changed.
  const [editing, setEditing] = useState('');
  const [password, setPassword] = useState('');
  const [repeat, setRepeat] = useState('');
  const me = useAppStore((s) => s.auth.user);
  const operator = useAppStore(isOperator);
  const { labelOf } = useCompanies();
  const [chosenCompany, setCompany] = useState('');
  const company = chosenCompany || (me?.company ?? MAIN_COMPANY);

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
    await Promise.all([load(), loadCompanies()]);
    setBusy(false);
    return ok;
  }

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    const address = email.trim().toLowerCase();
    setDone('');
    if (password.length < 8) return setError('Şifre en az 8 karakter olmalı.');
    if (password !== repeat) return setError('İki şifre aynı değil.');
    if (await act(() => addAccount({ email: address, password, name: name.trim(), company, access }), `${address} eklendi. Bu e-posta ve şifreyle giriş yapabilirsiniz.`)) {
      setEmail('');
      setName('');
      setPassword('');
      setRepeat('');
      setNewAccess(NO_ACCESS);
    }
  }

  const save = async (u: Account, change: AccountChange) => {
    if (!(await act(() => updateAccount(u.id, change), `${u.email}: değişiklikler kaydedildi.`))) return;
    setEditing('');
    if (u.id === me?.id) void refreshSession(); // the panel shows one's own name too
  };

  /** Nobody changes an account from the server's settings, nor that of somebody above them. */
  const mayChange = (u: Account) => !!accounts?.canManage && !u.builtin && (u.id === me?.id || operator || u.role !== 'admin');

  return (
    <section className="bg-card border border-border rounded-xl p-6 space-y-6">
      <div className="space-y-1">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Users className="w-5 h-5" />
          Giriş hesapları
        </h3>
        <p className="text-sm text-muted-foreground">
          Panele bu e-postalarla girilir. Bir kullanıcı yalnız ona verilen bilgisayarları görür; verdiğiniz izni değiştirince hemen
          geçerli olur.
        </p>
      </div>

      {!accounts && !error && <Loader2 className="w-5 h-5 animate-spin" aria-label="Yükleniyor" />}

      {accounts && (
        <ul className="divide-y divide-border">
          {accounts.users.map((u) => (
            <li key={u.id} className="space-y-4 py-3">
              <div className="flex flex-wrap items-center justify-between gap-3">
                <div className="min-w-0">
                  <p className="font-medium break-all">{u.email}</p>
                  <p className="text-sm text-muted-foreground break-words">
                    {[givenName(u), labelOf(u.company), ROLES[u.role].label, computersOf(u), u.phone, u.unverified && 'e-postası doğrulanmadı', u.twoFactor && 'iki adımlı giriş açık', u.builtin && 'sunucu ayarında tanımlı']
                      .filter(Boolean)
                      .join(' · ')}
                  </p>
                </div>
                {mayChange(u) && editing !== u.id && (
                  <div className="flex flex-wrap gap-2">
                    <button
                      type="button"
                      onClick={() => setEditing(u.id)}
                      disabled={busy}
                      aria-label={`${u.email}: düzenle`}
                      className={PLAIN}
                    >
                      Düzenle
                    </button>
                    {u.id !== me?.id && u.twoFactor && (
                      <ConfirmButton
                        label="İki adımlı girişi kapat"
                        confirmLabel="Evet, kapat"
                        name={u.email}
                        disabled={busy}
                        onConfirm={() => void act(() => turnTwoFactorOff(u.id), `${u.email} artık yalnız şifresiyle girebilir.`)}
                      />
                    )}
                    {u.id !== me?.id && (
                      <ConfirmButton
                        label="Sil"
                        confirmLabel="Evet, sil"
                        name={u.email}
                        disabled={busy}
                        onConfirm={() => void act(() => deleteAccount(u.id), `${u.email} silindi.`)}
                      />
                    )}
                  </div>
                )}
              </div>
              {editing === u.id && (
                <AccountEditor account={u} own={u.id === me?.id} busy={busy} onSave={(change) => void save(u, change)} onCancel={() => setEditing('')} />
              )}
            </li>
          ))}
        </ul>
      )}

      {accounts && !accounts.canManage && (
        <p className="text-sm text-muted-foreground">Hesapları yalnız yönetici ekleyip değiştirebilir.</p>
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
          <CompanyField
            value={company}
            onChange={(id) => {
              setCompany(id);
              setNewAccess(NO_ACCESS); // another company has other computers
            }}
          />
          <AccessFields company={company} value={access} onChange={setNewAccess} />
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
