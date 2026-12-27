'use client';

import { useState } from 'react';
import { MonitorUp } from 'lucide-react';
import { PLAIN, PRIMARY } from '@/components/chat/parts';
import { ComputerChoice, PartyLine } from '@/components/sharing/parts';
import { accept, DURATIONS, ownComputers, refuse, type IncomingRequest as Request } from '@/lib/sharing';
import { useAppStore } from '@/store';

/** The buttons that answer a request. */
export function RequestAnswer({ request, onLater }: { request: Request; onLater?: () => void }) {
  const mine = ownComputers(useAppStore((s) => s.computers));
  const [all, setAll] = useState(false);
  const [picked, setPicked] = useState<string[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // With only one computer there is nothing to choose.
  const chosen = picked ?? (mine.length === 1 ? [mine[0].id] : []);
  const computers = request.computer ? [request.computer] : chosen;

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

  return (
    <div className="space-y-3">
      {!request.computer && (
        <ComputerChoice
          computers={mine}
          all={all}
          chosen={chosen}
          onChange={(every, some) => {
            setAll(every);
            setPicked(some);
          }}
        />
      )}
      <div role="group" aria-label="Ne kadar süre bağlanabilsin?" className="grid grid-cols-3 gap-2">
        {DURATIONS.map((d) => (
          <button
            key={d.hours}
            type="button"
            disabled={busy || (!all && computers.length === 0)}
            onClick={() => void act(accept(request.id, { all, computers: all ? [] : computers, hours: d.hours }))}
            className={`${PRIMARY} !px-2`}
          >
            {d.label}
          </button>
        ))}
      </div>
      <div className="flex gap-2">
        <button type="button" disabled={busy} onClick={() => void act(refuse(request.id))} className={`${PLAIN} flex-1 text-red-600 dark:text-red-400`}>
          Reddet
        </button>
        {onLater && (
          <button type="button" onClick={onLater} className={`${PLAIN} flex-1`}>
            Sonra
          </button>
        )}
      </div>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
    </div>
  );
}

export function requestText(request: Request): string {
  return request.to.kind === 'computer' ? `${request.to.name} bilgisayarına bağlanmak istiyor.` : 'Bilgisayarlarınıza bağlanmak istiyor.';
}

/** Appears over the page when somebody asks for permission to connect. */
export function IncomingRequest() {
  const incoming = useAppStore((s) => s.sharing?.incoming);
  const onPage = useAppStore((s) => s.activeView === 'sharing' && !s.selectedComputerId && !s.meetingId);
  const [later, setLater] = useState<string[]>([]);
  const request = incoming?.find((r) => !later.includes(r.id));
  if (!request || onPage) return null;

  return (
    <div
      role="alertdialog"
      aria-label="Bağlanma isteği"
      className="fixed inset-x-4 top-4 z-[55] mx-auto max-h-[calc(100%-2rem)] max-w-sm overflow-y-auto rounded-2xl border border-border bg-card p-4 shadow-2xl"
    >
      <div className="mb-3 flex items-start gap-3">
        <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-primary/10 text-primary">
          <MonitorUp className="h-5 w-5" />
        </span>
        <div className="min-w-0">
          <PartyLine party={request.from} />
          <p className="mt-1 text-sm">{requestText(request)}</p>
        </div>
      </div>
      <p className="mb-3 text-sm text-muted-foreground">
        İzin verirseniz ekranı görür, fare ve klavyeyi kullanır, dosya aktarır. Tanımadığınız kimseye izin vermeyin.
      </p>
      <RequestAnswer key={request.id} request={request} onLater={() => setLater((ids) => [...ids, request.id])} />
    </div>
  );
}
