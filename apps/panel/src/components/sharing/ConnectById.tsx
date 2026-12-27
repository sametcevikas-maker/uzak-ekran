'use client';

import { useEffect, useRef, useState } from 'react';
import { Loader2 } from 'lucide-react';
import { Dialog, PLAIN, PRIMARY } from '@/components/chat/parts';
import { NumberField } from '@/components/sharing/parts';
import { refreshComputers } from '@/hooks/useComputerList';
import { useOpenComputer } from '@/hooks/useOpenComputer';
import { askFor, CONNECT_BY_ID, isNumber, withdraw } from '@/lib/sharing';
import { useAppStore } from '@/store';

/**
 * "Connect by ID": asks whoever has the ID for permission, waits, and connects.
 * Opened with the connect-by-id window event.
 */
export function ConnectById() {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    const show = () => setOpen(true);
    window.addEventListener(CONNECT_BY_ID, show);
    return () => window.removeEventListener(CONNECT_BY_ID, show);
  }, []);
  return open ? <ConnectDialog onClose={() => setOpen(false)} /> : null;
}

function ConnectDialog({ onClose }: { onClose: () => void }) {
  const [number, setNumber] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // The request that waits, and the permissions there were before it.
  const [waiting, setWaiting] = useState<{ id: string; before: string[] } | null>(null);
  // Several computers are allowed: which one?
  const [choice, setChoice] = useState<string[] | null>(null);
  const sharing = useAppStore((s) => s.sharing);
  const computers = useAppStore((s) => s.computers);
  const openComputer = useOpenComputer();
  const alive = useRef(true);
  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const connect = async (id: string) => {
    const find = () => useAppStore.getState().computers.find((c) => c.id === id);
    if (!find()) await refreshComputers();
    if (!alive.current) return;
    const computer = find();
    if (!computer?.online) {
      setWaiting(null);
      setError(`İzniniz var, ama ${computer?.name ?? 'bilgisayar'} şu anda çevrimdışı. Açılınca Bilgisayarlar sayfasından bağlanabilirsiniz.`);
      return;
    }
    onClose();
    await openComputer(computer);
  };

  const allowed = async (ids: string[]) => {
    if (ids.length === 1) return connect(ids[0]);
    setWaiting(null);
    await refreshComputers();
    if (!alive.current) return;
    if (ids.length === 0) setError('İzniniz var, ama bu hesabın henüz bilgisayarı yok.');
    else setChoice(ids);
  };

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError('');
    try {
      const before = (useAppStore.getState().sharing?.received ?? []).map((p) => p.id);
      const answer = await askFor(number);
      if (!alive.current) return;
      if (answer.allowed) await allowed(answer.computers);
      else if (answer.id) setWaiting({ id: answer.id, before });
    } catch (err) {
      setError((err as Error).message);
    } finally {
      if (alive.current) setBusy(false);
    }
  };

  // The answer to the request arrives with the permissions.
  const request = waiting && sharing?.sent.find((r) => r.id === waiting.id);
  const got = waiting && !request ? sharing?.received.find((p) => !waiting.before.includes(p.id)) : undefined;
  const refused = !!request?.refused;
  useEffect(() => {
    if (got) void allowed(got.computers.map((c) => c.id));
    else if (refused) {
      setWaiting(null);
      setError('İsteğiniz reddedildi.');
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [got?.id, refused]);

  if (choice) {
    return (
      <Dialog title="ID ile bağlan" onClose={onClose}>
        <p className="mb-3 text-sm text-muted-foreground">Bu bilgisayarlara bağlanabilirsiniz. Hangisi açılsın?</p>
        <ul className="space-y-2">
          {choice.map((id) => {
            const c = computers.find((known) => known.id === id);
            return (
              <li key={id}>
                <button type="button" disabled={!c?.online} onClick={() => void connect(id)} className={`${PLAIN} w-full`}>
                  <span className="truncate">{c?.name ?? id}</span>
                  {!c?.online && <span className="text-sm text-muted-foreground">çevrimdışı</span>}
                </button>
              </li>
            );
          })}
        </ul>
      </Dialog>
    );
  }

  if (waiting) {
    return (
      <Dialog title="ID ile bağlan" onClose={onClose}>
        <div className="space-y-4 text-center" role="status">
          <Loader2 className="mx-auto h-8 w-8 animate-spin text-primary" />
          <p className="font-medium">İzin bekleniyor</p>
          <p className="text-sm text-muted-foreground">
            ID’si <span className="whitespace-nowrap font-mono">{number}</span> olan tarafa isteğiniz gitti. İzin verince ekran
            kendiliğinden açılır. Bu pencereyi kapatsanız da istek 7 gün bekler.
          </p>
          <div className="flex gap-2">
            <button
              type="button"
              onClick={() => {
                void withdraw(waiting.id).catch(() => {});
                onClose();
              }}
              className={`${PLAIN} flex-1`}
            >
              İsteği geri al
            </button>
            <button type="button" onClick={onClose} className={`${PLAIN} flex-1`}>
              Kapat
            </button>
          </div>
        </div>
      </Dialog>
    );
  }

  return (
    <Dialog title="ID ile bağlan" onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        <div>
          <label htmlFor="connect-number" className="mb-1 block text-sm font-medium">
            Karşı tarafın ID’si
          </label>
          <NumberField id="connect-number" value={number} onChange={setNumber} autoFocus />
          <p className="mt-2 text-sm text-muted-foreground">
            Bilgisayarın ya da hesabın 9 haneli ID’si. Karşı tarafın panelinde, bilgisayar kartında ve Paylaşım sayfasında yazar.
          </p>
        </div>
        {error && (
          <p role="alert" className="text-sm text-red-600 dark:text-red-400">
            {error}
          </p>
        )}
        <button type="submit" disabled={busy || !isNumber(number)} className={`${PRIMARY} w-full`}>
          {busy && <Loader2 className="h-4 w-4 animate-spin" />}
          İzin iste
        </button>
      </form>
    </Dialog>
  );
}
