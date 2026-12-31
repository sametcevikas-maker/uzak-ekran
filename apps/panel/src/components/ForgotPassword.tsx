'use client';

import { useState } from 'react';
import { CodeField, Field, Problem, Submit } from '@/components/AuthFields';
import { FormError } from '@/lib/auth';
import { forgotPassword, passwordProblem, resetPassword } from '@/lib/password';

// Of the code in the mail; resetDigits in the control plane.
const DIGITS = 8;

interface ForgotPasswordProps {
  email: string;
  onEmail: (email: string) => void;
  /** The password is changed, but the account wants a code too. */
  onTicket: (ticket: string) => void;
  onBack: () => void;
}

/** Gives an account a new password with a code sent to its email, and signs in. */
export function ForgotPassword({ email, onEmail, onTicket, onBack }: ForgotPasswordProps) {
  // Set while the mailed code is awaited.
  const [pending, setPending] = useState<string | null>(null);
  const [code, setCode] = useState('');
  const [password, setPassword] = useState('');
  const [repeat, setRepeat] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const act = async (action: () => Promise<void>) => {
    setBusy(true);
    setError('');
    try {
      await action();
    } catch (err) {
      setError(err instanceof FormError ? err.message : 'Şifre değiştirilemedi. Lütfen tekrar deneyin.');
    } finally {
      setBusy(false);
    }
  };

  const send = () =>
    act(async () => {
      setCode('');
      setPending(await forgotPassword(email));
    });

  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!pending) return void send();
    const problem = passwordProblem(password, repeat);
    if (problem) return setError(problem);
    void act(async () => {
      const ticket = await resetPassword(pending, code, password);
      if (ticket) onTicket(ticket);
    });
  };

  return (
    <form onSubmit={submit} className="space-y-4">
      {pending ? (
        <>
          <p className="text-sm text-muted-foreground">
            <span className="break-all font-medium text-foreground">{email.trim()}</span> adresiyle açılmış bir hesap varsa oraya {DIGITS} haneli bir kod
            gönderdik. Gelmediyse istenmeyen posta klasörüne de bakın.
          </p>
          <Problem text={error} />
          <CodeField value={code} onChange={setCode} digits={DIGITS} />
          <Field label="Yeni şifre" type="password" value={password} onChange={(e) => setPassword(e.target.value)} hint="En az 8 karakter" autoComplete="new-password" />
          <Field label="Yeni şifre (tekrar)" type="password" value={repeat} onChange={(e) => setRepeat(e.target.value)} autoComplete="new-password" />
          <Submit busy={busy} disabled={code.length !== DIGITS}>
            Şifreyi değiştir ve gir
          </Submit>
        </>
      ) : (
        <>
          <p className="text-sm text-muted-foreground">Hesabınızın e-postasını yazın, size bir kod gönderelim.</p>
          <Problem text={error} />
          <Field label="E-posta" type="email" value={email} onChange={(e) => onEmail(e.target.value)} placeholder="ornek@domain.com" autoComplete="email" autoFocus />
          <Submit busy={busy}>Kod gönder</Submit>
        </>
      )}
      <div className="flex justify-between text-sm">
        <button type="button" onClick={onBack} className="text-muted-foreground hover:underline">
          Girişe dön
        </button>
        {pending && (
          <button type="button" disabled={busy} onClick={() => void send()} className="text-primary hover:underline disabled:opacity-50">
            Yeni kod gönder
          </button>
        )}
      </div>
    </form>
  );
}
