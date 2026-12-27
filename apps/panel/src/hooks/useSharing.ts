'use client';

import { useEffect, useRef } from 'react';
import { refreshComputers } from '@/hooks/useComputerList';
import { notifyOutside } from '@/lib/outside';
import { formatNumber, loadSharing, partyName, SHARING_CHANGED, type Sharing } from '@/lib/sharing';
import { mayUseComputers, useAppStore } from '@/store';

/** Tells what came in since the last answer: a permission, or that a request was refused. */
function tellNews(before: Sharing, now: Sharing) {
  const { addNotification } = useAppStore.getState();
  const known = new Set(before.received.map((p) => p.id));
  for (const p of now.received) {
    if (known.has(p.id)) continue;
    addNotification({
      type: 'success',
      title: 'Bağlanma izni verildi',
      message: `${p.owner}: ${p.computers.map((c) => c.name).join(', ') || 'henüz bilgisayarı yok'}`,
    });
  }
  const waiting = new Set(before.sent.filter((r) => !r.refused).map((r) => r.id));
  for (const r of now.sent) {
    if (r.refused && waiting.has(r.id)) {
      addNotification({ type: 'warning', title: 'İstek reddedildi', message: `ID ${formatNumber(r.number)} bağlanma izni vermedi.` });
    }
  }
}

/** Keeps the requests and permissions of the signed-in account in the store. */
export function useSharingUpdates() {
  const allowed = useAppStore(mayUseComputers);
  const account = useAppStore((s) => s.auth.user?.id);
  const sharing = useAppStore((s) => s.sharing);
  const last = useRef<{ account?: string; sharing: Sharing } | null>(null);

  useEffect(() => {
    if (!allowed) return;
    let list = false;
    const load = () => {
      void loadSharing();
      // Shared computers come and go with the permissions.
      if (list) void refreshComputers();
      list = true;
    };
    const onVisible = () => !document.hidden && load();
    load();
    window.addEventListener(SHARING_CHANGED, load);
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      window.removeEventListener(SHARING_CHANGED, load);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [allowed, account]);

  useEffect(() => {
    const before = last.current;
    last.current = sharing && { account, sharing };
    if (!sharing) return;
    const known = before?.account === account ? before?.sharing : undefined;
    if (known) tellNews(known, sharing);
    const old = new Set(known?.incoming.map((r) => r.id));
    for (const r of sharing.incoming) {
      if (old.has(r.id)) continue;
      const what = r.to.kind === 'computer' ? r.to.name : 'bilgisayarlarınıza';
      notifyOutside(`sharing-${r.id}`, 'Bağlanma isteği', `${partyName(r.from)}: ${what} bağlanmak istiyor`, () => {});
    }
  }, [sharing, account]);
}
