'use client';

import { useState } from 'react';
import { CalendarPlus, CalendarX, Check, Copy, Film, MessageSquare, Pencil, Repeat, UserPlus, Video } from 'lucide-react';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { ChatLines } from '@/components/meeting/ChatLines';
import { GuestAccessOf } from '@/components/meeting/GuestAccess';
import { messageOf, PLAIN, PRIMARY } from '@/components/meeting/parts';
import { loadMeetings } from '@/hooks/useMeetingList';
import { describeRepeat, eventAddress, formatMinutes, skipMeeting, type Occurrence } from '@/lib/calendar';
import { copyText } from '@/lib/enrollment';
import { deleteMeeting, fetchMessages, formatMeetingTime, invitation, type ChatMessage, type Meeting } from '@/lib/meetings';
import { useAppStore } from '@/store';

export function CopyInvitation({ meeting }: { meeting: Meeting }) {
  const secureUrl = useAppStore((s) => s.meetingList?.secureUrl ?? '');
  const addNotification = useAppStore((s) => s.addNotification);
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    const text = invitation(meeting, secureUrl, describeRepeat(meeting.plan));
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

/** What the rows of a list need to know, and whom they tell. */
export interface RowActions {
  now: number;
  onChanged: () => void;
  onError: (message: string) => void;
  onEdit: (meeting: Meeting) => void;
}

/** A meeting with what can be done with it. `occurrence`: one time of it, chosen in the calendar. */
export function MeetingRow({ meeting, occurrence, now, onChanged, onError, onEdit }: { meeting: Meeting; occurrence?: Occurrence } & RowActions) {
  const setMeetingId = useAppStore((s) => s.setMeetingId);
  const setActiveView = useAppStore((s) => s.setActiveView);
  const openId = useAppStore((s) => s.meetingId);
  const me = useAppStore((s) => s.auth.user?.id);
  const [chat, setChat] = useState<ChatMessage[] | null>(null);
  const [guests, setGuests] = useState(false);
  const [busy, setBusy] = useState(false);
  const secureUrl = useAppStore((s) => s.meetingList?.secureUrl ?? '');

  const addNotification = useAppStore((s) => s.addNotification);

  const live = meeting.people > 0 && !meeting.endedAt;
  const planned = !meeting.plan?.repeat && meeting.startsAt && Date.parse(meeting.startsAt) > now;
  const time = occurrence?.startsAt.toISOString() ?? meeting.startsAt ?? meeting.createdAt;
  const repeats = describeRepeat(meeting.plan);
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

  const act = async (change: () => Promise<unknown>) => {
    setBusy(true);
    try {
      await change();
      onChanged();
    } catch (error) {
      onError(messageOf(error));
      setBusy(false);
    }
  };

  const skip = (startsAt: string) =>
    act(async () => {
      await skipMeeting(meeting.id, startsAt, true);
      addNotification({
        type: 'info',
        title: 'Bir gün iptal edildi',
        message: `${meeting.title}, ${formatMeetingTime(startsAt)}`,
        action: {
          label: 'Geri al',
          onClick: () => void skipMeeting(meeting.id, startsAt, false).then(loadMeetings, (e: unknown) => onError(messageOf(e))),
        },
      });
    });

  const addToCalendar = async () => {
    setBusy(true);
    try {
      window.location.assign(await eventAddress(meeting));
    } catch (error) {
      onError(messageOf(error));
    }
    setBusy(false);
  };

  return (
    <div className="space-y-3 p-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="min-w-0">
          <p className="break-words font-medium">{meeting.title}</p>
          <p className="text-sm text-muted-foreground">
            {live && <span className="text-green-700 dark:text-green-400">{meeting.people} kişi içeride · </span>}
            {meeting.waiting > 0 && <span className="text-yellow-700 dark:text-yellow-400">{meeting.waiting} misafir kapıda bekliyor · </span>}
            {meeting.recording && <span className="text-red-700 dark:text-red-400">Kaydediliyor · </span>}
            {formatMeetingTime(time)}
            {meeting.endedAt && ', bitti'}
            {meeting.plan && !meeting.endedAt && ` · ${formatMinutes(meeting.plan.minutes)}`}
            {' · '}
            {meeting.hostName}
          </p>
          {repeats && (
            <p className="flex items-center gap-1.5 text-sm text-muted-foreground">
              <Repeat className="h-3.5 w-3.5 shrink-0" /> {repeats}
            </p>
          )}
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
          {!meeting.endedAt && meeting.isHost && (
            <button
              type="button"
              onClick={() => setGuests(!guests)}
              className={PLAIN}
              aria-expanded={guests}
              aria-label={`${meeting.title}: misafir linki${meeting.guestLink ? ' (açık)' : ''}`}
              title="Hesabı olmayan kişiler için link"
            >
              <UserPlus className={`h-4 w-4 ${meeting.guestLink ? 'text-green-700 dark:text-green-400' : ''}`} />
              Misafir linki
            </button>
          )}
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
          {meeting.plan && !meeting.endedAt && (
            <button type="button" onClick={() => void addToCalendar()} disabled={busy} className={PLAIN} aria-label={`${meeting.title}: takvime ekle`} title="Telefonunuzun ya da bilgisayarınızın takvimine ekleyin">
              <CalendarPlus className="h-4 w-4" />
              Takvime ekle
            </button>
          )}
          {meeting.isHost && (meeting.plan || meeting.startsAt) && (
            <button type="button" onClick={() => onEdit(meeting)} className={PLAIN} aria-label={`${meeting.title}: düzenle`}>
              <Pencil className="h-4 w-4" />
              Düzenle
            </button>
          )}
          {meeting.isHost && occurrence && repeats && occurrence.endsAt.getTime() > now && (
            <button type="button" onClick={() => void skip(occurrence.startsAt.toISOString())} disabled={busy} className={PLAIN}>
              <CalendarX className="h-4 w-4" />
              Yalnız bu günü iptal et
            </button>
          )}
          {meeting.isHost && (
            <ConfirmButton
              label="Sil"
              confirmLabel={repeats ? 'Evet, bütün günleriyle sil' : 'Evet, yazışmasıyla sil'}
              name={meeting.title}
              disabled={busy}
              onConfirm={() => void act(() => deleteMeeting(meeting.id))}
            />
          )}
        </div>
      </div>
      {guests && !meeting.endedAt && (
        <div className="rounded-lg border border-border p-3">
          <GuestAccessOf meeting={meeting} secureUrl={secureUrl} />
        </div>
      )}
      {chat && (
        <div className="max-h-96 overflow-y-auto rounded-lg border border-border p-3">
          {chat.length > 0 ? <ChatLines messages={chat} me={me} /> : <p className="text-sm text-muted-foreground">Bu toplantıda yazışma olmamış.</p>}
        </div>
      )}
    </div>
  );
}
