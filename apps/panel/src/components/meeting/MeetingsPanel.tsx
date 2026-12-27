'use client';

import { useEffect, useState } from 'react';
import { AlertTriangle, CalendarPlus, Check, Copy, Loader2, Film, MessageSquare, Video } from 'lucide-react';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { ChatLines } from '@/components/meeting/ChatLines';
import { loadMeetings } from '@/hooks/useMeetingList';
import { copyText } from '@/lib/enrollment';
import {
  createMeeting,
  deleteMeeting,
  fetchMessages,
  fetchPeople,
  formatFullTime,
  formatMeetingTime,
  groupMeetings,
  invitation,
  nextHalfHour,
  parseMeetingCode,
  toTimeField,
  type ChatMessage,
  type Meeting,
  type Person,
} from '@/lib/meetings';
import { useAppStore } from '@/store';

const INPUT = 'w-full rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-primary';
const PRIMARY = 'inline-flex items-center justify-center gap-2 rounded-lg bg-primary px-4 py-2 text-primary-foreground hover:bg-primary/90 disabled:opacity-50';
const PLAIN = 'inline-flex items-center justify-center gap-2 rounded-lg border border-border px-3 py-1.5 hover:bg-accent disabled:opacity-50';

const messageOf = (error: unknown) => (error instanceof Error ? error.message : 'Bilinmeyen hata.');

function CopyInvitation({ meeting }: { meeting: Meeting }) {
  const secureUrl = useAppStore((s) => s.meetingList?.secureUrl ?? '');
  const addNotification = useAppStore((s) => s.addNotification);
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    const text = invitation(meeting, secureUrl);
    if (await copyText(text)) {
      setCopied(true);
      setTimeout(() => setCopied(false), 2000);
    } else {
      addNotification({ type: 'warning', title: 'Kopyalanamadı', message: text });
    }
  };
  return (
    <button type="button" onClick={copy} className={PLAIN} aria-label={`${meeting.title}: daveti kopyala`}>
      {copied ? <Check className="h-4 w-4" /> : <Copy className="h-4 w-4" />}
      {copied ? 'Kopyalandı' : 'Daveti kopyala'}
    </button>
  );
}

function MeetingRow({ meeting, now, onChanged, onError }: { meeting: Meeting; now: number; onChanged: () => void; onError: (message: string) => void }) {
  const setMeetingId = useAppStore((s) => s.setMeetingId);
  const setActiveView = useAppStore((s) => s.setActiveView);
  const openId = useAppStore((s) => s.meetingId);
  const me = useAppStore((s) => s.auth.user?.id);
  const [chat, setChat] = useState<ChatMessage[] | null>(null);
  const [busy, setBusy] = useState(false);

  const live = meeting.people > 0 && !meeting.endedAt;
  const planned = meeting.startsAt && Date.parse(meeting.startsAt) > now;
  const canJoin = !meeting.endedAt || meeting.isHost;

  const toggleChat = async () => {
    if (chat) return setChat(null);
    setBusy(true);
    try {
      setChat(await fetchMessages(meeting.id));
    } catch (error) {
      onError(messageOf(error));
    }
    setBusy(false);
  };

  const remove = async () => {
    setBusy(true);
    try {
      await deleteMeeting(meeting.id);
      onChanged();
    } catch (error) {
      onError(messageOf(error));
      setBusy(false);
    }
  };

  return (
    <li className="space-y-3 p-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="min-w-0">
          <p className="break-words font-medium">{meeting.title}</p>
          <p className="text-sm text-muted-foreground">
            {live && <span className="text-green-700 dark:text-green-400">{meeting.people} kişi içeride · </span>}
            {meeting.recording && <span className="text-red-700 dark:text-red-400">Kaydediliyor · </span>}
            {meeting.endedAt ? `${formatMeetingTime(meeting.startsAt ?? meeting.createdAt)}, bitti` : formatMeetingTime(meeting.startsAt ?? meeting.createdAt)}
            {' · '}
            {meeting.hostName}
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2 text-sm">
          {canJoin && (
            <button
              type="button"
              onClick={() => setMeetingId(meeting.id)}
              disabled={openId === meeting.id}
              className={live ? PRIMARY.replace('px-4 py-2', 'px-3 py-1.5') : PLAIN}
              aria-label={`${meeting.title}: ${meeting.endedAt ? 'yeniden aç' : 'katıl'}`}
            >
              <Video className="h-4 w-4" />
              {openId === meeting.id ? 'Açık' : meeting.endedAt ? 'Yeniden aç' : 'Katıl'}
            </button>
          )}
          {!meeting.endedAt && <CopyInvitation meeting={meeting} />}
          {!planned && (
            <button type="button" onClick={() => void toggleChat()} disabled={busy} className={PLAIN} aria-expanded={!!chat} aria-label={`${meeting.title}: yazışma`}>
              <MessageSquare className="h-4 w-4" />
              Yazışma
            </button>
          )}
          {meeting.recordings > 0 && (
            <button type="button" onClick={() => setActiveView('recordings')} className={PLAIN} aria-label={`${meeting.title}: kayıtlar`}>
              <Film className="h-4 w-4" />
              {meeting.recordings > 1 ? `${meeting.recordings} kayıt` : 'Kayıt'}
            </button>
          )}
          {meeting.isHost && <ConfirmButton label="Sil" confirmLabel="Evet, yazışmasıyla sil" name={meeting.title} disabled={busy} onConfirm={() => void remove()} />}
        </div>
      </div>
      {chat && (
        <div className="max-h-96 overflow-y-auto rounded-lg border border-border p-3">
          {chat.length > 0 ? <ChatLines messages={chat} me={me} /> : <p className="text-sm text-muted-foreground">Bu toplantıda yazışma olmamış.</p>}
        </div>
      )}
    </li>
  );
}

