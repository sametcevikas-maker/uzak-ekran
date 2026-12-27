'use client';

import { useCallback, useEffect, useState } from 'react';
import { Ended } from '@/components/meeting/Ended';
import { goodbye, type Goodbye } from '@/components/meeting/goodbye';
import { Lobby } from '@/components/meeting/Lobby';
import { MeetingRoom } from '@/components/meeting/MeetingRoom';
import { NoticeLink } from '@/components/NoticeLink';
import { useEnterRoom } from '@/hooks/useEnterRoom';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { guestLink, lookAtDoor, waitAtDoor, type Pass } from '@/lib/guests';
import { enterAsGuest, formatMeetingTime, joinMeeting, MeetingError } from '@/lib/meetings';
import { signUpState } from '@/lib/signup';

const WAITING = 'Toplantıyı yöneten kişinin sizi içeri alması bekleniyor. Bu sayfayı açık tutun.';
const NOT_STARTED = 'Toplantı henüz başlamadı. Başlayınca içeri alınmanız istenecek; bu sayfayı açık tutun.';

/** A meeting for somebody without an account: the lobby, where they also wait to be let in, and then the room. */
export default function GuestMeeting() {
  const [link] = useState(() => window.location.hash.slice(1));
  const [pass, setPass] = useState<Pass | null>(null);
  const [waiting, setWaiting] = useState('');
  const [ended, setEnded] = useState<Goodbye | null>(null);
  const [notice, setNotice] = useState(false);
  const area = useVisibleArea(true);

  useEffect(() => {
    // Another link in the same tab changes only what is behind the #.
    const reload = () => window.location.reload();
    window.addEventListener('hashchange', reload);
    void signUpState().then((offers) => setNotice(offers.notice));
    return () => {
      window.removeEventListener('hashchange', reload);
      enterAsGuest(null);
    };
  }, []);

  const look = useCallback(async () => {
    const door = await lookAtDoor(link);
    if (door.ended) throw new MeetingError('Bu toplantı bitti.', 'ended', 410);
    const when = door.started ? 'Toplantı sürüyor' : door.startsAt ? formatMeetingTime(door.startsAt) : 'Henüz başlamadı';
    return { title: door.title, details: `${when}, yöneten ${door.hostName}`, recording: door.recording, name: '', secureLink: door.secureUrl && guestLink(link, door.secureUrl) };
  }, [link]);

  const { joined, busy, error, join, leave, cancel } = useEnterRoom(
    async (name, signal) => {
      try {
        const mine = await waitAtDoor(link, name, signal, (started) => setWaiting(started ? WAITING : NOT_STARTED));
        setPass(mine);
        return (await joinMeeting(mine.meeting, name)).token;
      } finally {
        setWaiting('');
      }
    },
    (reason) => setEnded(goodbye(reason, false)),
  );

  return (
    <main
      className="dark fixed inset-x-0 top-0 app-height bg-background text-foreground"
      style={area?.keyboard ? { top: area.top, height: area.height } : undefined}
    >
      {joined && pass ? (
        <MeetingRoom
          id={pass.meeting}
          room={joined.room}
          name={joined.name}
          title={joined.title}
          guest={pass.id}
          unheard={false}
          small={false}
          onLeave={() => {
            leave();
            setEnded({ text: 'Toplantıdan ayrıldınız.', back: true });
          }}
        />
      ) : ended ? (
        <Ended text={ended.text} onBack={ended.back ? () => setEnded(null) : undefined} />
      ) : (
        <Lobby look={look} busy={busy} error={error} waiting={waiting} onJoin={join} onCancel={cancel}>
          {notice && (
            <p className="text-center text-xs text-muted-foreground">
              <NoticeLink />
            </p>
          )}
        </Lobby>
      )}
    </main>
  );
}
