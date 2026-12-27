'use client';

import { useCallback, useEffect, useMemo, useRef, useState, type MutableRefObject } from 'react';
import { AudioPresets, DataPacket_Kind, RoomEvent, Track, type LocalTrackPublication, type Participant, type Room } from 'livekit-client';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useConnectComputer } from '@/hooks/useOpenComputer';
import {
  computerTrackName,
  CONTROL_TOPIC,
  encodeControl,
  INPUT_TOPIC,
  InputRelay,
  MeetingInput,
  parseControl,
  type ControlMessage,
  type PictureSize,
} from '@/lib/computerShare';
import { selectDisplayMessage } from '@/lib/displays';
import { FAST_MOVE_LABEL } from '@/lib/mouseMoves';
import type { InputPort } from '@/lib/remoteInput';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

/** What a person can do about using a shared computer. */
export interface ComputerControl {
  /** Whose mouse and keyboard the computer follows now; null for nobody's in the meeting. */
  controller: string | null;
  /** Asked, and not answered yet. */
  asking: boolean;
  /** Whoever shares the computer said no to the last question. */
  refused: boolean;
  ask: () => void;
  /** Gives control back, or takes the question back. */
  leave: () => void;
  /** Where this person's mouse and keys go; null unless they are in control. */
  port: InputPort | null;
  /** The element that shows this person the computer; positions are measured on it. */
  seen: MutableRefObject<HTMLVideoElement | null>;
}

/** Full-screen pictures of a desktop, with enough for text to be sharp while it scrolls. */
const PICTURE = { maxBitrate: 4_000_000, maxFramerate: 30 };
const SIZE_POLL_MS = 1000;
const HELLO_MS = 1000;

const say = (room: Room, message: ControlMessage, to?: string) =>
  room.localParticipant
    .publishData(encodeControl(message), { reliable: true, topic: CONTROL_TOPIC, destinationIdentities: to ? [to] : undefined })
    .catch((error: unknown) => console.warn('Could not reach the meeting about the shared computer', error));

/** The size of the picture a session receives now. */
async function receivedSize(pc: RTCPeerConnection | undefined): Promise<PictureSize | null> {
  const report = await pc?.getStats().catch(() => null);
  for (const stat of Array.from(report?.values() ?? []) as { type: string; kind?: string; frameWidth?: number; frameHeight?: number }[]) {
    if (stat.type === 'inbound-rtp' && stat.kind === 'video' && stat.frameWidth && stat.frameHeight) {
      return { width: stat.frameWidth, height: stat.frameHeight };
    }
  }
  return null;
}

