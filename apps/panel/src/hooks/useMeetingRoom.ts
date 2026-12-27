'use client';

import { useCallback, useEffect, useReducer, useRef, useState } from 'react';
import { RoomEvent, type Participant, type Room } from 'livekit-client';
import { fetchMessages, mergeMessages, parseChatPacket, sendMessage, type ChatMessage } from '@/lib/meetings';

const CHANGES = [
  RoomEvent.ParticipantConnected,
  RoomEvent.ParticipantDisconnected,
  RoomEvent.TrackPublished,
  RoomEvent.TrackUnpublished,
  RoomEvent.TrackSubscribed,
  RoomEvent.TrackUnsubscribed,
  RoomEvent.TrackMuted,
  RoomEvent.TrackUnmuted,
  RoomEvent.LocalTrackPublished,
  RoomEvent.LocalTrackUnpublished,
  RoomEvent.ActiveSpeakersChanged,
  RoomEvent.ParticipantNameChanged,
  RoomEvent.ParticipantMetadataChanged,
  RoomEvent.ParticipantAttributesChanged,
  RoomEvent.ConnectionQualityChanged,
  RoomEvent.ConnectionStateChanged,
  RoomEvent.AudioPlaybackStatusChanged,
  RoomEvent.ActiveDeviceChanged,
  RoomEvent.RecordingStatusChanged,
] as const;

/** Renders again whenever something in the room changes. The room itself holds the state. */
export function useRoomChanges(room: Room) {
  const [, changed] = useReducer((n: number) => n + 1, 0);
  useEffect(() => {
    for (const event of CHANGES) room.on(event, changed);
    changed(); // for what happened before
    return () => {
      for (const event of CHANGES) room.off(event, changed);
    };
  }, [room]);
}

/** The meeting's chat, with what was written before this person came in. No id: a call, which has none. */
export function useMeetingChat(room: Room, id: string | null, name: string) {
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [error, setError] = useState('');
  // The last message from before this person came in; null until that is known.
  const [arrival, setArrival] = useState<number | null>(null);

  useEffect(() => {
    if (!id) return;
    let gone = false;
    const add = (added: ChatMessage[]) => {
      if (!gone) setMessages((known) => mergeMessages(known, added));
    };
    const load = () =>
      fetchMessages(id).then(
        (found) => {
          add(found);
          if (!gone) setArrival((known) => known ?? found[found.length - 1]?.id ?? 0);
        },
        (err: unknown) => {
          if (!gone) setError(err instanceof Error ? err.message : 'Yazışma alınamadı.');
        },
      );
    // Anybody in the room can send data. Only what no participant sent is from
    // the server, and only the server knows who wrote a message.
    const onData = (payload: Uint8Array, sender?: Participant, _kind?: unknown, topic?: string, _encryption?: unknown, senderIdentity?: string) => {
      if (topic !== 'chat' || sender || senderIdentity) return;
      const message = parseChatPacket(payload);
      if (message) add([message]);
    };
    void load();
    room.on(RoomEvent.DataReceived, onData);
    room.on(RoomEvent.Reconnected, load); // some may have been missed
    return () => {
      gone = true;
      room.off(RoomEvent.DataReceived, onData);
      room.off(RoomEvent.Reconnected, load);
    };
  }, [room, id]);

  const send = useCallback(
    async (text: string): Promise<boolean> => {
      if (!id) return false;
      setError('');
      try {
        const sent = await sendMessage(id, name, text);
        setMessages((known) => mergeMessages(known, [sent]));
        return true;
      } catch (err) {
        setError(err instanceof Error ? err.message : 'Mesaj gönderilemedi.');
        return false;
      }
    },
    [id, name],
  );

  return { messages, arrival, error, send };
}

export const REACTIONS = ['👍', '❤️', '😂', '👏', '🎉', '😮'];
const REACTION_TOPIC = 'reaction';
const REACTION_MS = 4000;

/** Emojis that show for a few seconds on the tile of whoever sent them. */
export function useReactions(room: Room) {
  const [shown, setShown] = useState<Record<string, { emoji: string; key: number }>>({});
  const next = useRef(0);

  const show = useCallback((identity: string, emoji: string) => {
    const key = ++next.current;
    setShown((all) => ({ ...all, [identity]: { emoji, key } }));
    setTimeout(
      () =>
        setShown((all) => {
          if (all[identity]?.key !== key) return all;
          const { [identity]: _over, ...rest } = all;
          return rest;
        }),
      REACTION_MS,
    );
  }, []);

  useEffect(() => {
    const onData = (payload: Uint8Array, sender?: Participant, _kind?: unknown, topic?: string) => {
      if (topic !== REACTION_TOPIC || !sender) return;
      const emoji = new TextDecoder().decode(payload);
      if (REACTIONS.includes(emoji)) show(sender.identity, emoji);
    };
    room.on(RoomEvent.DataReceived, onData);
    return () => {
      room.off(RoomEvent.DataReceived, onData);
    };
  }, [room, show]);

  const react = useCallback(
    (emoji: string) => {
      show(room.localParticipant.identity, emoji);
      room.localParticipant.publishData(new TextEncoder().encode(emoji), { reliable: true, topic: REACTION_TOPIC }).catch(() => undefined);
    },
    [room, show],
  );

  return { shown, react };
}

/** Keeps a phone's screen on: it would stop the camera when it goes dark. */
export function useScreenOn() {
  useEffect(() => {
    let lock: WakeLockSentinel | null = null;
    let gone = false;
    const ask = async () => {
      if (document.visibilityState !== 'visible') return;
      try {
        lock = (await navigator.wakeLock?.request('screen')) ?? null;
        if (gone) void lock?.release();
      } catch {
        // battery saver, or not allowed here
      }
    };
    void ask();
    document.addEventListener('visibilitychange', ask); // the browser drops it when the page is hidden
    return () => {
      gone = true;
      document.removeEventListener('visibilitychange', ask);
      void lock?.release();
    };
  }, []);
}
