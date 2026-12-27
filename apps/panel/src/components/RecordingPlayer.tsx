'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import { Download, ListVideo, Loader2, X } from 'lucide-react';
import { COMPACT_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { chapterAt, chapters, type Moment } from '@/lib/meetingRecordings';
import { formatLength } from '@/lib/recordings';

/** Plays a recording over the whole window. `open` finds out where the video is. */
export function RecordingPlayer({
  title,
  details,
  open,
  muted,
  onDownload,
  onClose,
}: {
  title: string;
  details: string;
  open: () => Promise<{ url: string; moments?: Moment[] }>;
  muted?: boolean;
  onDownload: () => void;
  onClose: () => void;
}) {
  const compact = useMediaQuery(COMPACT_QUERY);
  const videoRef = useRef<HTMLVideoElement>(null);
  const resumeAt = useRef(0);
  const [attempt, setAttempt] = useState(0);
  const [video, setVideo] = useState<{ url: string; moments?: Moment[] } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [at, setAt] = useState(0);
  const [listed, setListed] = useState(!compact);

  useEffect(() => {
    let stopped = false;
    setVideo(null);
    setError(null);
    open().then(
      (found) => !stopped && setVideo(found),
      (e: unknown) => !stopped && setError(e instanceof Error ? e.message : 'Bilinmeyen hata.'),
    );
    return () => {
      stopped = true;
    };
    // The page behind makes a new `open` each time it renders; this one plays a single recording.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attempt]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !document.fullscreenElement) onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  const list = useMemo(() => chapters(video?.moments ?? []), [video]);
  const current = chapterAt(list, at * 1000);
  const jump = (ms: number) => {
    if (!videoRef.current) return;
    videoRef.current.currentTime = ms / 1000;
    void videoRef.current.play().catch(() => undefined);
  };

  return (
    <div className="fixed inset-0 z-50 flex flex-col bg-black" role="dialog" aria-modal="true" aria-label="Kayıt">
      <div className="flex h-14 shrink-0 items-center gap-2 border-b border-border bg-card px-2">
        <button type="button" onClick={onClose} className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg hover:bg-accent" aria-label="Kapat">
          <X className="h-5 w-5" />
        </button>
        <div className="min-w-0 flex-1">
          <p className="truncate text-sm font-semibold">{title}</p>
          <p className="truncate text-xs text-muted-foreground">{details}</p>
        </div>
        {list.length > 0 && (
          <button
            type="button"
            onClick={() => setListed(!listed)}
            className={`flex h-11 w-11 shrink-0 items-center justify-center rounded-lg hover:bg-accent ${listed ? 'text-primary' : ''}`}
            aria-label="Bölümler"
            aria-pressed={listed}
            title="Bölümler"
          >
            <ListVideo className="h-5 w-5" />
          </button>
        )}
        <button
          type="button"
          onClick={onDownload}
          className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg hover:bg-accent"
          aria-label="Kaydı indir"
          title="İndir"
        >
          <Download className="h-5 w-5" />
        </button>
      </div>
      <div className="flex min-h-0 flex-1 compact:flex-col">
        <div className="relative min-h-0 min-w-0 flex-1">
          {video && !error && (
            <video
              ref={videoRef}
              src={video.url}
              className="h-full w-full object-contain"
              controls
              autoPlay
              playsInline
              muted={muted}
              onLoadedMetadata={(e) => {
                if (resumeAt.current > 0) e.currentTarget.currentTime = resumeAt.current;
              }}
              onTimeUpdate={(e) => setAt(e.currentTarget.currentTime)}
              onError={(e) => {
                resumeAt.current = e.currentTarget.currentTime;
                setError('Kayıt okunamadı. Bağlantı kopmuş olabilir.');
              }}
            />
          )}
          {!video && !error && <Loader2 className="absolute left-1/2 top-1/2 h-10 w-10 -translate-x-1/2 -translate-y-1/2 animate-spin text-white" />}
          {error && (
            <div className="flex h-full flex-col items-center justify-center gap-4 p-6 text-center text-white" role="alert">
              <p className="max-w-sm">{error}</p>
              <button
                type="button"
                onClick={() => setAttempt((n) => n + 1)}
                className="rounded-lg bg-primary px-5 py-2.5 font-medium text-primary-foreground hover:bg-primary/90"
              >
                Tekrar dene
              </button>
            </div>
          )}
        </div>
        {listed && list.length > 0 && (
          <ol className="w-72 shrink-0 overflow-y-auto border-l border-border bg-card p-2 compact:h-2/5 compact:w-auto compact:border-l-0 compact:border-t" aria-label="Bölümler">
            {list.map((chapter, i) => (
              <li key={i}>
                <button
                  type="button"
                  onClick={() => jump(chapter.atMs)}
                  aria-current={i === current ? 'true' : undefined}
                  className={`flex w-full gap-3 rounded-lg px-3 py-2 text-left text-sm hover:bg-accent ${i === current ? 'bg-accent font-medium' : ''}`}
                >
                  <span className="shrink-0 tabular-nums text-muted-foreground">{formatLength(chapter.atMs)}</span>
                  <span className="min-w-0 break-words">{chapter.text}</span>
                </button>
              </li>
            ))}
          </ol>
        )}
      </div>
    </div>
  );
}
