'use client';

import { useCallback, useEffect, useState } from 'react';
import { AlertTriangle, Ban, KeyRound, Loader2, Monitor, Plus } from 'lucide-react';
import { AgentDownload } from '@/components/AgentDownload';
import { MoveComputerDialog } from '@/components/MoveComputerDialog';
import { useCompanies } from '@/hooks/useCompanies';
import { isOperator, useAppStore } from '@/store';
import { fetchComputers, isPhone } from '@/lib/computers';
import type { Computer } from '@/types';
import {
  deleteComputer,
  ENROLLMENT_CHANGED,
  fetchBlockedComputers,
  fetchEnrollment,
  revokeEnrollmentKey,
  unblockComputer,
  type BlockedComputer,
  type Enrollment,
  type EnrollmentKey,
  type KeyStatus,
} from '@/lib/enrollment';

const POLL_MS = 15_000;

const STATUS: Record<KeyStatus, { label: string; className: string }> = {
  active: { label: 'Bekliyor', className: 'bg-green-100 text-green-800 dark:bg-green-900/40 dark:text-green-300' },
  used: { label: 'Kullanıldı', className: 'bg-muted text-muted-foreground' },
  expired: { label: 'Süresi doldu', className: 'bg-muted text-muted-foreground' },
  revoked: { label: 'İptal edildi', className: 'bg-muted text-muted-foreground' },
};

function formatTime(iso: string | null): string {
  if (!iso) return '-';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime()) || d.getFullYear() < 2000) return '-';
  return d.toLocaleString('tr-TR', { dateStyle: 'short', timeStyle: 'short' });
}

function Notice({ children }: { children: React.ReactNode }) {
  return (
    <div className="flex items-start gap-2 rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900 dark:border-amber-700 dark:bg-amber-950/40 dark:text-amber-200">
      <AlertTriangle className="mt-0.5 h-4 w-4 flex-shrink-0" />
      <p className="min-w-0 break-words">{children}</p>
    </div>
  );
}

/** A button that asks once more before it acts. */
export function ConfirmButton({
  label,
  confirmLabel,
  name,
  disabled,
  onConfirm,
}: {
  label: string;
  confirmLabel: string;
  name: string;
  disabled: boolean;
  onConfirm: () => void;
}) {
  const [asking, setAsking] = useState(false);
  if (!asking) {
    return (
      <button
        type="button"
        onClick={() => setAsking(true)}
        disabled={disabled}
        aria-label={`${name}: ${label}`}
        className="rounded-lg border border-border px-3 py-1.5 hover:bg-accent disabled:opacity-50"
      >
        {label}
      </button>
    );
  }
  return (
    <span className="inline-flex gap-2">
      <button
        type="button"
        onClick={() => {
          setAsking(false);
          onConfirm();
        }}
        disabled={disabled}
        className="rounded-lg bg-red-600 px-3 py-1.5 text-white hover:bg-red-700 disabled:opacity-50"
      >
        {confirmLabel}
      </button>
      <button type="button" onClick={() => setAsking(false)} className="rounded-lg border border-border px-3 py-1.5 hover:bg-accent">
        Vazgeç
      </button>
    </span>
  );
}

