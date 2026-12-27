'use client';

import { useState } from 'react';
import { KeyRound } from 'lucide-react';
import { Field, Problem, Submit } from '@/components/AuthFields';
import { FormError } from '@/lib/auth';
import { changePassword, passwordProblem } from '@/lib/password';
import { useAppStore } from '@/store';

const EMPTY = { current: '', password: '', repeat: '' };

/** Changing the password of the account that is signed in. */
export function OwnPassword() {
  const builtin = useAppStore((s) => s.auth.user?.builtin);
  const [open, setOpen] = useState(false);
  const [form, setForm] = useState(EMPTY);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  if (builtin) {
    return <p className="text-sm text-muted-foreground">Bu hesabın şifresi yalnız sunucunun ayar dosyasında değiştirilir.</p>;
  }

  const close = () => {
    setOpen(false);
    setForm(EMPTY);
    setError('');
  };

  if (!open) {
    return (
      <button type="button" onClick={() => setOpen(true)} className="flex items-center gap-2 rounded-lg border border-border px-4 py-2 text-sm hover:bg-accent">
        <KeyRound className="h-4 w-4" />
        Şifreyi değiştir
      </button>
    );
  }

  const set = (field: keyof typeof EMPTY) => (e: React.ChangeEvent<HTMLInputElement>) => setForm({ ...form, [field]: e.target.value });

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    const problem = passwordProblem(form.password, form.repeat);
    if (problem) return setError(problem);
    setBusy(true);
    setError('');
    try {
      await changePassword(form.current, form.password);
      close();
      useAppStore.getState().addNotification({ type: 'success', title: 'Şifre değişti', message: 'Diğer cihazlardaki oturumlar kapatıldı.' });
    } catch (err) {
      setError(err instanceof FormError ? err.message : 'Şifre değiştirilemedi. Lütfen tekrar deneyin.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <form onSubmit={submit} className="max-w-sm space-y-4" aria-label="Şifreyi değiştir">
      <Problem text={error} />
      <Field label="Şu anki şifre" type="password" value={form.current} onChange={set('current')} autoComplete="current-password" autoFocus />
      <Field label="Yeni şifre" type="password" value={form.password} onChange={set('password')} hint="En az 8 karakter" autoComplete="new-password" />
      <Field label="Yeni şifre (tekrar)" type="password" value={form.repeat} onChange={set('repeat')} autoComplete="new-password" />
      <p className="text-sm text-muted-foreground">Hesabınız diğer cihazlarda açıksa oralarda çıkış yapılır ve süren bağlantılar kesilir.</p>
      <div className="flex gap-2">
        <Submit busy={busy}>Değiştir</Submit>
        <button type="button" onClick={close} className="shrink-0 rounded-lg border border-border px-4 py-2 text-sm hover:bg-accent">
          Vazgeç
        </button>
      </div>
    </form>
  );
}
