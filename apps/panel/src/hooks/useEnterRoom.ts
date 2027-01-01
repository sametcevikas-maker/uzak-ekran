'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { Room, ScreenSharePresets, type DisconnectReason, type LocalAudioTrack, type LocalVideoTrack } from 'livekit-client';
import { blurFailed, blurWanted, setBlur } from '@/lib/backgroundBlur';
import { deviceProblem, MeetingError, meetingServerUrl } from '@/lib/meetings';
import { useAppStore } from '@/store';

/** What a person comes in with. A track that is missing was switched off. */
export interface Tracks {
  microphone?: LocalAudioTrack;
  camera?: LocalVideoTrack;
}

export interface Entrance {
  name: string;
  /** What the meeting is called. */
  title: string;
  /** Hands the devices over; called once the way in is open, which can take a while. */
  take: () => Tracks;
}

export interface Joined {
  room: Room;
  name: string;
  title: string;
  /** Came in with the microphone off. */
  silent: boolean;
}

export function closeTracks({ microphone, camera }: Tracks) {
  microphone?.stop();
  camera?.stop();
}

export const warn = (title: string, message: string) => useAppStore.getState().addNotification({ type: 'warning', title, message });

/**
 * The way from a lobby into a room and out of it. `ticket` gets what LiveKit
 * lets this browser in with. `onDropped`: it ended without this person's asking.
 */
export function useEnterRoom(ticket: (name: string, signal: AbortSignal) => Promise<string>, onDropped: (reason: DisconnectReason | undefined) => void) {
  const [joined, setJoined] = useState<Joined | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const dropped = useRef(onDropped);
  dropped.current = onDropped;

  // The room of this component, also while it is still being entered.
  const current = useRef<Room | null>(null);
  const open = useRef(true);
  const asking = useRef<AbortController | null>(null);
  // A camera that is not sent yet: no room closes it.
  const preparing = useRef<LocalVideoTrack | null>(null);
  useEffect(() => {
    open.current = true;
    return () => {
      open.current = false;
      asking.current?.abort();
      preparing.current?.stop();
      void current.current?.disconnect();
      current.current = null;
    };
  }, []);

  const join = async ({ name, title, take }: Entrance): Promise<boolean> => {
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
    asking.current = new AbortController();
    try {
      const token = await ticket(name, asking.current.signal);
      if (open.current) await room.connect(meetingServerUrl(), token);
    } catch (err) {
      if (!open.current) closeTracks(take());
      else setError(err instanceof MeetingError ? err.message : 'Toplantı sunucusuna bağlanılamadı. Biraz sonra yeniden deneyin.');
      current.current = null;
      setBusy(false);
      return false;
    }
    const tracks = take();
    if (!open.current) {
      closeTracks(tracks);
      void room.disconnect();
      return false;
    }

    room.once('disconnected', (reason) => {
      if (current.current !== room) return; // left on purpose
      current.current = null;
      setJoined(null);
      dropped.current(reason);
    });
    // Nobody may see the room behind this person, so the blur comes before the camera is sent.
    if (tracks.camera && blurWanted()) {
      preparing.current = tracks.camera;
      try {
        await setBlur(tracks.camera, true);
      } catch {
        tracks.camera.stop();
        tracks.camera = undefined;
        if (open.current) blurFailed('Bu yüzden kameranız açılmadı. Açarsanız arka planınız net görünür.');
      }
      preparing.current = null;
      if (!open.current || current.current !== room) {
        closeTracks(tracks);
        setBusy(false);
        return false;
      }
    }
    for (const [track, what] of [[tracks.microphone, 'Mikrofon'], [tracks.camera, 'Kamera']] as const) {
      if (!track) continue;
      room.localParticipant.publishTrack(track).catch((err: unknown) => {
        track.stop();
        warn(`${what} gönderilemiyor`, deviceProblem(err, what));
      });
    }
    setJoined({ room, name, title, silent: !tracks.microphone });
    setBusy(false);
    return true;
  };

  const leave = useCallback(() => {
    const room = current.current;
    current.current = null;
    setJoined(null);
    void room?.disconnect();
  }, []);

  return {
    joined,
    busy,
    error,
    join,
    leave,
    /** Gives up asking for a way in. */
    cancel: () => asking.current?.abort(),
  };
}
