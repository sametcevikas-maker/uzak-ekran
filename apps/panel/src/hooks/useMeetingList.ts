'use client';

import { useEffect } from 'react';
import { fetchMeetings, formatMeetingTime, type Meeting } from '@/lib/meetings';
import { notifyOutside } from '@/lib/outside';
import { useAppStore } from '@/store';

const POLL_MS = 10_000;
/** A planned meeting is announced this long before its time. */
const REMIND_MS = 5 * 60_000;

/** One that repeats is announced each time. */
const timeOf = (m: Meeting) => `${m.id} ${m.startsAt}`;

/** Meetings to announce now: ones that somebody entered since `before`, planned ones about to start, and ones with new guests at the door. */
export function meetingsToAnnounce(before: Meeting[], now: Meeting[], time: number, reminded: Set<string>) {
  const known = new Map(before.map((m) => [m.id, m]));
  const started = now.filter((m) => m.people > 0 && !m.endedAt && !known.get(m.id)?.people);
  const soon = now.filter((m) => {
    if (!m.startsAt || m.endedAt || m.people > 0 || reminded.has(timeOf(m))) return false;
    const left = Date.parse(m.startsAt) - time;
    return left > 0 && left <= REMIND_MS;
  });
  const knocking = now.filter((m) => m.waiting > (known.get(m.id)?.waiting ?? 0));
  return { started, soon, knocking };
}

const reminded = new Set<string>();

/** Reads the list once. */
export async function loadMeetings(): Promise<void> {
  const user = useAppStore.getState().auth.user?.id;
  try {
    const list = await fetchMeetings();
    const state = useAppStore.getState();
    if (!state.auth.authenticated || state.auth.user?.id !== user) return; // somebody else signed in meanwhile
    const before = state.meetingList;
    state.setMeetingList(list);
    if (!before) return;

    const { started, soon, knocking } = meetingsToAnnounce(before.meetings, list.meetings, Date.now(), reminded);
    const announce = (m: Meeting, title: string, message: string) => {
      if (state.meetingId === m.id) return;
      const join = () => useAppStore.getState().setMeetingId(m.id);
      state.addNotification({ type: 'info', title, message, action: { label: 'Katıl', onClick: join } });
      notifyOutside(`meeting-${m.id}`, title, message, join);
    };
    started.forEach((m) => announce(m, 'Toplantı başladı', `${m.title} (${m.hostName})`));
    knocking.forEach((m) => announce(m, 'Misafir bekliyor', `${m.title}: ${m.waiting} kişi içeri alınmayı bekliyor.`));
    soon.forEach((m) => {
      reminded.add(timeOf(m));
      announce(m, 'Toplantı birazdan başlıyor', `${m.title}, ${formatMeetingTime(m.startsAt!)}`);
    });
  } catch (err) {
    useAppStore.getState().setMeetingListError(err instanceof Error ? err.message : 'Toplantılar alınamadı.');
  }
}

/** Keeps the store's meetings fresh while signed in, and says when one starts. */
export function useMeetingList() {
  const authenticated = useAppStore((s) => s.auth.authenticated);

  useEffect(() => {
    if (!authenticated) return;
    void loadMeetings();
    const timer = setInterval(() => void loadMeetings(), POLL_MS);
    return () => clearInterval(timer);
  }, [authenticated]);
}
