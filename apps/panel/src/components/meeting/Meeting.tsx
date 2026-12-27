'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { createLocalAudioTrack, createLocalVideoTrack, DisconnectReason, Room, ScreenSharePresets, VideoPresets } from 'livekit-client';
import { Loader2 } from 'lucide-react';
import { Lobby, type Entrance } from '@/components/meeting/Lobby';
import { MeetingRoom } from '@/components/meeting/MeetingRoom';
import { loadMeetings } from '@/hooks/useMeetingList';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { callMessage, callOverText, hangUp } from '@/lib/calls';
import { chatName } from '@/lib/chat';
import { deviceProblem, devicesAllowed, joinMeeting, MeetingError, meetingServerUrl } from '@/lib/meetings';
import { clamp } from '@/lib/utils';
import { useAppStore } from '@/store';
import { chatOf, useChatStore } from '@/store/chat';

/** What to say when the meeting, or the call, ended for this person without their asking. */
function goodbye(reason: DisconnectReason | undefined, call: boolean): { text: string; back: boolean } {
  switch (reason) {
    case DisconnectReason.ROOM_DELETED:
    case DisconnectReason.ROOM_CLOSED:
      return { text: call ? 'Arama bitti.' : 'Toplantı bitti.', back: false };
    case DisconnectReason.PARTICIPANT_REMOVED:
      return { text: call ? 'Aramayı başlatan kişi sizi çıkardı.' : 'Toplantıyı yöneten kişi sizi çıkardı.', back: false };
    case DisconnectReason.DUPLICATE_IDENTITY:
      return { text: `Bu ${call ? 'aramaya' : 'toplantıya'} başka bir sekmeden katıldınız.`, back: true };
    default:
      return { text: `${call ? 'Aramayla' : 'Toplantıyla'} bağlantı koptu.`, back: true };
  }
}

function closeTracks(entrance: Entrance) {
  entrance.microphone?.stop();
  entrance.camera?.stop();
}

const warn = (title: string, message: string) => useAppStore.getState().addNotification({ type: 'warning', title, message });

/** An open meeting or call: its lobby, then the room, over whatever else the panel shows. */
export default function Meeting({ id }: { id: string }) {
  const setMeetingId = useAppStore((s) => s.setMeetingId);
  const call = useAppStore((s) => s.meetingCall);
  const [joined, setJoined] = useState<{ room: Room; name: string; title: string; unheard: boolean } | null>(null);
  const [ended, setEnded] = useState<{ text: string; back: boolean } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const small = useAppStore((s) => s.meetingSmall);
  const setSmall = useAppStore((s) => s.setMeetingSmall);
  const area = useVisibleArea(!small);
  const drag = useDrag();

  // The conversation this call is in, until the call is over.
  const inCall = useRef<string | null>(null);
  useEffect(() => {
    inCall.current = ended ? null : call?.chatId ?? null;
  }, [ended, call]);

  // The room of this component, also while it is still being entered.
  const current = useRef<Room | null>(null);
  const open = useRef(true);
  useEffect(() => {
    open.current = true;
    return () => {
      open.current = false;
      void current.current?.disconnect();
      current.current = null;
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

  const join = async (entrance: Entrance): Promise<boolean> => {
    const { meetingPrefs } = useAppStore.getState();
    setBusy(true);
    setError('');
    const room = new Room({
      adaptiveStream: true, // asks for no more picture than a tile shows
      dynacast: true, // sends no size that nobody asks for
      // Half of a large screen, the usual smaller size, is stretched on a laptop: its text blurs.
      publishDefaults: { screenShareSimulcastLayers: [ScreenSharePresets.h360fps15, ScreenSharePresets.h720fps30] },
      audioCaptureDefaults: { deviceId: meetingPrefs.microphoneId },
      videoCaptureDefaults: { deviceId: meetingPrefs.cameraId },
      audioOutput: { deviceId: meetingPrefs.speakerId },
    });
    current.current = room;
    try {
      const { token } = await joinMeeting(id, entrance.name);
      if (open.current) await room.connect(meetingServerUrl(), token);
    } catch (err) {
      if (!open.current) closeTracks(entrance);
      else setError(err instanceof MeetingError ? err.message : 'Toplantı sunucusuna bağlanılamadı. Biraz sonra yeniden deneyin.');
      current.current = null;
      setBusy(false);
      return false;
    }
    if (!open.current) {
      closeTracks(entrance);
      void room.disconnect();
      return false;
    }

    room.once('disconnected', (reason) => {
      if (current.current !== room) return; // left on purpose
      current.current = null;
      setJoined(null);
      if (!call) setSmall(false);
      setEnded(goodbye(reason, !!call));
    });
    for (const [track, what] of [[entrance.microphone, 'Mikrofon'], [entrance.camera, 'Kamera']] as const) {
      if (!track) continue;
      room.localParticipant.publishTrack(track).catch((err: unknown) => {
        track.stop();
        warn(`${what} gönderilemiyor`, deviceProblem(err, what));
      });
    }
    // The lobby has shown whether the microphone is on; a call has nothing before it that could.
    setJoined({ room, name: entrance.name, title: entrance.title, unheard: !!call && !entrance.microphone });
    setBusy(false);
    return true;
  };

  const leave = () => {
    const room = current.current;
    current.current = null;
    void room?.disconnect();
    close();
  };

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
        <MeetingRoom id={id} room={joined.room} name={joined.name} title={joined.title} chatId={call?.chatId} unheard={joined.unheard} small={small} onSmall={setSmall} onLeave={leave} />
      ) : call && (over || ended?.back === false) ? (
        <CallOver text={over || ended!.text} onClose={close} />
      ) : ended ? (
        <div className="flex h-full flex-col items-center justify-center gap-6 p-4 text-center">
          <p className="text-xl" role="status">
            {ended.text}
          </p>
          <div className="flex flex-wrap justify-center gap-3">
            {ended.back && (
              <button type="button" onClick={() => setEnded(null)} className="rounded-lg bg-primary px-4 py-2 text-primary-foreground hover:bg-primary/90">
                Yeniden katıl
              </button>
            )}
            <button type="button" onClick={close} className="rounded-lg border border-border px-4 py-2 hover:bg-accent">
              Kapat
            </button>
          </div>
        </div>
      ) : call ? (
        <CallEntrance name={chat ? chatName(chat, me) : 'Arama'} video={call.video} error={error} onJoin={join} onClose={close} />
      ) : (
        <Lobby id={id} busy={busy} error={error} onJoin={join} onClose={close} />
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
    await onJoin({ name: '', title: name, microphone: microphone ?? undefined, camera: camera ?? undefined });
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
