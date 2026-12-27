'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { createLocalAudioTrack, createLocalVideoTrack, VideoPresets } from 'livekit-client';
import { Loader2 } from 'lucide-react';
import { goodbye, type Goodbye } from '@/components/meeting/goodbye';
import { Ended } from '@/components/meeting/Ended';
import { Lobby } from '@/components/meeting/Lobby';
import { MeetingRoom } from '@/components/meeting/MeetingRoom';
import { closeTracks, useEnterRoom, warn, type Entrance } from '@/hooks/useEnterRoom';
import { loadMeetings } from '@/hooks/useMeetingList';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { callMessage, callOverText, hangUp } from '@/lib/calls';
import { chatName } from '@/lib/chat';
import { deviceProblem, devicesAllowed, fetchMeeting, formatMeetingTime, joinMeeting, meetingLink } from '@/lib/meetings';
import { clamp } from '@/lib/utils';
import { useAppStore } from '@/store';
import { chatOf, useChatStore } from '@/store/chat';

/** What an account sees of a meeting before going in. */
async function look(id: string) {
  const { meeting, name, secureUrl } = await fetchMeeting(id);
  const when = meeting.people > 0 ? `${meeting.people} kişi içeride` : meeting.startsAt && !meeting.endedAt ? formatMeetingTime(meeting.startsAt) : 'Henüz kimse yok';
  return { title: meeting.title, details: `${when}, yöneten ${meeting.hostName}`, recording: meeting.recording, name, secureLink: secureUrl && meetingLink(id, secureUrl) };
}

/** An open meeting or call: its lobby, then the room, over whatever else the panel shows. */
export default function Meeting({ id }: { id: string }) {
  const setMeetingId = useAppStore((s) => s.setMeetingId);
  const call = useAppStore((s) => s.meetingCall);
  const [ended, setEnded] = useState<Goodbye | null>(null);
  const small = useAppStore((s) => s.meetingSmall);
  const setSmall = useAppStore((s) => s.setMeetingSmall);
  const area = useVisibleArea(!small);
  const drag = useDrag();

  // The conversation this call is in, until the call is over.
  const inCall = useRef<string | null>(null);
  useEffect(() => {
    inCall.current = ended ? null : call?.chatId ?? null;
  }, [ended, call]);

  const open = useRef(true);
  useEffect(() => {
    open.current = true;
    return () => {
      open.current = false;
      // Whoever closes a call hangs up; not React when it only tries this effect twice.
      setTimeout(() => {
        if (!open.current && inCall.current) hangUp(inCall.current, id);
      });
    };
  }, [id]);

  const close = useCallback(() => {
    setMeetingId(null);
    // The server needs a moment to notice who left.
    setTimeout(() => void loadMeetings(), 1500);
  }, [setMeetingId]);

  const { joined, busy, error, join, leave } = useEnterRoom(
    async (name) => (await joinMeeting(id, name)).token,
    (reason) => {
      if (!call) setSmall(false);
      setEnded(goodbye(reason, !!call));
    },
  );
  const lookHere = useCallback(() => look(id), [id]);

  // Somebody may decline, or give up, before this browser is even in the room.
  const me = useAppStore((s) => s.auth.user?.id);
  const chat = useChatStore((s) => chatOf(s, call?.chatId ?? null));
  const over = useChatStore((s) => (call ? callOverText(callMessage(call.chatId, id)(s), chat, me) : ''));

  return (
    <div
      ref={drag.ref}
      role="dialog"
      aria-modal={!small}
      aria-label={call ? 'Arama' : 'Toplantı'}
      className={`dark fixed z-50 bg-background text-foreground ${
        small ? 'right-4 top-20 w-72 touch-none overflow-hidden rounded-xl border border-border shadow-2xl compact:right-2 compact:top-16 compact:w-44' : 'inset-x-0 top-0 app-height'
      }`}
      style={small ? { transform: `translate(${drag.x}px, ${drag.y}px)` } : area?.keyboard ? { top: area.top, height: area.height } : undefined}
      onPointerDown={small ? drag.start : undefined}
    >
      {joined ? (
        <MeetingRoom
          id={id}
          room={joined.room}
          name={joined.name}
          title={joined.title}
          chatId={call?.chatId}
          // A lobby has shown whether the microphone is on; a call has nothing before it that could.
          unheard={!!call && joined.silent}
          small={small}
          onSmall={setSmall}
          onLeave={() => {
            leave();
            close();
          }}
        />
      ) : call && (over || ended?.back === false) ? (
        <CallOver text={over || ended!.text} onClose={close} />
      ) : ended ? (
        <Ended text={ended.text} onBack={ended.back ? () => setEnded(null) : undefined} onClose={close} />
      ) : call ? (
        <CallEntrance name={chat ? chatName(chat, me) : 'Arama'} video={call.video} error={error} onJoin={join} onClose={close} />
      ) : (
        <Lobby look={lookHere} busy={busy} error={error} onJoin={join} onClose={close} />
      )}
    </div>
  );
}