function KeyRow({ k, company, busy, onRevoke }: { k: EnrollmentKey; company: string; busy: boolean; onRevoke: () => void }) {
  const status = STATUS[k.status];
  return (
    <li className="flex flex-wrap items-center justify-between gap-3 py-3">
      <div className="space-y-1">
        <p className="flex items-center gap-2 font-medium">
          {k.label || 'Adsız anahtar'}
          <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${status.className}`}>{status.label}</span>
        </p>
        <p className="text-sm text-muted-foreground">
          {k.status === 'used'
            ? `${k.usedBy} kullandı, ${formatTime(k.usedAt)}`
            : `${formatTime(k.createdAt)} oluşturuldu, ${formatTime(k.expiresAt)} ${k.status === 'active' ? 'tarihine kadar geçerli' : 'son geçerlilik'}`}
          {k.createdBy && ` · ${k.createdBy}`}
          {company && ` · ${company}`}
        </p>
      </div>
      {k.status === 'active' && (
        <ConfirmButton label="İptal et" confirmLabel="Evet, iptal et" name={k.label || 'Adsız anahtar'} disabled={busy} onConfirm={onRevoke} />
      )}
    </li>
  );
}

/**
 * Which computers may join: one-time enrollment keys, the registered
 * computers (delete) and the deleted ones (let back in).
 */
export function EnrollmentPanel() {
  const listed = useAppStore((s) => s.computers);
  const computers = listed.filter((c) => !c.shared);
  const setComputers = useAppStore((s) => s.setComputers);
  const [enrollment, setEnrollment] = useState<Enrollment | null>(null);
  const [blocked, setBlocked] = useState<BlockedComputer[]>([]);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const operator = useAppStore(isOperator);
  const { companies, labelOf } = useCompanies();
  const [moving, setMoving] = useState<Computer | null>(null);

  const load = useCallback(async () => {
    try {
      const [e, b] = await Promise.all([fetchEnrollment(), fetchBlockedComputers()]);
      setEnrollment(e);
      setBlocked(b);
      setLoadError(null);
    } catch (err) {
      setLoadError(err instanceof Error ? err.message : 'Kayıt bilgisi alınamadı.');
    }
  }, []);

  useEffect(() => {
    load();
    const timer = setInterval(load, POLL_MS);
    window.addEventListener(ENROLLMENT_CHANGED, load);
    return () => {
      clearInterval(timer);
      window.removeEventListener(ENROLLMENT_CHANGED, load);
    };
  }, [load]);

  const act = async (name: string, action: () => Promise<void>) => {
    setBusy(true);
    setActionError(null);
    try {
      await action();
    } catch (err) {
      setActionError(`${name}: ${err instanceof Error ? err.message : 'işlem başarısız.'}`);
    }
    await load();
    const list = await fetchComputers();
    if (list) setComputers(list);
    setBusy(false);
  };

  const active = enrollment?.keys.filter((k) => k.status === 'active') ?? [];
  const past = enrollment?.keys.filter((k) => k.status !== 'active') ?? [];
  const keyRow = (k: EnrollmentKey) => (
    <KeyRow key={k.id} k={k} company={labelOf(k.company)} busy={busy} onRevoke={() => act(k.label || 'Adsız anahtar', () => revokeEnrollmentKey(k.id))} />
  );

  return (
    <div className="mx-auto max-w-4xl space-y-6">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="mb-2 text-2xl font-bold">Cihaz Kaydı</h2>
          <p className="text-muted-foreground">Hangi bilgisayarların bu sunucuya kaydolabileceği.</p>
        </div>
        <button
          type="button"
          onClick={() => window.dispatchEvent(new CustomEvent('open-invite-modal'))}
          disabled={!enrollment?.available}
          className="inline-flex items-center gap-2 rounded-lg bg-primary px-4 py-2 font-medium text-primary-foreground hover:bg-primary/90 disabled:opacity-50"
        >
          <Plus className="w-4 h-4" /> Yeni anahtar
        </button>
      </div>

      {[loadError, actionError].map(
        (message, i) =>
          message && (
            <div key={i} role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700 dark:border-red-800 dark:bg-red-950/40 dark:text-red-300">
              {message}
            </div>
          )
      )}
      {!enrollment && !loadError && (
        <div className="flex items-center gap-2 text-muted-foreground">
          <Loader2 className="w-4 h-4 animate-spin" /> Yükleniyor...
        </div>
      )}

      {enrollment && !enrollment.available && (
        <Notice>
          Tek kullanımlık anahtar kapalı: control plane&apos;de kalıcı depolama yok. <code>storage.path</code> (ya da{' '}
          <code>UZEK_DB_PATH</code>) ayarlanınca açılır.
        </Notice>
      )}
      {operator && enrollment?.mode === 'open' && (
        <Notice>Açık kayıt kipi: sunucuya ulaşan herkes anahtarsız bilgisayar kaydedebilir. Yalnız geliştirme içindir.</Notice>
      )}
      {operator && enrollment?.mode === 'key' && enrollment.available && (
        <Notice>
          Ortak anahtar da açık: sunucunun <code>.env</code> dosyasındaki <code>UZEK_ENROLLMENT_KEY</code>&apos;i bilen herkes yeni
          bilgisayar kaydedebilir, ana firmaya. Başka bir firmaya vermeyin. Bütün bilgisayarlarınız aşağıda görünüyorsa o satırı boşaltıp{' '}
          <code>docker compose up -d control-plane</code> çalıştırarak kapatabilirsiniz; kayıtlı bilgisayarlar çalışmaya devam
          eder.
        </Notice>
      )}

      <AgentDownload />

      {enrollment && (
        <section className="rounded-xl border border-border bg-card p-6" aria-labelledby="enrollment-keys">
          <h3 id="enrollment-keys" className="mb-2 flex items-center gap-2 text-lg font-semibold">
            <KeyRound className="w-5 h-5" /> Tek kullanımlık anahtarlar
          </h3>
          {active.length === 0 ? (
            <p className="text-sm text-muted-foreground">Bekleyen anahtar yok.</p>
          ) : (
            <ul className="divide-y divide-border">{active.map(keyRow)}</ul>
          )}
          {past.length > 0 && (
            <details className="mt-3">
              <summary className="cursor-pointer text-sm text-muted-foreground">Geçmiş ({past.length})</summary>
              <ul className="divide-y divide-border">{past.map(keyRow)}</ul>
            </details>
          )}
        </section>
      )}

      <section className="rounded-xl border border-border bg-card p-6" aria-labelledby="enrollment-computers">
        <h3 id="enrollment-computers" className="mb-2 flex items-center gap-2 text-lg font-semibold">
          <Monitor className="w-5 h-5" /> Kayıtlı cihazlar ({computers.length})
        </h3>
        <ul className="divide-y divide-border">
          {computers.map((c) => (
            <li key={c.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
              <div>
                <p className="font-medium">{c.name}</p>
                <p className="text-sm text-muted-foreground">
                  {[labelOf(c.company), c.hostname !== c.name && c.hostname, isPhone(c) ? 'telefon' : c.online ? 'çevrimiçi' : `son görülme ${formatTime(c.lastSeen)}`]
                    .filter(Boolean)
                    .join(' · ')}
                </p>
              </div>
              <div className="flex flex-wrap gap-2">
                {operator && companies.length > 1 && (
                  <button
                    type="button"
                    onClick={() => setMoving(c)}
                    disabled={busy}
                    aria-label={`${c.name}: firmaya taşı`}
                    className="rounded-lg border border-border px-3 py-1.5 hover:bg-accent disabled:opacity-50"
                  >
                    Firmaya taşı
                  </button>
                )}
                <ConfirmButton
                  label="Sil"
                  confirmLabel="Evet, sil ve engelle"
                  name={c.name}
                  disabled={busy}
                  onConfirm={() => act(c.name, () => deleteComputer(c.id))}
                />
              </div>
            </li>
          ))}
        </ul>
        <p className="mt-3 text-xs text-muted-foreground">
          Silinen bilgisayarın bağlantısı hemen kesilir ve engeli kaldırılana ya da ona yeni bir tek kullanımlık anahtar
          verilene kadar yeniden kaydolamaz.
        </p>
      </section>

      {blocked.length > 0 && (
        <section className="rounded-xl border border-border bg-card p-6" aria-labelledby="enrollment-blocked">
          <h3 id="enrollment-blocked" className="mb-2 flex items-center gap-2 text-lg font-semibold">
            <Ban className="w-5 h-5" /> Engellenen bilgisayarlar ({blocked.length})
          </h3>
          <ul className="divide-y divide-border">
            {blocked.map((b) => (
              <li key={b.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                <div>
                  <p className="font-medium">{b.nodeId}</p>
                  <p className="text-sm text-muted-foreground">
                    {[labelOf(b.company), b.hostname, `${formatTime(b.blockedAt)} silindi`, b.blockedBy].filter(Boolean).join(' · ')}
                  </p>
                </div>
                <button
                  type="button"
                  onClick={() => act(b.nodeId, () => unblockComputer(b.id))}
                  disabled={busy}
                  aria-label={`${b.nodeId}: engeli kaldır`}
                  className="rounded-lg border border-border px-3 py-1.5 hover:bg-accent disabled:opacity-50"
                >
                  Engeli kaldır
                </button>
              </li>
            ))}
          </ul>
        </section>
      )}

      {moving && <MoveComputerDialog computer={moving} onClose={() => setMoving(null)} />}
    </div>
  );
}
