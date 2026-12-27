'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import type { Participant, Room } from 'livekit-client'; // not the client itself: the list of meetings uses this too
import { guestsPath, type Guests } from '@/lib/guests';
import { request } from '@/lib/meetings';
import { notifyOutside } from '@/lib/outside';

const GUESTS_TOPIC = 'guests';
/** Somebody who waits can also go away without a word. */
const REFRESH_MS = 15_000;

/** The guests of a meeting that this person runs. `room`: they are in it, and hear at once who knocks. */
export function useGuests(id: string | null, room?: Room) {
  const [guests, setGuests] = useState<Guests | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const known = useRef(new Set<string>());

  const take = useCallback((found: Guests) => {
    for (const guest of found.waiting) {
      if (!known.current.has(guest.id)) notifyOutside(`guest-${guest.id}`, 'Misafir bekliyor', `${guest.name} toplantıya girmek istiyor.`, () => undefined);
    }
    known.current = new Set(found.waiting.map((g) => g.id));
    setGuests(found);
    setError('');
  }, []);

  useEffect(() => {
    if (!id) return;
    let gone = false;
    const load = () =>
      request<Guests>('GET', guestsPath.of(id)).then(
        (found) => {
          if (!gone) take(found);
        },
        (err: unknown) => {
          if (!gone) setError(err instanceof Error ? err.message : 'Misafirler alınamadı.');
        },
      );
    void load();
    if (!room) {
      return () => {
        gone = true;
      };
    }
    // Only what no participant sent is from the server.
    const onData = (_payload: Uint8Array, sender?: Participant, _kind?: unknown, topic?: string, _encryption?: unknown, senderIdentity?: string) => {
      if (topic === GUESTS_TOPIC && !sender && !senderIdentity) void load();
    };
    const timer = setInterval(() => void load(), REFRESH_MS);
    room.on('dataReceived', onData);
    room.on('reconnected', load);
    return () => {
      gone = true;
      clearInterval(timer);
      room.off('dataReceived', onData);
      room.off('reconnected', load);
    };
  }, [id, room, take]);

  const change = useCallback(
    async (method: string, path: string, body: unknown) => {
      setBusy(true);
      try {
        take(await request<Guests>(method, path, body));
      } catch (err) {
        setError(err instanceof Error ? err.message : 'Yapılamadı.');
      }
      setBusy(false);
    },
    [take],
  );

  return {
    guests,
    error,
    busy,
    /** Opens the meeting to guests, or closes it to new ones. */
    open: (on: boolean, waits = true) => change('PUT', guestsPath.of(id ?? ''), { on, waits }),
    answer: (guest: string, admit: boolean) => change('POST', guestsPath.one(id ?? '', guest), { admit }),
  };
}

export type GuestList = ReturnType<typeof useGuests>;
