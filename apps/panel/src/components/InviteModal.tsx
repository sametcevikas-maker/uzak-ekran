'use client';

import { useEffect, useState } from 'react';
import { AlertTriangle, Check, Copy, KeyRound, Loader2, X } from 'lucide-react';
import { AgentDownload } from '@/components/AgentDownload';
import {
  accountInstallCommand,
  copyText,
  createEnrollmentKey,
  ENROLLMENT_CHANGED,
  installCommand,
  registerCommand,
} from '@/lib/enrollment';
import { useCompanies } from '@/hooks/useCompanies';
import { MAIN_COMPANY } from '@/lib/accounts';
import { useAppStore } from '@/store';

const LIFETIMES = [
  { seconds: 3600, label: '1 saat' },
  { seconds: 24 * 3600, label: '24 saat' },
  { seconds: 7 * 24 * 3600, label: '7 gün' },
];

// The address this browser uses for the control plane is the one a new
// computer on the same network can use too.
const CONTROL_PLANE_URL = (process.env.NEXT_PUBLIC_SOCKET_URL || 'http://localhost:8080').replace(/\/+$/, '');

function CopyBox({ label, text }: { label: string; text: string }) {
  const [state, setState] = useState<'idle' | 'copied' | 'failed'>('idle');
  const copy = async () => {
    setState((await copyText(text)) ? 'copied' : 'failed');
    setTimeout(() => setState('idle'), 2000);
  };
  return (
    <div className="space-y-1">
      <div className="flex items-center justify-between gap-2">
        <span className="text-sm font-medium">{label}</span>
        <button
          type="button"
          onClick={copy}
          aria-label={`${label}: kopyala`}
          className="inline-flex items-center gap-1 rounded-md border border-border px-2 py-1 text-xs hover:bg-accent"
        >
          {state === 'copied' ? <Check className="w-3.5 h-3.5" /> : <Copy className="w-3.5 h-3.5" />}
          {state === 'copied' ? 'Kopyalandı' : state === 'failed' ? 'Elle seçip kopyalayın' : 'Kopyala'}
        </button>
      </div>
      <div className="select-all break-all rounded-lg border border-input bg-background px-3 py-2 font-mono text-sm">{text}</div>
    </div>
  );
}

/**
 * "Add a computer": creates a one-time enrollment key and shows, once, what to
 * run on the new computer. Opened with the open-invite-modal window event.
 */
