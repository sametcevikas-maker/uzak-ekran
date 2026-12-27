'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { Download, Film, Loader2, Play, RefreshCw, Trash2, X } from 'lucide-react';
import { useAppStore } from '@/store';
import { isPhone } from '@/lib/computers';
import { canRecord, deleteRecording, fetchRecordings, formatLength, recordingUrl, type Recording } from '@/lib/recordings';
import { formatBytes, formatDate } from '@/lib/utils';
import type { Computer } from '@/types';

/** What a computer answered, or why there is no answer. */
type Answer = { recordings: Recording[]; error?: undefined } | { error: string };

const messageOf = (error: unknown) => (error instanceof Error ? error.message : 'Bilinmeyen hata.');

/** The recordings on all computers. Each stays on the computer it was made on. */
export function RecordingsPanel() {
  const computers = useAppStore((s) => s.computers);
  const addNotification = useAppStore((s) => s.addNotification);
  const [answers, setAnswers] = useState<Record<string, Answer | undefined>>({});
  const [pending, setPending] = useState(0);
  const [playing, setPlaying] = useState<{ computer: Computer; recording: Recording } | null>(null);
  const [deleting, setDeleting] = useState<string | null>(null);

  const recorders = computers.filter(canRecord);
  const online = recorders.filter((c) => c.online);

  const load = useCallback(async (id: string) => {
    setPending((n) => n + 1);
    const answer = await fetchRecordings(id).then(
      (recordings): Answer => ({ recordings }),
      (error: unknown): Answer => ({ error: messageOf(error) }),
    );
    setPending((n) => n - 1);
    setAnswers((all) => ({ ...all, [id]: answer }));
  }, []);

  // The list of computers is read again every few seconds: ask only one that has come online.
  const onlineIds = online.map((c) => c.id).sort().join('\n');
  const asked = useRef(new Set<string>());
  useEffect(() => {
    const ids = new Set(onlineIds.split('\n').filter(Boolean));
    ids.forEach((id) => {
      if (!asked.current.has(id)) void load(id);
    });
    asked.current = ids;
  }, [onlineIds, load]);

  const rows = online
    .flatMap((computer) => {
      const answer = answers[computer.id];
      if (!answer || answer.error !== undefined) return [];
      return answer.recordings.map((recording) => ({ computer, recording, key: `${computer.id}/${recording.id}` }));
    })
    .sort((a, b) => b.recording.startedAt.localeCompare(a.recording.startedAt));
  const loading = pending > 0 || online.some((c) => !answers[c.id]);
  const failed = online.flatMap((computer) => {
    const error = answers[computer.id]?.error;
    return error === undefined ? [] : [{ computer, error }];
  });
  const offline = recorders.filter((c) => !c.online);
  const outdated = computers.filter((c) => c.online && !canRecord(c) && !isPhone(c));
  const names = (list: Computer[]) => list.map((c) => c.name).join(', ');

  const download = async (computer: Computer, recording: Recording) => {
    try {
      const url = await recordingUrl(computer.id, recording, computer.name);
      const a = document.createElement('a');
      a.href = `${url}?download=1`;
      a.download = '';
      a.click();
    } catch (error) {
      addNotification({ type: 'error', title: 'İndirilemedi', message: `${computer.name}: ${messageOf(error)}` });
    }
  };

  const remove = async (computer: Computer, recording: Recording) => {
    if (!confirm(`${computer.name}, ${formatDate(recording.startedAt)}: bu kayıt silinsin mi?\n\nBilgisayardan kalıcı olarak silinir.`)) return;
    setDeleting(`${computer.id}/${recording.id}`);
    try {
      await deleteRecording(computer.id, recording.id);
    } catch (error) {
      addNotification({ type: 'error', title: 'Silinemedi', message: `${computer.name}: ${messageOf(error)}` });
    }
    await load(computer.id);
    setDeleting(null);
  };

  return (
    <div>
      <div className="mb-6 flex items-start justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold">Kayıtlar</h2>
          <p className="text-muted-foreground">
            {rows.length > 0 && `${rows.length} kayıt, ${formatBytes(rows.reduce((sum, r) => sum + r.recording.sizeBytes, 0))}. `}
            Her kayıt alındığı bilgisayarda durur; izlemek için o bilgisayarın açık olması gerekir.
          </p>
        </div>
        <button
          type="button"
          onClick={() => online.forEach((c) => void load(c.id))}
          disabled={online.length === 0}
          className="shrink-0 rounded-lg border border-border p-2 transition-colors hover:bg-accent disabled:opacity-50"
          aria-label="Listeyi yenile"
          title="Listeyi yenile"
        >
          <RefreshCw className={`h-5 w-5 ${loading ? 'animate-spin' : ''}`} />
        </button>
      </div>

      {rows.length > 0 && (
        <ul className="divide-y divide-border rounded-xl border border-border bg-card">
          {rows.map(({ computer, recording, key }) => (
            <li key={key} className="flex items-center gap-1 p-2 sm:gap-2 sm:p-3">
              <button
                type="button"
                onClick={() => setPlaying({ computer, recording })}
                className="flex min-w-0 flex-1 items-center gap-3 rounded-lg p-1 text-left hover:bg-accent"
                aria-label={`İzle: ${computer.name}, ${formatDate(recording.startedAt)}`}
              >
                <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg bg-primary/10 text-primary">
                  <Play className="h-5 w-5" />
                </span>
                <span className="min-w-0">
                  <span className="block truncate font-medium">{formatDate(recording.startedAt)}</span>
                  <span className="block truncate text-sm text-muted-foreground">{computer.name}</span>
                  <span className="block truncate text-sm tabular-nums text-muted-foreground">
                    {formatLength(recording.durationMs)} · {formatBytes(recording.sizeBytes)}
                  </span>
                </span>
              </button>
              <button
                type="button"
                onClick={() => void download(computer, recording)}
                className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg text-muted-foreground hover:bg-accent hover:text-foreground"
                aria-label="İndir"
                title="İndir"
              >
                <Download className="h-5 w-5" />
              </button>
              <button
                type="button"
                onClick={() => void remove(computer, recording)}
                disabled={deleting !== null}
                className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg text-muted-foreground hover:bg-accent hover:text-red-500 disabled:opacity-50"
                aria-label="Sil"
                title="Sil"
              >
                {deleting === key ? <Loader2 className="h-5 w-5 animate-spin" /> : <Trash2 className="h-5 w-5" />}
              </button>
            </li>
          ))}
        </ul>
      )}

      {rows.length === 0 && !loading && failed.length === 0 && (
        <div className="py-16 text-center">
          <Film className="mx-auto mb-4 h-16 w-16 text-muted-foreground/50" />
          <h3 className="mb-1 text-lg font-medium">{online.length > 0 ? 'Henüz kayıt yok' : 'Gösterilecek kayıt yok'}</h3>
          {online.length > 0 && (
            <p className="mx-auto max-w-md text-muted-foreground">
              Uzak ekran açıkken üstteki kırmızı kayıt düğmesine basın. Telefonda: üst çubuktaki dokunma biçimi simgesi, sonra
              &quot;Kaydı başlat&quot;.
            </p>
          )}
        </div>
      )}
      {rows.length === 0 && loading && (
        <p className="flex items-center justify-center gap-2 py-16 text-muted-foreground" role="status">
          <Loader2 className="h-5 w-5 animate-spin" />
          Kayıtlar bilgisayarlardan alınıyor…
        </p>
      )}

      <div className="mt-4 space-y-1 text-sm text-muted-foreground">
        {failed.map(({ computer, error }) => (
          <p key={computer.id} role="alert" className="text-red-600 dark:text-red-400">
            {computer.name}: {error}
          </p>
        ))}
        {offline.length > 0 && <p>Kapalı olduğu için kayıtları görünmeyen: {names(offline)}</p>}
        {outdated.length > 0 && <p>Kayıt için ajanının güncellenmesi gereken: {names(outdated)}</p>}
      </div>

      {playing && (
        <RecordingPlayer
          computer={playing.computer}
          recording={playing.recording}
          onDownload={() => void download(playing.computer, playing.recording)}
          onClose={() => setPlaying(null)}
        />
      )}
    </div>
  );
}

