'use client';

import { useEffect, useState } from 'react';
import { AlertTriangle, Loader2, Power } from 'lucide-react';
import { useAppStore } from '@/store';
import { notWokenText, wakeComputer } from '@/lib/wake';
import type { Computer } from '@/types';

/** A computer is back from sleep in seconds, from hibernation in a minute or two. */
export const WAKE_WAIT_MS = 3 * 60_000;

type Attempt = { state: 'asking' } | { state: 'sent'; via: string } | { state: 'failed'; text: string };

/**
 * Wakes a sleeping computer. Stands in for the "connect" button on its card, and goes away when
 * the computer is online.
 */
export function WakeButton({ computer }: { computer: Computer }) {
  const [attempt, setAttempt] = useState<Attempt | null>(null);
  const viaName = useAppStore((s) =>
    attempt?.state === 'sent' ? s.computers.find((c) => c.id === attempt.via)?.name ?? attempt.via : '');
  const busy = attempt?.state === 'asking' || attempt?.state === 'sent';

  useEffect(() => {
    if (attempt?.state !== 'sent') return;
    const timer = setTimeout(() => setAttempt({ state: 'failed', text: notWokenText(computer) }), WAKE_WAIT_MS);
    return () => clearTimeout(timer);
    // The list is read again every few seconds, which must not start the wait anew.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attempt]);

  const wake = async () => {
    setAttempt({ state: 'asking' });
    try {
      setAttempt({ state: 'sent', via: await wakeComputer(computer.id) });
    } catch (error) {
      setAttempt({ state: 'failed', text: error instanceof Error ? error.message : 'Sunucuya ulaşılamadı.' });
    }
  };

  return (
    <>
      <button
        type="button"
        onClick={(e) => {
          e.stopPropagation();
          void wake();
        }}
        disabled={busy}
        className="flex flex-1 items-center justify-center gap-2 whitespace-nowrap rounded-lg bg-primary px-3 py-2 font-medium text-primary-foreground transition-colors hover:bg-primary/90 disabled:bg-muted disabled:text-muted-foreground"
      >
        {busy ? <Loader2 className="h-4 w-4 animate-spin" /> : <Power className="h-4 w-4" />}
        {busy ? 'Uyandırılıyor…' : 'Uyandır'}
      </button>
      {attempt && attempt.state !== 'asking' && (
        <p
          role="status"
          className={`order-last flex w-full items-start gap-1 text-xs ${
            attempt.state === 'failed' ? 'text-red-600 dark:text-red-400' : 'text-muted-foreground'
          }`}
        >
          {attempt.state === 'failed' && <AlertTriangle className="mt-0.5 h-3 w-3 flex-shrink-0" />}
          <span>
            {attempt.state === 'failed'
              ? attempt.text
              : `${viaName ? `Uyandırma sinyalini ${viaName} gönderdi.` : 'Uyandırma sinyali gönderildi.'} Açılması bir iki dakika sürebilir.`}
          </span>
        </p>
      )}
    </>
  );
}