export function InviteModal() {
  const [open, setOpen] = useState(false);
  const [label, setLabel] = useState('');
  const [lifetime, setLifetime] = useState(LIFETIMES[1].seconds);
  const [created, setCreated] = useState<{ key: string; expiresAt: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const { companies } = useCompanies();
  const own = useAppStore((s) => s.auth.user?.company) ?? MAIN_COMPANY;
  const email = useAppStore((s) => s.auth.user?.email);
  const [chosenCompany, setCompany] = useState('');
  const company = companies.find((c) => c.id === (chosenCompany || own));

  useEffect(() => {
    const handleOpen = () => {
      setOpen(true);
      setLabel('');
      setCompany('');
      setLifetime(LIFETIMES[1].seconds);
      setCreated(null);
      setError(null);
    };
    window.addEventListener('open-invite-modal', handleOpen);
    return () => window.removeEventListener('open-invite-modal', handleOpen);
  }, []);

  const close = () => {
    setOpen(false);
    setCreated(null); // the key must not stay in memory behind a closed dialog
  };

  const create = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const { key, info } = await createEnrollmentKey(label.trim(), lifetime, company?.id);
      setCreated({ key, expiresAt: info.expiresAt });
      window.dispatchEvent(new Event(ENROLLMENT_CHANGED));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Anahtar oluşturulamadı.');
    } finally {
      setBusy(false);
    }
  };

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4">
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby="invite-title"
        className="max-h-full w-full max-w-lg overflow-y-auto rounded-xl border border-border bg-card p-6 shadow-2xl"
      >
        <div className="mb-4 flex items-center justify-between">
          <h2 id="invite-title" className="flex items-center gap-2 text-xl font-semibold">
            <KeyRound className="w-5 h-5" /> Yeni Bilgisayar Ekle
          </h2>
          <button type="button" onClick={close} aria-label="Kapat" className="rounded-lg p-2 hover:bg-accent">
            <X className="w-5 h-5" />
          </button>
        </div>

        <div className="mb-4">
          <AgentDownload />
        </div>

        {!created ? (
          <form onSubmit={create} className="space-y-4">
            <p className="text-sm text-muted-foreground">
              Tek bir bilgisayarı kaydeden bir anahtar oluşturur. Kullanılınca ya da süresi dolunca geçersiz olur.
            </p>
            <div>
              <label htmlFor="invite-label" className="mb-1 block text-sm font-medium">
                Hangi bilgisayar için? (isteğe bağlı)
              </label>
              <input
                id="invite-label"
                value={label}
                onChange={(e) => setLabel(e.target.value)}
                maxLength={100}
                placeholder="örn. ofis dizüstü"
                className="w-full rounded-lg border border-input bg-background px-3 py-2 focus:outline-none focus:ring-2 focus:ring-ring"
              />
            </div>
            {companies.length > 1 && (
              <div>
                <label htmlFor="invite-company" className="mb-1 block text-sm font-medium">
                  Hangi firmanın?
                </label>
                <select
                  id="invite-company"
                  value={company?.id}
                  onChange={(e) => setCompany(e.target.value)}
                  className="w-full rounded-lg border border-input bg-background px-3 py-2 focus:outline-none focus:ring-2 focus:ring-ring"
                >
                  {companies.map((c) => (
                    <option key={c.id} value={c.id}>
                      {c.name}
                    </option>
                  ))}
                </select>
              </div>
            )}
            <div>
              <label htmlFor="invite-lifetime" className="mb-1 block text-sm font-medium">
                Geçerlilik süresi
              </label>
              <select
                id="invite-lifetime"
                value={lifetime}
                onChange={(e) => setLifetime(Number(e.target.value))}
                className="w-full rounded-lg border border-input bg-background px-3 py-2 focus:outline-none focus:ring-2 focus:ring-ring"
              >
                {LIFETIMES.map((l) => (
                  <option key={l.seconds} value={l.seconds}>
                    {l.label}
                  </option>
                ))}
              </select>
            </div>
            {error && (
              <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700 dark:border-red-800 dark:bg-red-950/40 dark:text-red-300">
                {error}
              </div>
            )}
            <button
              type="submit"
              disabled={busy}
              className="flex w-full items-center justify-center gap-2 rounded-lg bg-primary px-4 py-2.5 font-medium text-primary-foreground hover:bg-primary/90 disabled:opacity-50"
            >
              {busy && <Loader2 className="w-4 h-4 animate-spin" />}
              Anahtar oluştur
            </button>
            {email && (
              <div className="space-y-2 border-t border-border pt-4">
                <p className="text-sm text-muted-foreground">
                  Bilgisayarın başındaysanız anahtar gerekmez: ajan paketinin klasöründe bu komutu çalıştırın, panel
                  şifrenizi orada sorar ve bilgisayarı {companies.length > 1 ? 'kendi firmanıza' : 'hesabınıza'} ekler.
                </p>
                <CopyBox label="Hesabınızla kurulum" text={accountInstallCommand(CONTROL_PLANE_URL, email)} />
              </div>
            )}
          </form>
        ) : (
          <div className="space-y-5">
            <CopyBox label={companies.length > 1 && company ? `Kayıt anahtarı (${company.name})` : 'Kayıt anahtarı'} text={created.key} />
            <div className="flex items-start gap-2 rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900 dark:border-amber-700 dark:bg-amber-950/40 dark:text-amber-200">
              <AlertTriangle className="mt-0.5 h-4 w-4 flex-shrink-0" />
              <p>
                Anahtar yalnız şimdi görünür; bu pencere kapanınca bir daha gösterilemez.{' '}
                {new Date(created.expiresAt).toLocaleString('tr-TR', { dateStyle: 'short', timeStyle: 'short' })} tarihine
                kadar, tek bir bilgisayar için geçerli.
              </p>
            </div>
            <CopyBox
              label="Yeni kurulum: ajan paketinin klasöründe, PowerShell'de"
              text={installCommand(CONTROL_PLANE_URL, created.key)}
            />
            <CopyBox label="Ajan zaten kuruluysa: yönetici PowerShell'de" text={registerCommand(created.key)} />
            <button
              type="button"
              onClick={close}
              className="w-full rounded-lg border border-border px-4 py-2.5 hover:bg-accent"
            >
              Anahtarı aldım, kapat
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
