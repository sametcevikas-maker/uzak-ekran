'use client';

import { useEffect, useState } from 'react';
import { formatLength, recordedMs, type RecordingStatus } from '@/lib/recordings';

/** Lies over the remote picture for as long as it is recorded. */
export function RecordingIndicator({ status }: { status?: RecordingStatus }) {
  const [, tick] = useState(0);
  const running = !!status?.on && status.running;
  useEffect(() => {
    if (!running) return;
    const timer = setInterval(() => tick((n) => n + 1), 500);
    return () => clearInterval(timer);
  }, [running]);

  if (!status?.on) return null;
  return (
    <div
      role="status"
      aria-label={running ? 'Kaydediliyor' : 'Kayıt görüntü bekliyor'}
      className="pointer-events-none absolute left-2 top-2 z-20 flex items-center gap-2 rounded-full bg-black/70 px-3 py-1 text-sm font-medium tabular-nums text-white"
    >
      <span className={`h-2.5 w-2.5 rounded-full bg-red-500 ${running ? 'animate-pulse' : 'opacity-40'}`} />
      {running ? formatLength(recordedMs(status)) : 'Görüntü bekleniyor'}
    </div>
  );
}
