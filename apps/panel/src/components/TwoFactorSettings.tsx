'use client';

import { useCallback, useEffect, useState } from 'react';
import { Check, Copy, ShieldCheck } from 'lucide-react';
import { QRCodeSVG } from 'qrcode.react';
import { CodeField, Field, Problem, SecondStepField, Submit } from '@/components/AuthFields';
import { copyText } from '@/lib/enrollment';
import {
  disableTwoFactor,
  enableTwoFactor,
  newRecoveryCodes,
  setUpTwoFactor,
  twoFactorState,
  type TwoFactorSetup,
  type TwoFactorState,
} from '@/lib/twoFactor';

const PLAIN = 'rounded-lg border border-border px-4 py-2 text-sm hover:bg-accent disabled:opacity-50';

/** What is on the screen besides the state. */
type Step = { on: 'password' } | { on: 'scan'; setup: TwoFactorSetup } | { on: 'codes'; codes: string[] } | { on: 'renew' } | { on: 'disable' };

/** Two-step sign-in of the account that is signed in. */
export function TwoFactorSettings() {
  const [state, setState] = useState<TwoFactorState | null>(null);
  const [step, setStep] = useState<Step | null>(null);
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const load = useCallback(async () => {
    try {
      setState(await twoFactorState());
    } catch {
      // An older control plane has none; anything else shows when it is tried.
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  if (!state?.available) return null;

  const go = (next: Step | null) => {
    setStep(next);
    setPassword('');
    setCode('');
    setError('');
  };

  const act = (action: () => Promise<Step | null>) => async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError('');
    try {
      const next = await action();
      await load();
      go(next);
    } catch (err) {
      setError((err as Error).message);
      setCode('');
    } finally {
      setBusy(false);
    }
  };

  const cancel = (
    <button type="button" onClick={() => go(null)} className={`shrink-0 ${PLAIN}`}>
      Vazgeç
    </button>
  );
  const passwordField = (
    <Field label="Şifreniz" type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" autoFocus />
  );

  return (
    <div className="space-y-4 border-t border-border pt-6">
      <div className="space-y-1">
        <h4 className="flex flex-wrap items-center gap-2 font-medium">
          <ShieldCheck className="h-4 w-4" />
          İki adımlı giriş
          <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${state.enabled ? 'bg-green-100 text-green-800 dark:bg-green-900/40 dark:text-green-300' : 'bg-muted text-muted-foreground'}`}>
            {state.enabled ? 'Açık' : 'Kapalı'}
          </span>
        </h4>
        <p className="text-sm text-muted-foreground">
          {state.enabled
            ? `Girerken şifrenizden sonra telefonunuzdaki uygulamanın kodu da sorulur. ${state.recoveryLeft} kurtarma kodunuz kaldı.`
            : 'Açarsanız girerken şifrenizden sonra telefonunuzdaki bir uygulamanın kodu da sorulur: şifrenizi öğrenen biri hesabınıza giremez.'}
        </p>
        {state.enabled && state.recoveryLeft <= 2 && (
          <p className="text-sm text-amber-700 dark:text-amber-300">Kurtarma kodlarınız bitmek üzere; yenilerini alın.</p>
        )}
      </div>

      {!step && !state.enabled && (
        <button type="button" onClick={() => go({ on: 'password' })} className={PLAIN}>
          İki adımlı girişi aç
        </button>
      )}
      {!step && state.enabled && (
        <div className="flex flex-wrap gap-2">
          <button type="button" onClick={() => go({ on: 'renew' })} className={PLAIN}>
            Yeni kurtarma kodları
          </button>
          <button type="button" onClick={() => go({ on: 'disable' })} className={PLAIN}>
            Kapat
          </button>
        </div>
      )}

      {step?.on === 'password' && (
        <form onSubmit={act(async () => ({ on: 'scan', setup: await setUpTwoFactor(password) }))} className="max-w-sm space-y-4" aria-label="İki adımlı girişi aç">
          <p className="text-sm text-muted-foreground">
            Telefonunuzda bir kod uygulaması olmalı: iPhone&apos;daki Parolalar uygulaması, Google Authenticator ya da Microsoft Authenticator olur.
          </p>
          <Problem text={error} />
          {passwordField}
          <div className="flex gap-2">
            <Submit busy={busy}>Devam</Submit>
            {cancel}
          </div>
        </form>
      )}

      {step?.on === 'scan' && (
        <form onSubmit={act(async () => ({ on: 'codes', codes: await enableTwoFactor(code) }))} className="max-w-sm space-y-4" aria-label="Uygulamayı bağla">
          <p className="text-sm">1. Karekodu telefonunuzdaki uygulamayla okutun.</p>
          <div className="w-fit rounded-lg bg-white p-3">
            <QRCodeSVG value={step.setup.uri} size={184} title="İki adımlı giriş karekodu" />
          </div>
          <div className="space-y-2 text-sm text-muted-foreground">
            <p>
              Uygulama bu cihazdaysa{' '}
              <a href={step.setup.uri} className="text-primary hover:underline">
                buradan açın
              </a>{' '}
              ya da anahtarı elle ekleyin:
            </p>
            <div className="flex flex-wrap items-center gap-2">
              <code className="min-w-0 break-all rounded bg-muted px-2 py-1 text-xs text-foreground">{step.setup.secret.match(/.{1,4}/g)?.join(' ')}</code>
              <CopyButton text={step.setup.secret} label="Anahtarı kopyala" />
            </div>
          </div>
          <p className="text-sm">2. Uygulamanın gösterdiği 6 haneli kodu yazın.</p>
          <Problem text={error} />
          <CodeField label="Uygulamadaki kod" value={code} onChange={setCode} focus={false} />
          <p className="text-xs text-muted-foreground">Kod hep yanlış çıkıyorsa telefonun saatini otomatiğe alın.</p>
          <div className="flex gap-2">
            <Submit busy={busy} disabled={code.length !== 6}>
              Aç
            </Submit>
            {cancel}
          </div>
        </form>
      )}

      {step?.on === 'codes' && (
        <div className="max-w-sm space-y-4" role="group" aria-label="Kurtarma kodları">
          <p className="text-sm">
            <strong>Bu kodları şimdi saklayın; bir daha gösterilmez.</strong> Telefonunuz yanınızda değilse ya da kaybolursa onun kodu yerine bunlardan
            biriyle girersiniz. Her biri bir kez kullanılır.
          </p>
          <p className="text-sm text-muted-foreground">Açık oturumlar kapanmadı. Şifrenizi başkası biliyor olabilirse şifrenizi de değiştirin.</p>
          <ul className="grid grid-cols-2 gap-x-6 gap-y-1 rounded-lg bg-muted p-4 font-mono text-sm">
            {step.codes.map((c) => (
              <li key={c}>{c}</li>
            ))}
          </ul>
          <div className="flex flex-wrap gap-2">
            <CopyButton text={step.codes.join('\n')} label="Kodları kopyala" />
            <button type="button" onClick={() => go(null)} className={PLAIN}>
              Sakladım
            </button>
          </div>
        </div>
      )}

      {(step?.on === 'renew' || step?.on === 'disable') && (
        <form
          onSubmit={act(async () => {
            if (step.on === 'renew') return { on: 'codes', codes: await newRecoveryCodes(password, code) };
            await disableTwoFactor(password, code);
            return null;
          })}
          className="max-w-sm space-y-4"
          aria-label={step.on === 'renew' ? 'Yeni kurtarma kodları' : 'İki adımlı girişi kapat'}
        >
          <p className="text-sm text-muted-foreground">
            {step.on === 'renew' ? 'Yeni kodları alınca eskileri geçersiz olur.' : 'Kapatınca hesabınıza yalnız şifreyle girilir.'}
          </p>
          <Problem text={error} />
          {passwordField}
          <SecondStepField value={code} onChange={setCode} focus={false} />
          <div className="flex gap-2">
            <Submit busy={busy} disabled={code.length < 6}>
              {step.on === 'renew' ? 'Yeni kodları al' : 'Kapat'}
            </Submit>
            {cancel}
          </div>
        </form>
      )}
    </div>
  );
}

function CopyButton({ text, label }: { text: string; label: string }) {
  const [state, setState] = useState<'' | 'copied' | 'failed'>('');
  return (
    <button
      type="button"
      onClick={async () => {
        setState((await copyText(text)) ? 'copied' : 'failed');
        setTimeout(() => setState(''), 3000);
      }}
      className={`inline-flex items-center gap-2 ${PLAIN}`}
    >
      {state === 'copied' ? <Check className="h-4 w-4" /> : <Copy className="h-4 w-4" />}
      {state === 'copied' ? 'Kopyalandı' : state === 'failed' ? 'Elle seçip kopyalayın' : label}
    </button>
  );
}
