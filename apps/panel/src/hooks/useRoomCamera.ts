'use client';

import { useRef, useState } from 'react';
import { createLocalVideoTrack, Track, VideoPresets, type Room } from 'livekit-client';
import { blurFailed, blurSupported, blurWanted, isBlurred, setBlur } from '@/lib/backgroundBlur';
import { useAppStore } from '@/store';

/** The camera of somebody in a room, and whether its background is blurred. */
export function useRoomCamera(room: Room) {
  const blur = useAppStore((s) => !!s.meetingPrefs.blur) && blurSupported();
  const setPrefs = useAppStore((s) => s.setMeetingPrefs);
  const [busy, setBusy] = useState(false);
  // One thing at a time: a second tap while a camera opens would open a second one.
  const working = useRef(false);

  const alone = async (job: () => Promise<unknown>) => {
    if (working.current) return;
    working.current = true;
    setBusy(true);
    try {
      await job();
    } finally {
      working.current = false;
      setBusy(false);
    }
  };

  const publication = () => room.localParticipant.getTrackPublication(Track.Source.Camera);

  /** Rejects when the camera itself does not open. */
  const turn = (on: boolean) =>
    alone(async () => {
      const me = room.localParticipant;
      if (!on) return me.setCameraEnabled(false);
      const track = publication()?.videoTrack;
      const wanted = blurWanted();
      // The one that is there brings its blur, or the lack of it, back with it.
      if (track ? isBlurred(track) === wanted : !wanted) return me.setCameraEnabled(true);
      // A new one: nothing may go out before it is blurred.
      if (track) await me.unpublishTrack(track);
      const { cameraId } = useAppStore.getState().meetingPrefs;
      const fresh = await createLocalVideoTrack({ deviceId: room.getActiveDevice('videoinput') ?? cameraId, resolution: VideoPresets.h720.resolution });
      try {
        if (wanted) {
          try {
            await setBlur(fresh, true);
          } catch {
            fresh.stop();
            return blurFailed('Bu yüzden kameranız açılmadı. Yeniden açarsanız arka planınız net görünür.');
          }
        }
        // Left while it was opening.
        if (room.state === 'disconnected') return fresh.stop();
        await me.publishTrack(fresh);
      } catch (error) {
        fresh.stop();
        throw error;
      }
    });

  const chooseBlur = (on: boolean) =>
    alone(async () => {
      setPrefs({ blur: on });
      const track = publication()?.videoTrack;
      // While the camera is off this only says how it comes on again.
      if (!track || !room.localParticipant.isCameraEnabled) return;
      try {
        await setBlur(track, on);
      } catch {
        if (on) blurFailed('Arka planınız net görünmeye devam ediyor.');
      }
    });

  return { blur, busy, turn, chooseBlur };
}
