'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import type { Room } from 'livekit-client';
import { endNotice, fetchMeetingRecordings, switchRecording } from '@/lib/meetingRecordings';
import { useAppStore } from '@/store';

/** The switch is followed by news from the room; when that does not come, it can be pressed again. */
const NEWS_MS = 10_000;

/** Whether the room is being recorded, which LiveKit tells everybody in it, and the switch for it. */
export function useMeetingRecording(room: Room, id: string, mayRecord: boolean) {
  const on = room.isRecording;
  const addNotification = useAppStore((s) => s.addNotification);
  const [busy, setBusy] = useState(false);
  const [told, setTold] = useState(false);
  /** This person has started it, and so knows of it. */
  const mine = useRef(false);

  useEffect(() => {
    setBusy(false);
    if (!on) return;
    return () => {
      mine.current = false;
      setTold(false);
    };
  }, [on]);

  useEffect(() => {
    if (!busy) return;
    const timer = setTimeout(() => setBusy(false), NEWS_MS);
    return () => clearTimeout(timer);
  }, [busy]);

  // It can end by itself, for want of space for one.
  const before = useRef(on);
  useEffect(() => {
    const ended = before.current && !on;
    before.current = on;
    if (!ended || !mayRecord) return;
    fetchMeetingRecordings().then(
      (all) => {
        const last = all.find((r) => r.meetingId === id && r.end !== null);
        if (!last) return;
        const notice = endNotice(last.end);
        addNotification({
          type: notice ? 'warning' : 'success',
          title: notice ? 'Kayıt durdu' : 'Kayıt tamam',
          message: `${notice ? `${notice} ` : ''}Kayıtlar sayfasından izleyebilirsiniz.`,
        });
      },
      () => undefined, // it is on the page of the recordings, whatever became of it
    );
  }, [on, mayRecord, id, addNotification]);

  const toggle = useCallback(async () => {
    if (!on) mine.current = true;
    setBusy(true);
    try {
      await switchRecording(id, !on);
    } catch (error) {
      if (!on) mine.current = false;
      setBusy(false);
      addNotification({
        type: 'warning',
        title: on ? 'Kayıt durdurulamadı' : 'Kayıt başlatılamadı',
        message: error instanceof Error ? error.message : 'Bilinmeyen hata.',
      });
    }
  }, [on, id, addNotification]);

  return { on, busy, toggle, news: on && !told && !mine.current, dismiss: () => setTold(true) };
}
