'use client';

import { useState } from 'react';
import { Problem, SecondStepField, Submit } from '@/components/AuthFields';
import { FormError } from '@/lib/auth';
import { signInWithCode } from '@/lib/twoFactor';

/** Asks for the code of an account with two-step sign-in, after its password. */
export function SecondStep({ ticket, onBack }: { ticket: string; onBack: () => void }) {
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError('');
    try {
      await signInWithCode(ticket, code);
    } catch (err) {
      setError(err instanceof FormError ? err.message : 'Giriş başarısız. Lütfen tekrar deneyin.');
      setCode('');
    } finally {
      setBusy(false);
    }
  };

  return (
    <form onSubmit={submit} className="space-y-4">
      <p className="text-sm text-muted-foreground">Telefonunuzdaki kod uygulamasını açın, Uzak Ekran için gösterdiği 6 haneli kodu yazın.</p>
      <Problem text={error} />
      <SecondStepField value={code} onChange={setCode} />
      <Submit busy={busy} disabled={code.length < 6}>
        Giriş Yap
      </Submit>
      <button type="button" onClick={onBack} className="mx-auto block text-sm text-muted-foreground hover:underline">
        Başa dön
      </button>
    </form>
  );
}
