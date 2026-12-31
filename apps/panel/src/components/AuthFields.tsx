'use client';

import { useState } from 'react';
import { Loader2 } from 'lucide-react';

// What the forms about an account share.

const FIELD = 'w-full px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring';
const SUBMIT = 'flex w-full items-center justify-center gap-2 py-2.5 bg-primary text-primary-foreground rounded-lg font-medium hover:bg-primary/90 transition-colors disabled:opacity-50';

export function Problem({ text }: { text: string }) {
  if (!text) return null;
  return (
    <div role="alert" className="p-3 bg-red-50 border border-red-200 text-red-700 dark:border-red-800 dark:bg-red-950/40 dark:text-red-300 rounded-lg text-sm">
      {text}
    </div>
  );
}

export function Field({ label, optional, hint, ...input }: { label: string; optional?: boolean; hint?: string } & React.InputHTMLAttributes<HTMLInputElement>) {
  return (
    <label className="block">
      <span className="block text-sm font-medium mb-1">
        {label}
        {optional && <span className="font-normal text-muted-foreground"> (isteğe bağlı)</span>}
      </span>
      <input {...input} required={!optional} className={FIELD} />
      {hint && <span className="mt-1 block text-xs text-muted-foreground">{hint}</span>}
    </label>
  );
}

export function CodeField({
  label = 'Doğrulama kodu',
  value,
  onChange,
  focus = true,
  digits = 6,
}: {
  label?: string;
  value: string;
  onChange: (code: string) => void;
  focus?: boolean;
  digits?: number;
}) {
  return (
    <Field
      label={label}
      value={value}
      onChange={(e) => onChange(e.target.value.replace(/\D/g, '').slice(0, digits))}
      inputMode="numeric"
      autoComplete="one-time-code"
      placeholder={'12345678'.slice(0, digits)}
      autoFocus={focus}
    />
  );
}

export function Submit({ busy, disabled, children }: { busy: boolean; disabled?: boolean; children: React.ReactNode }) {
  return (
    <button type="submit" disabled={busy || disabled} className={SUBMIT}>
      {busy && <Loader2 className="w-4 h-4 animate-spin" />}
      {children}
    </button>
  );
}

/** The second step: the code of the phone's app or, without the phone, a recovery code. */
export function SecondStepField({ value, onChange, focus }: { value: string; onChange: (code: string) => void; focus?: boolean }) {
  const [recovery, setRecovery] = useState(false);
  return (
    <div className="space-y-2">
      {recovery ? (
        <Field
          label="Kurtarma kodu"
          value={value}
          onChange={(e) => onChange(e.target.value.slice(0, 20))}
          hint="İki adımlı girişi açarken sakladığınız kodlardan biri. Her biri bir kez kullanılır."
          placeholder="abcde-fghij"
          autoComplete="off"
          autoCapitalize="none"
          spellCheck={false}
          autoFocus
        />
      ) : (
        <CodeField label="Uygulamadaki kod" value={value} onChange={onChange} focus={focus} />
      )}
      <button
        type="button"
        onClick={() => {
          setRecovery(!recovery);
          onChange('');
        }}
        className="text-sm text-primary hover:underline"
      >
        {recovery ? 'Uygulamadaki kodu yaz' : 'Telefonum yanımda değil'}
      </button>
    </div>
  );
}