function Section({ title, meetings, ...rest }: { title: string; meetings: Meeting[]; now: number; onChanged: () => void; onError: (message: string) => void }) {
  if (meetings.length === 0) return null;
  return (
    <section>
      <h3 className="mb-2 text-lg font-semibold">{title}</h3>
      <ul className="divide-y divide-border rounded-xl border border-border bg-card">
        {meetings.map((m) => (
          <MeetingRow key={m.id} meeting={m} {...rest} />
        ))}
      </ul>
    </section>
  );
}

/** Plans a meeting: a name, a time and who sees it in their own list. */
function PlanForm({ onPlanned, onCancel }: { onPlanned: (meeting: Meeting) => void; onCancel: () => void }) {
  const [title, setTitle] = useState('');
  const [when, setWhen] = useState(() => toTimeField(nextHalfHour(new Date())));
  const [people, setPeople] = useState<Person[] | null>(null);
  const [invited, setInvited] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    fetchPeople().then(setPeople, (err) => setError(messageOf(err)));
  }, []);

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    const startsAt = when ? new Date(when) : null;
    if (!startsAt || Number.isNaN(startsAt.getTime())) return setError('Toplantının gününü ve saatini seçin.');
    const now = new Date();
    // The minute that is running still counts: the field has no seconds.
    if (startsAt.getTime() <= now.getTime() - 60_000) return setError(`${formatFullTime(startsAt)} geçmişte kaldı. Şu an ${formatFullTime(now)}.`);
    setBusy(true);
    setError('');
    try {
      onPlanned(await createMeeting(title, startsAt, invited));
    } catch (err) {
      setError(messageOf(err));
      setBusy(false);
    }
  };

  return (
    <form onSubmit={submit} className="space-y-4 rounded-xl border border-border bg-card p-4 sm:p-6" noValidate>
      <h3 className="text-lg font-semibold">Toplantı planla</h3>
      <div className="grid gap-4 sm:grid-cols-2">
        <label className="block">
          <span className="mb-1 block text-sm font-medium">Adı</span>
          <input value={title} onChange={(e) => setTitle(e.target.value)} maxLength={120} placeholder="Haftalık toplantı" className={INPUT} />
        </label>
        <label className="block">
          <span className="mb-1 block text-sm font-medium">Ne zaman</span>
          <input type="datetime-local" value={when} min={toTimeField(new Date())} onChange={(e) => setWhen(e.target.value)} required className={INPUT} />
        </label>
      </div>
      {people && people.length > 0 && (
        <fieldset>
          <legend className="mb-1 text-sm font-medium">Kimler katılacak</legend>
          <p className="mb-2 text-sm text-muted-foreground">Seçtiğiniz kişiler toplantıyı kendi panellerinde görür. Daveti sonra kopyalayıp da gönderebilirsiniz.</p>
          <div className="grid max-h-60 gap-1 overflow-y-auto sm:grid-cols-2">
            {people.map((p) => (
              <label key={p.id} className="flex cursor-pointer items-center gap-3 rounded-lg px-2 py-1.5 hover:bg-accent">
                <input
                  type="checkbox"
                  checked={invited.includes(p.id)}
                  onChange={(e) => setInvited(e.target.checked ? [...invited, p.id] : invited.filter((id) => id !== p.id))}
                  className="h-4 w-4 accent-primary"
                />
                <span className="min-w-0">
                  <span className="block truncate">{p.name}</span>
                  <span className="block truncate text-sm text-muted-foreground">{p.email}</span>
                </span>
              </label>
            ))}
          </div>
        </fieldset>
      )}
      {error && <Problem text={error} />}
      <div className="flex gap-2">
        <button type="submit" disabled={busy} className={PRIMARY}>
          {busy ? <Loader2 className="h-4 w-4 animate-spin" /> : <CalendarPlus className="h-4 w-4" />}
          Planla
        </button>
        <button type="button" onClick={onCancel} className={PLAIN}>
          Vazgeç
        </button>
      </div>
    </form>
  );
}

