'use client';

import { useState } from 'react';
import { AlertTriangle, Loader2, MonitorUp, Share2, ShieldCheck } from 'lucide-react';
import { PLAIN, PRIMARY } from '@/components/chat/parts';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { RequestAnswer, requestText } from '@/components/sharing/IncomingRequest';
import { ComputerChoice, NumberField, NumberTag, PartyLine } from '@/components/sharing/parts';
import {
  CONNECT_BY_ID,
  DURATIONS,
  endPermission,
  formatNumber,
  give,
  isNumber,
  lookUp,
  ownComputers,
  untilText,
  withdraw,
  type Party,
  type Permission,
} from '@/lib/sharing';
import { useAppStore } from '@/store';

const SECTION = 'rounded-xl border border-border bg-card p-6 compact:p-4 space-y-4';

const computersText = (p: Permission) => (p.all ? 'Bütün bilgisayarlar' : p.computers.map((c) => c.name).join(', ') || 'Bilgisayar yok');

/** Permissions between accounts: the own ID, requests, and who may connect where. */
export function SharingPage() {
  const sharing = useAppStore((s) => s.sharing);
  const user = useAppStore((s) => s.auth.user);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  const act = async (action: Promise<unknown>) => {
    setBusy(true);
    setError('');
    try {
      await action;
    } catch (err) {
      setError((err as Error).message);
    }
    setBusy(false);
  };

  if (!sharing) return <Loader2 className="mx-auto mt-12 h-6 w-6 animate-spin" aria-label="Yükleniyor" />;
  if (!sharing.available) {
    return <p className="mx-auto max-w-3xl text-muted-foreground">Bilgisayar paylaşmak için sunucuda kalıcı depolama açık olmalı.</p>;
  }

  return (
    <div className="mx-auto max-w-3xl space-y-6">
      <div>
        <h2 className="mb-2 text-2xl font-bold">Paylaşım</h2>
        <p className="text-muted-foreground">
          Kendi bilgisayarlarınız birbirine zaten bağlanır. Başka bir hesapla bağlanmak için ID kullanılır: biri ister, öbürü izin verir.
        </p>
      </div>

      <section className={SECTION}>
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div>
            <h3 className="mb-2 font-semibold">Hesabınızın ID’si</h3>
            <NumberTag number={sharing.number} name={user?.name ?? 'Hesap'} large />
          </div>
          <button type="button" onClick={() => window.dispatchEvent(new Event(CONNECT_BY_ID))} className={PRIMARY}>
            <MonitorUp className="h-4 w-4" />
            ID ile bağlan
          </button>
        </div>
        <p className="text-sm text-muted-foreground">
          {sharing.can_give
            ? 'Bu ID’yi bilen biri sizden izin isteyebilir; siz izin vermeden hiçbir şey göremez. Tek bir bilgisayar için kartındaki ID’yi verin.'
            : 'Bir başkası bu ID’ye bilgisayarına bağlanma izni verebilir. Firmanızın bilgisayarları için izni yöneticiniz verir.'}
        </p>
      </section>

      {error && (
        <p role="alert" className="flex items-start gap-2 text-sm text-red-600 dark:text-red-400">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
          {error}
        </p>
      )}

      {sharing.incoming.length > 0 && (
        <section className={SECTION} aria-labelledby="incoming-title">
          <h3 id="incoming-title" className="text-lg font-semibold">
            İzin bekleyenler
          </h3>
          <ul className="divide-y divide-border">
            {sharing.incoming.map((r) => (
              <li key={r.id} className="space-y-3 py-4 first:pt-0 last:pb-0">
                <div>
                  <PartyLine party={r.from} />
                  <p className="mt-1 text-sm">{requestText(r)}</p>
                </div>
                <RequestAnswer request={r} />
              </li>
            ))}
          </ul>
        </section>
      )}

      {sharing.can_give && <GivePermission />}

      {sharing.can_give && (
        <section className={SECTION} aria-labelledby="given-title">
          <h3 id="given-title" className="flex items-center gap-2 text-lg font-semibold">
            <ShieldCheck className="h-5 w-5" />
            Verdiğiniz izinler
          </h3>
          {sharing.given.length === 0 ? (
            <p className="text-sm text-muted-foreground">Bilgisayarlarınıza sizden başka kimse bağlanamıyor.</p>
          ) : (
            <ul className="divide-y divide-border">
              {sharing.given.map((p) => (
                <li key={p.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                  <div className="min-w-0">
                    <PartyLine party={p.to} />
                    <p className="break-words text-sm">
                      {computersText(p)} · {untilText(p.expires_at)}
                    </p>
                  </div>
                  <ConfirmButton label="İzni kaldır" confirmLabel="Evet, kaldır" name={p.to.name} disabled={busy} onConfirm={() => void act(endPermission(p.id))} />
                </li>
              ))}
            </ul>
          )}
        </section>
      )}

      {(sharing.received.length > 0 || sharing.sent.length > 0) && (
        <section className={SECTION} aria-labelledby="received-title">
          <h3 id="received-title" className="flex items-center gap-2 text-lg font-semibold">
            <Share2 className="h-5 w-5" />
            Size verilen izinler
          </h3>
          <ul className="divide-y divide-border">
            {sharing.received.map((p) => (
              <li key={p.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                <div className="min-w-0">
                  <p className="break-words font-medium">{p.owner}</p>
                  <p className="break-words text-sm text-muted-foreground">
                    {p.computers.map((c) => c.name).join(', ') || 'Henüz bilgisayarı yok'} · {untilText(p.expires_at)}
                    {p.to.kind === 'computer' && ` · ${p.to.name} bilgisayarına verildi`}
                  </p>
                </div>
                {p.may_end && <ConfirmButton label="Vazgeç" confirmLabel="Evet, izni sil" name={p.owner} disabled={busy} onConfirm={() => void act(endPermission(p.id))} />}
              </li>
            ))}
            {sharing.sent.map((r) => (
              <li key={r.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                <div>
                  <p className="font-mono">{formatNumber(r.number)}</p>
                  <p className="text-sm text-muted-foreground">{r.refused ? 'Reddedildi' : 'İzin bekleniyor'}</p>
                </div>
                {!r.refused && (
                  <button type="button" disabled={busy} onClick={() => void act(withdraw(r.id))} aria-label={`${formatNumber(r.number)}: isteği geri al`} className={PLAIN}>
                    Geri al
                  </button>
                )}
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  );
}

/** Allows somebody to connect who has not asked, by their ID. */
function GivePermission() {
  const mine = ownComputers(useAppStore((s) => s.computers));
  const [number, setNumber] = useState('');
  const [party, setParty] = useState<Party | null>(null);
  const [all, setAll] = useState(false);
  const [chosen, setChosen] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [done, setDone] = useState('');

  const act = async (action: () => Promise<void>) => {
    setBusy(true);
    setError('');
    setDone('');
    try {
      await action();
    } catch (err) {
      setError((err as Error).message);
    }
    setBusy(false);
  };

  const find = (e: React.FormEvent) => {
    e.preventDefault();
    void act(async () => setParty(await lookUp(number)));
  };
  const allow = (hours: number) =>
    act(async () => {
      await give(number, { all, computers: all ? [] : chosen, hours });
      setDone(`${party?.name} artık bağlanabilir.`);
      setNumber('');
      setParty(null);
      setChosen([]);
      setAll(false);
    });

  return (
    <section className={SECTION} aria-labelledby="give-title">
      <div>
        <h3 id="give-title" className="text-lg font-semibold">
          ID ile izin ver
        </h3>
        <p className="text-sm text-muted-foreground">
          Karşı taraf istemeden de izin verebilirsiniz. Bir bilgisayarın ID’sine verilen izin, o bilgisayarı kullanan hesaplar içindir.
        </p>
      </div>
      <form onSubmit={find} className="flex flex-wrap items-end gap-2">
        <div className="min-w-0 flex-1 basis-56">
          <label htmlFor="give-number" className="mb-1 block text-sm font-medium">
            Karşı tarafın ID’si
          </label>
          <NumberField
            id="give-number"
            value={number}
            onChange={(value) => {
              setNumber(value);
              setParty(null);
            }}
          />
        </div>
        <button type="submit" disabled={busy || !isNumber(number)} className={PLAIN}>
          {busy && <Loader2 className="h-4 w-4 animate-spin" />}
          Kim olduğunu göster
        </button>
      </form>
      {party && (
        <div className="space-y-4 rounded-lg border border-border p-4">
          <div>
            <PartyLine party={party} />
          </div>
          <ComputerChoice
            computers={mine}
            all={all}
            chosen={chosen}
            onChange={(every, some) => {
              setAll(every);
              setChosen(some);
            }}
          />
          <div role="group" aria-label="Ne kadar süre bağlanabilsin?" className="grid grid-cols-3 gap-2">
            {DURATIONS.map((d) => (
              <button key={d.hours} type="button" disabled={busy || (!all && chosen.length === 0)} onClick={() => void allow(d.hours)} className={`${PRIMARY} !px-2`}>
                {d.label}
              </button>
            ))}
          </div>
        </div>
      )}
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <p role="status" className="text-sm text-green-700 empty:hidden dark:text-green-400">
        {done}
      </p>
    </section>
  );
}