/** Shows one of this account's computers to the meeting, and lets one person at a time use it. */
export function useComputerShare(room: Room) {
  const { connections, peerConnections, dataChannels, sendInput, setInMeeting } = useWebRTC();
  const connectComputer = useConnectComputer();
  const addNotification = useAppStore((s) => s.addNotification);
  const [computer, setComputer] = useState<Computer | null>(null);
  const [live, setLive] = useState(false);
  const [requests, setRequests] = useState<string[]>([]);
  const [controller, setController] = useState<string | null>(null);
  const me = room.localParticipant.identity;

  const id = computer?.id;
  // The provider makes this function anew each time; the session it is about stays the same.
  const inMeeting = useRef(setInMeeting);
  inMeeting.current = setInMeeting;

  const size = useRef<PictureSize | null>(null);
  const relay = useMemo(() => {
    if (!id) return null;
    size.current = null;
    return new InputRelay(
      () => ({ reliable: dataChannels.get(id)?.get('input'), fast: dataChannels.get(id)?.get(FAST_MOVE_LABEL) }),
      () => size.current,
    );
  }, [dataChannels, id]);

  // Read by what arrives from the meeting; `controller` is for the screen.
  const inControl = useRef<string | null>(null);
  const give = useCallback(
    (identity: string | null) => {
      if (inControl.current === identity) return;
      relay?.release();
      inControl.current = identity;
      setController(identity);
      setRequests((all) => all.filter((r) => r !== identity));
      void say(room, { type: 'state', controller: identity });
    },
    [relay, room],
  );

  const stop = useCallback(() => {
    give(null);
    setRequests([]);
    setComputer(null);
  }, [give]);

  const start = useCallback(
    async (chosen: Computer) => {
      inMeeting.current(chosen.id, true);
      if (await connectComputer(chosen)) setComputer(chosen);
      else inMeeting.current(chosen.id, false);
    },
    [connectComputer],
  );

  // Until the sharing stops, or this person leaves the meeting.
  useEffect(() => {
    if (!id) return;
    return () => inMeeting.current(id, false);
  }, [id]);

  const status = id ? connections.get(id)?.status : undefined;
  const lost = !!computer && (status === 'disconnected' || status === 'failed');
  useEffect(() => {
    if (!lost) return;
    addNotification({
      type: 'warning',
      title: live ? 'Bilgisayar paylaşımı durdu' : 'Bilgisayar paylaşılamadı',
      message: `${computer?.name} ile bağlantı ${live ? 'koptu' : 'kurulamadı'}.`,
    });
    stop();
  }, [lost, live, computer, addNotification, stop]);

  // A session that drops for a moment comes back with the same tracks.
  const connected = status === 'connected' || (live && !lost);
  const name = computer?.name;
  useEffect(() => {
    const pc = id ? peerConnections.get(id) : undefined;
    if (!connected || !pc || !name) return;
    const { localParticipant } = room;
    let gone = false;
    const published: LocalTrackPublication[] = [];
    const unpublish = () => published.splice(0).forEach((p) => p.track && void localParticipant.unpublishTrack(p.track).catch(() => undefined));

    const publish = async () => {
      for (const { track } of pc.getReceivers()) {
        // A copy: the meeting ends the tracks it is given, and the computer's window may go on with these.
        const copy = track.clone();
        if (copy.kind === 'video') copy.contentHint = 'detail';
        published.push(
          await localParticipant.publishTrack(copy, {
            name: computerTrackName(name),
            ...(copy.kind === 'video'
              ? { source: Track.Source.ScreenShare, screenShareEncoding: PICTURE }
              : { source: Track.Source.ScreenShareAudio, audioPreset: AudioPresets.musicStereo, forceStereo: true }),
          }),
        );
        if (gone) return unpublish();
      }
      setLive(true);
    };
    publish().catch((error: unknown) => {
      if (gone) return;
      console.warn('Could not show the computer in the meeting', error);
      addNotification({ type: 'warning', title: 'Bilgisayar paylaşılamadı', message: 'Görüntü toplantıya gönderilemedi. Yeniden deneyin.' });
      stop();
    });
    return () => {
      gone = true;
      setLive(false);
      unpublish();
    };
  }, [connected, id, name, peerConnections, room, addNotification, stop]);

  useEffect(() => {
    if (!id || !controller) return;
    let gone = false;
    const read = () =>
      receivedSize(peerConnections.get(id)).then((found) => {
        if (!gone && found) size.current = found;
      });
    void read();
    const timer = setInterval(read, SIZE_POLL_MS); // the computer may switch to another screen
    return () => {
      gone = true;
      clearInterval(timer);
    };
  }, [id, controller, peerConnections]);

  useEffect(() => {
    if (!id) return;
    // The media server says who sent it; a participant cannot pretend to be another.
    const onData = (payload: Uint8Array, sender?: Participant, kind?: DataPacket_Kind, topic?: string) => {
      const from = sender?.identity;
      if (!from) return;
      if (topic === INPUT_TOPIC) {
        if (inControl.current === from) relay?.pass(payload, kind !== DataPacket_Kind.LOSSY);
        return;
      }
      if (topic !== CONTROL_TOPIC) return;
      const type = parseControl(payload)?.type;
      if (type === 'hello' || (type === 'ask' && inControl.current === from)) {
        void say(room, { type: 'state', controller: inControl.current }, from);
      } else if (type === 'ask') {
        setRequests((all) => (all.includes(from) ? all : [...all, from]));
      } else if (type === 'leave') {
        onGone(from);
      }
    };
    const onGone = (identity: string) => {
      if (inControl.current === identity) give(null);
      setRequests((all) => all.filter((r) => r !== identity));
    };
    const onLeft = (participant: Participant) => onGone(participant.identity);
    room.on(RoomEvent.DataReceived, onData);
    room.on(RoomEvent.ParticipantDisconnected, onLeft);
    return () => {
      room.off(RoomEvent.DataReceived, onData);
      room.off(RoomEvent.ParticipantDisconnected, onLeft);
    };
  }, [id, room, relay, give]);

  const refuse = useCallback(
    (identity: string) => {
      setRequests((all) => all.filter((r) => r !== identity));
      void say(room, { type: 'refused' }, identity);
    },
    [room],
  );

  const mine = controller === me;
  const seen = useRef<HTMLVideoElement | null>(null);
  const port = useMemo(() => (mine && relay ? new MeetingInput((data, reliable) => relay.pass(data, reliable), () => pictureOn(seen.current)) : null), [mine, relay]);
  /** Whoever shares the computer needs nobody's permission. */
  const control: ComputerControl = { controller, asking: false, refused: false, ask: () => give(me), leave: () => mine && give(null), port, seen };

  const connection = id ? connections.get(id) : undefined;
  return {
    /** The computer on its way to the meeting, or in it. */
    computer,
    /** The others see it. */
    live,
    /** Who would like to use it. */
    requests: requests.filter((r) => r !== controller),
    control,
    displays: connection?.displays,
    shownDisplay: connection?.shownDisplay,
    showDisplay: (display: string) => {
      relay?.release(); // a button held down here would come up on the other screen
      if (id) sendInput(id, selectDisplayMessage(display));
    },
    start,
    stop,
    give,
    refuse,
  };
}

