'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { DisconnectReason, Room } from 'livekit-client';
import { Lobby, type Entrance } from '@/components/meeting/Lobby';
import { MeetingRoom } from '@/components/meeting/MeetingRoom';
import { loadMeetings } from '@/hooks/useMeetingList';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { deviceProblem, joinMeeting, MeetingError, meetingServerUrl } from '@/lib/meetings';
import { clamp } from '@/lib/utils';
import { useAppStore } from '@/store';

/** What to say when the meeting ended for this person without their asking. */
function goodbye(reason?: DisconnectReason): { text: string; back: boolean } {
  switch (reason) {
    case DisconnectReason.ROOM_DELETED:
    case DisconnectReason.ROOM_CLOSED:
      return { text: 'Toplantı bitti.', back: false };
    case DisconnectReason.PARTICIPANT_REMOVED:
      return { text: 'Toplantıyı yöneten kişi sizi çıkardı.', back: false };
    case DisconnectReason.DUPLICATE_IDENTITY:
      return { text: 'Bu toplantıya başka bir sekmeden katıldınız.', back: true };
    default:
      return { text: 'Toplantıyla bağlantı koptu.', back: true };
  }
}

function closeTracks(entrance: Entrance) {
  entrance.microphone?.stop();
  entrance.camera?.stop();
}

/** An open meeting: its lobby, then the room, over whatever else the panel shows. */
export default function Meeting({ id }: { id: string }) {
  const setMeetingId = useAppStore((s) => s.setMeetingId);
  const [joined, setJoined] = useState<{ room: Room; name: string; title: string } | null>(null);
  const [ended, setEnded] = useState<{ text: string; back: boolean } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [small, setSmall] = useState(false);
  const area = useVisibleArea(!small);
  const drag = useDrag();

  // The room of this component, also while it is still being entered.
  const current = useRef<Room | null>(null);
  const open = useRef(true);
  useEffect(() => {
    open.current = true;
    return () => {
      open.current = false;
      void current.current?.disconnect();
      current.current = null;
    };
  }, []);

  const close = useCallback(() => {
    setMeetingId(null);
    // The server needs a moment to notice who left.
    setTimeout(() => void loadMeetings(), 1500);
  }, [setMeetingId]);

  const join = async (entrance: Entrance): Promise<boolean> => {
    const { meetingPrefs, addNotification } = useAppStore.getState();
    setBusy(true);
    setError('');
    const room = new Room({
      adaptiveStream: true, // asks for no more picture than a tile shows
      dynacast: true, // sends no size that nobody asks for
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
      setSmall(false);
      setEnded(goodbye(reason));
    });
    for (const [track, what] of [[entrance.microphone, 'Mikrofon'], [entrance.camera, 'Kamera']] as const) {
      if (!track) continue;
      room.localParticipant.publishTrack(track).catch((err: unknown) => {
        track.stop();
        addNotification({ type: 'warning', title: `${what} gönderilemiyor`, message: deviceProblem(err, what) });
      });
    }
    setJoined({ room, name: entrance.name, title: entrance.title });
    setBusy(false);
    return true;
  };

  const leave = () => {
    const room = current.current;
    current.current = null;
    void room?.disconnect();
    close();
  };

  return (
    <div
      ref={drag.ref}
      role="dialog"
      aria-modal={!small}
      aria-label="Toplantı"
      className={`dark fixed z-50 bg-background text-foreground ${
        small ? 'right-4 top-20 w-72 touch-none overflow-hidden rounded-xl border border-border shadow-2xl compact:right-2 compact:top-16 compact:w-44' : 'inset-x-0 top-0 app-height'
      }`}
      style={small ? { transform: `translate(${drag.x}px, ${drag.y}px)` } : area?.keyboard ? { top: area.top, height: area.height } : undefined}
      onPointerDown={small ? drag.start : undefined}
    >
      {joined ? (
        <MeetingRoom id={id} room={joined.room} name={joined.name} title={joined.title} small={small} onSmall={setSmall} onLeave={leave} />
      ) : ended ? (
        <div className="flex h-full flex-col items-center justify-center gap-6 p-4 text-center">
          <p className="text-xl" role="status">
            {ended.text}
          </p>
          <div className="flex gap-3">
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
      ) : (
        <Lobby id={id} busy={busy} error={error} onJoin={join} onClose={close} />
      )}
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
