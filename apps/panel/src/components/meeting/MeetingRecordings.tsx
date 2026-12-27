'use client';

import { useCallback, useEffect, useState } from 'react';
import { Download, Loader2, Play, RefreshCw, Trash2 } from 'lucide-react';
import { RecordingPlayer } from '@/components/RecordingPlayer';
import { deleteMeetingRecording, endNotice, fetchMeetingRecordings, openMeetingRecording, type MeetingRecording } from '@/lib/meetingRecordings';
import { formatLength } from '@/lib/recordings';
import { formatBytes, formatDate } from '@/lib/utils';
import { useAppStore } from '@/store';

const messageOf = (error: unknown) => (error instanceof Error ? error.message : 'Bilinmeyen hata.');
const ICON = 'flex h-11 w-11 shrink-0 items-center justify-center rounded-lg text-muted-foreground hover:bg-accent hover:text-foreground disabled:opacity-50';

/** While one goes on, its end is awaited. */
const POLL_MS = 5000;

/** The recordings of meetings and calls that this account may watch. */
export function MeetingRecordings() {
  const available = useAppStore((s) => s.meetingList?.available);
  const addNotification = useAppStore((s) => s.addNotification);
  const [recordings, setRecordings] = useState<MeetingRecording[] | null>(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);
  const [playing, setPlaying] = useState<MeetingRecording | null>(null);
  const [deleting, setDeleting] = useState<string | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      setRecordings(await fetchMeetingRecordings());
      setError('');
    } catch (e) {
      setError(messageOf(e));
    }
    setLoading(false);
  }, []);

  useEffect(() => {
    if (available) void load();
  }, [available, load]);

  const goingOn = !!recordings?.some((r) => r.end === null);
  useEffect(() => {
    if (!goingOn) return;
    const timer = setInterval(() => void load(), POLL_MS);
    return () => clearInterval(timer);
  }, [goingOn, load]);

  const download = async (recording: MeetingRecording) => {
    try {
      const { url } = await openMeetingRecording(recording);
      const a = document.createElement('a');
      a.href = `${url}?download=1`;
      a.download = '';
      a.click();
    } catch (e) {
      addNotification({ type: 'error', title: 'İndirilemedi', message: `${recording.title}: ${messageOf(e)}` });
    }
  };

  const remove = async (recording: MeetingRecording) => {
    if (!confirm(`${recording.title}, ${formatDate(recording.startedAt)}: bu kayıt silinsin mi?\n\nHerkes için kalıcı olarak silinir.`)) return;
    setDeleting(recording.id);
    try {
      await deleteMeetingRecording(recording.id);
    } catch (e) {
      addNotification({ type: 'error', title: 'Silinemedi', message: `${recording.title}: ${messageOf(e)}` });
    }
    await load();
    setDeleting(null);
  };

  if (!available) return null; // no meetings on this server
  return (
    <section aria-labelledby="meeting-recordings">
      <div className="mb-4 flex items-start justify-between gap-4">
        <div>
          <h3 id="meeting-recordings" className="text-lg font-semibold">
            Toplantılar ve aramalar
          </h3>
          <p className="text-muted-foreground">
            {!!recordings?.length && `${recordings.length} kayıt, ${formatBytes(recordings.reduce((sum, r) => sum + r.sizeBytes, 0))}. `}
            Sunucuda durur; davetli olanlar ve katılanlar izleyebilir.
          </p>
        </div>
        <button
          type="button"
          onClick={() => void load()}
          className="shrink-0 rounded-lg border border-border p-2 transition-colors hover:bg-accent"
          aria-label="Toplantı kayıtlarını yenile"
          title="Listeyi yenile"
        >
          <RefreshCw className={`h-5 w-5 ${loading ? 'animate-spin' : ''}`} />
        </button>
      </div>

      {error && (
        <p role="alert" className="mb-4 text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      {!recordings && !error && <Loader2 className="h-6 w-6 animate-spin text-muted-foreground" aria-label="Yükleniyor" />}
      {recordings?.length === 0 && (
        <p className="text-muted-foreground">Henüz kayıt yok. Yönettiğiniz bir toplantıda ya da bir aramada üstteki &quot;Kaydet&quot; düğmesine basın.</p>
      )}
      {!!recordings?.length && (
        <ul className="divide-y divide-border rounded-xl border border-border bg-card">
          {recordings.map((recording) => {
            const { id, title, startedAt, hostName, end, call } = recording;
            const notice = endNotice(end);
            const label = `${title}, ${formatDate(startedAt)}`;
            return (
              <li key={id} className="flex items-center gap-1 p-2 sm:gap-2 sm:p-3">
                <button
                  type="button"
                  onClick={() => setPlaying(recording)}
                  disabled={end === null}
                  className="flex min-w-0 flex-1 items-center gap-3 rounded-lg p-1 text-left enabled:hover:bg-accent"
                  aria-label={end === null ? `Kaydediliyor: ${label}` : `İzle: ${label}`}
                >
                  <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg bg-primary/10 text-primary">
                    {end === null ? <span className="h-3 w-3 animate-pulse rounded-full bg-red-600" /> : <Play className="h-5 w-5" />}
                  </span>
                  <span className="min-w-0">
                    <span className="block truncate font-medium">{title}</span>
                    <span className="block truncate text-sm text-muted-foreground">
                      {formatDate(startedAt)} · {call ? 'arama' : hostName}
                    </span>
                    <span className="block text-sm tabular-nums text-muted-foreground">
                      {end === null ? 'Kaydediliyor…' : `${formatLength(recording.durationMs)} · ${formatBytes(recording.sizeBytes)}`}
                      {notice && <span className="text-amber-700 dark:text-amber-400"> · {notice}</span>}
                    </span>
                  </span>
                </button>
                {end !== null && (
                  <button type="button" onClick={() => void download(recording)} className={ICON} aria-label={`İndir: ${label}`} title="İndir">
                    <Download className="h-5 w-5" />
                  </button>
                )}
                {end !== null && recording.canDelete && (
                  <button
                    type="button"
                    onClick={() => void remove(recording)}
                    disabled={deleting !== null}
                    className={ICON.replace('hover:text-foreground', 'hover:text-red-500')}
                    aria-label={`Sil: ${label}`}
                    title="Sil"
                  >
                    {deleting === id ? <Loader2 className="h-5 w-5 animate-spin" /> : <Trash2 className="h-5 w-5" />}
                  </button>
                )}
              </li>
            );
          })}
        </ul>
      )}

      {playing && (
        <RecordingPlayer
          key={playing.id}
          title={playing.title}
          details={`${formatDate(playing.startedAt)} · ${formatLength(playing.durationMs)}`}
          open={() => openMeetingRecording(playing)}
          onDownload={() => void download(playing)}
          onClose={() => setPlaying(null)}
        />
      )}
    </section>
  );
}