function Problem({ text }: { text: string }) {
  return (
    <p role="alert" className="flex items-start gap-2 text-sm text-red-600 dark:text-red-400">
      <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
      {text}
    </p>
  );
}

/** The meetings page: start one, plan one, join one, and what there was. */
export function MeetingsPanel() {
  const list = useAppStore((s) => s.meetingList);
  const listError = useAppStore((s) => s.meetingListError);
  const setMeetingId = useAppStore((s) => s.setMeetingId);
  const name = useAppStore((s) => s.meetingPrefs.name);
  const [planning, setPlanning] = useState(false);
  const [planned, setPlanned] = useState<Meeting | null>(null);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const startNow = async () => {
    setBusy(true);
    setError('');
    try {
      const meeting = await createMeeting(name ? `${name} ile toplantı` : '', null, []);
      setMeetingId(meeting.id);
      void loadMeetings();
    } catch (err) {
      setError(messageOf(err));
    }
    setBusy(false);
  };

  const joinByCode = (e: React.FormEvent) => {
    e.preventDefault();
    const id = parseMeetingCode(code);
    if (!id) return setError('Kod "abc-defg-hij" biçiminde olmalı; toplantının linkini de yapıştırabilirsiniz.');
    setError('');
    setCode('');
    setMeetingId(id);
  };

  const now = Date.now();
  const { live, coming, past } = groupMeetings(list?.meetings ?? [], now);
  const rows = { now, onChanged: () => void loadMeetings(), onError: setError };

  return (
    <div className="mx-auto max-w-4xl space-y-6">
      <div>
        <h2 className="text-2xl font-bold">Toplantılar</h2>
        <p className="text-muted-foreground">Görüntülü ve sesli görüşme, ekran paylaşımı, yazışma.</p>
      </div>

      {!list && !listError && <Loader2 className="h-6 w-6 animate-spin" aria-label="Yükleniyor" />}
      {listError && <Problem text={listError} />}
      {list && !list.available && (
        <p className="rounded-xl border border-border bg-card p-4 text-muted-foreground">
          Bu sunucuda toplantı kurulu değil. Kurulumu kullanım kılavuzunun &quot;Toplantılar&quot; bölümünde anlatılıyor.
        </p>
      )}

      {list?.available && (
        <>
          {!list.mediaUp && <Problem text="Toplantı sunucusu yanıt vermiyor; şu an toplantıya katılınamaz." />}
          <div className="flex flex-wrap items-center gap-3">
            {list.canCreate && (
              <>
                <button type="button" onClick={() => void startNow()} disabled={busy} className={PRIMARY}>
                  {busy ? <Loader2 className="h-4 w-4 animate-spin" /> : <Video className="h-4 w-4" />}
                  Hemen başlat
                </button>
                <button
                  type="button"
                  onClick={() => {
                    setPlanning(true);
                    setPlanned(null);
                  }}
                  disabled={planning}
                  className={PLAIN.replace('px-3 py-1.5', 'px-4 py-2')}
                >
                  <CalendarPlus className="h-4 w-4" />
                  Planla
                </button>
              </>
            )}
            <form onSubmit={joinByCode} className="flex min-w-0 flex-1 basis-64 gap-2">
              <input
                value={code}
                onChange={(e) => setCode(e.target.value)}
                placeholder="Kod ya da link"
                aria-label="Toplantı kodu ya da linki"
                autoCapitalize="none"
                autoComplete="off"
                spellCheck={false}
                className={INPUT}
              />
              <button type="submit" disabled={!code.trim()} className={PLAIN}>
                Katıl
              </button>
            </form>
          </div>
          {error && <Problem text={error} />}

          {planning && (
            <PlanForm
              onCancel={() => setPlanning(false)}
              onPlanned={(meeting) => {
                setPlanning(false);
                setPlanned(meeting);
                void loadMeetings();
              }}
            />
          )}
          {planned && (
            <div role="status" className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-green-600/40 bg-green-600/10 p-4">
              <p>
                <span className="font-medium">{planned.title}</span> planlandı: {formatMeetingTime(planned.startsAt!)}.
              </p>
              <CopyInvitation meeting={planned} />
            </div>
          )}

          <Section title="Şu an süren" meetings={live} {...rows} />
          <Section title="Planlanan" meetings={coming} {...rows} />
          <Section title="Önceki" meetings={past} {...rows} />
          {list.meetings.length === 0 && <p className="text-muted-foreground">Henüz toplantı yok.</p>}
        </>
      )}
    </div>
  );
}