export type ComputerShare = ReturnType<typeof useComputerShare>;

const pictureOn = (video: HTMLVideoElement | null): PictureSize | null =>
  video && video.videoWidth > 0 ? { width: video.videoWidth, height: video.videoHeight } : null;

/** Using a computer that somebody else shares, once they allow it. `owner` is their identity; '' when nobody does. */
export function useComputerControl(room: Room, owner: string): ComputerControl {
  const me = room.localParticipant.identity;
  const [controller, setController] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [refused, setRefused] = useState(false);
  const seen = useRef<HTMLVideoElement | null>(null);
  /** The owner counts on this person: it has to hear when they turn to something else. */
  const waiting = useRef(false);

  useEffect(() => {
    setController(null);
    setAsking(false);
    setRefused(false);
    if (!owner) return;
    const onData = (payload: Uint8Array, sender?: Participant, _kind?: unknown, topic?: string) => {
      if (topic !== CONTROL_TOPIC || sender?.identity !== owner) return;
      const message = parseControl(payload);
      if (message?.type === 'state') {
        clearInterval(again);
        setController(message.controller);
        if (message.controller === me) setAsking(false);
      } else if (message?.type === 'refused') {
        setAsking(false);
        setRefused(true);
      }
    };
    // Until it is answered: the server drops data for somebody who is still on the way in.
    const hello = () => void say(room, { type: 'hello' }, owner);
    const again = setInterval(hello, HELLO_MS);
    room.on(RoomEvent.DataReceived, onData);
    room.on(RoomEvent.Reconnected, hello);
    hello();
    return () => {
      clearInterval(again);
      room.off(RoomEvent.DataReceived, onData);
      room.off(RoomEvent.Reconnected, hello);
      if (waiting.current) void say(room, { type: 'leave' }, owner);
    };
  }, [room, owner, me]);

  const mine = !!owner && controller === me;
  waiting.current = controller === me || asking;
  const port = useMemo(
    () =>
      mine
        ? new MeetingInput(
            (data, reliable) =>
              void room.localParticipant
                .publishData(data, { reliable, topic: INPUT_TOPIC, destinationIdentities: [owner] })
                .catch((error: unknown) => console.warn('Could not send input to the shared computer', error)),
            () => pictureOn(seen.current),
          )
        : null,
    [mine, owner, room],
  );

  return {
    controller,
    asking,
    refused,
    ask: () => {
      setRefused(false);
      setAsking(true);
      void say(room, { type: 'ask' }, owner);
    },
    leave: () => {
      setAsking(false);
      setController((now) => (now === me ? null : now));
      void say(room, { type: 'leave' }, owner);
    },
    port,
    seen,
  };
}