/** Goes into a call without a lobby: whoever calls or answers has said that they want to talk. */
function CallEntrance({ name, video, error, onJoin, onClose }: { name: string; video: boolean; error: string; onJoin: (entrance: Entrance) => Promise<boolean>; onClose: () => void }) {
  const enter = useRef(async () => {
    const { microphoneId, cameraId } = useAppStore.getState().meetingPrefs;
    const allowed = devicesAllowed();
    // One that does not open is no reason not to talk.
    const [microphone, camera] = await Promise.all([
      allowed ? createLocalAudioTrack({ deviceId: microphoneId }).catch((e: unknown) => void warn('Mikrofon', deviceProblem(e, 'Mikrofon'))) : undefined,
      allowed && video ? createLocalVideoTrack({ deviceId: cameraId, resolution: VideoPresets.h720.resolution }).catch((e: unknown) => void warn('Kamera', deviceProblem(e, 'Kamera'))) : undefined,
    ]);
    const tracks = { microphone: microphone ?? undefined, camera: camera ?? undefined };
    if (!(await onJoin({ name: '', title: name, take: () => tracks }))) closeTracks(tracks);
  });
  const started = useRef(false);
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    void enter.current();
  }, []);

  return (
    <div className="flex h-full flex-col items-center justify-center gap-6 p-4 text-center">
      <p className="text-2xl font-semibold">{name}</p>
      {error ? (
        <p role="alert" className="text-red-400">
          {error}
        </p>
      ) : (
        <p role="status" className="flex items-center gap-2 text-muted-foreground">
          <Loader2 className="h-5 w-5 animate-spin" /> Bağlanılıyor…
        </p>
      )}
      <button type="button" onClick={onClose} className="rounded-lg border border-border px-4 py-2 hover:bg-accent">
        {error ? 'Kapat' : 'Vazgeç'}
      </button>
    </div>
  );
}

const CALL_OVER_MS = 3000;

function CallOver({ text, onClose }: { text: string; onClose: () => void }) {
  useEffect(() => {
    const timer = setTimeout(onClose, CALL_OVER_MS);
    return () => clearTimeout(timer);
  }, [onClose]);
  return (
    <div className="flex h-full flex-col items-center justify-center gap-6 p-4 text-center">
      <p className="text-xl" role="status">
        {text}
      </p>
      <button type="button" onClick={onClose} className="rounded-lg border border-border px-4 py-2 hover:bg-accent">
        Kapat
      </button>
    </div>
  );
}

/** Moves the small window with the mouse or a finger, and keeps it on the page. */
function useDrag() {
  const ref = useRef<HTMLDivElement>(null);
  const [moved, setMoved] = useState({ x: 0, y: 0 });

  const start = (down: React.PointerEvent) => {
    const box = ref.current?.getBoundingClientRect();
    if (!box || (down.target as Element).closest('button')) return;
    down.preventDefault();
    const move = (e: PointerEvent) => {
      const left = clamp(box.left + e.clientX - down.clientX, 0, window.innerWidth - box.width);
      const top = clamp(box.top + e.clientY - down.clientY, 0, window.innerHeight - box.height);
      setMoved({ x: moved.x + left - box.left, y: moved.y + top - box.top });
    };
    const stop = () => {
      window.removeEventListener('pointermove', move);
      window.removeEventListener('pointerup', stop);
      window.removeEventListener('pointercancel', stop);
    };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', stop);
    window.addEventListener('pointercancel', stop);
  };
  return { ref, ...moved, start };
}