function RecordingPlayer({
  computer,
  recording,
  onDownload,
  onClose,
}: {
  computer: Computer;
  recording: Recording;
  onDownload: () => void;
  onClose: () => void;
}) {
  const videoRef = useRef<HTMLVideoElement>(null);
  const resumeAt = useRef(0);
  const [attempt, setAttempt] = useState(0);
  const [src, setSrc] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let stopped = false;
    setSrc(null);
    setError(null);
    recordingUrl(computer.id, recording, computer.name).then(
      (url) => !stopped && setSrc(url),
      (e: unknown) => !stopped && setError(messageOf(e)),
    );
    return () => {
      stopped = true;
    };
    // The computer's entry in the list is replaced every few seconds.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [computer.id, recording.id, attempt]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !document.fullscreenElement) onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  return (
    <div className="fixed inset-0 z-50 flex flex-col bg-black" role="dialog" aria-modal="true" aria-label="Kayıt">
      <div className="flex h-14 shrink-0 items-center gap-2 border-b border-border bg-card px-2">
        <button
          type="button"
          onClick={onClose}
          className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg hover:bg-accent"
          aria-label="Kapat"
        >
          <X className="h-5 w-5" />
        </button>
        <div className="min-w-0 flex-1">
          <p className="truncate text-sm font-semibold">{computer.name}</p>
          <p className="truncate text-xs text-muted-foreground">
            {formatDate(recording.startedAt)} · {formatLength(recording.durationMs)}
          </p>
        </div>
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
      <div className="relative min-h-0 flex-1">
        {src && !error && (
          <video
            ref={videoRef}
            src={src}
            className="h-full w-full object-contain"
            controls
            autoPlay
            playsInline
            // There is no sound in it, and phones start only a muted video by themselves.
            muted
            onLoadedMetadata={(e) => {
              if (resumeAt.current > 0) e.currentTarget.currentTime = resumeAt.current;
            }}
            onError={(e) => {
              resumeAt.current = e.currentTarget.currentTime;
              setError('Kayıt okunamadı. Bilgisayarın bağlantısı kopmuş olabilir.');
            }}
          />
        )}
        {!src && !error && (
          <Loader2 className="absolute left-1/2 top-1/2 h-10 w-10 -translate-x-1/2 -translate-y-1/2 animate-spin text-white" />
        )}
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
    </div>
  );
}
