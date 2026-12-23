'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { useWebRTC } from '@/components/WebRTCProvider';
import { signalingUrl } from '@/hooks/useOpenComputer';
import { getValidAccessToken } from '@/lib/auth';
import { playWithoutBuffering } from '@/lib/lowLatency';
import type { Computer } from '@/types';

/** Pictures from before Windows handed the desktop over may still be on their way. */
const SETTLE_MS = 400;
/** A connection that failed (the provider tried several times by then) is tried again after this. */
const RETRY_MS = 15_000;
/** Windows has long handed the session over by then: what the agent sees is not this desktop. */
const GIVE_UP_MS = 20_000;

export interface SessionVideo {
  /** Belongs on the page as soon as it is there. */
  video: HTMLVideoElement | null;
  /** It shows the desktop of the private session now. */
  live: boolean;
  /** Leaves the connection open for the normal mode; false when there is none. */
  handOver: () => boolean;
}

/**
 * The normal mode's video of the desktop that a private session shows (ADR-007). The agent
 * runs in the same Windows session and sends it as in the normal mode, encoded by the graphics
 * card and straight to this browser; the gateway's pictures are neither. Where it cannot, on the
 * sign-in screen, during a permission prompt, or with an older agent, `live` is false.
 */
export function useSessionVideo(computer: Computer, enabled: boolean): SessionVideo {
  const { connections, peerConnections, connect, disconnect } = useWebRTC();
  const [video, setVideo] = useState<HTMLVideoElement | null>(null);
  const [hasPicture, setHasPicture] = useState(false);
  const [settled, setSettled] = useState(false);
  const [givenUp, setGivenUp] = useState(false);
  const wanted = enabled && !givenUp;
  const started = useRef(false);
  const handedOver = useRef(false);
  const actions = useRef({ connect, disconnect });
  actions.current = { connect, disconnect };

  const connection = connections.get(computer.id);
  const down = !connection || connection.status === 'disconnected' || connection.status === 'failed';
  const pc = started.current ? peerConnections.get(computer.id) : undefined;

  useEffect(() => {
    if (!wanted || !computer.online || !down) return;
    let stopped = false;
    const start = async () => {
      const token = await getValidAccessToken().catch(() => null);
      if (stopped || !token) return;
      started.current = true;
      await actions.current.connect(computer.id, signalingUrl(), token).catch((error: unknown) => {
        console.warn('No video for the private session', error);
      });
    };
    const timer = setTimeout(() => void start(), started.current ? RETRY_MS : 0);
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  }, [wanted, computer.online, computer.id, down]);

  useEffect(() => {
    if (!wanted) return;
    return () => {
      if (started.current && !handedOver.current) actions.current.disconnect(computer.id);
      started.current = false;
    };
  }, [wanted, computer.id]);

  useEffect(() => {
    const receiver = wanted ? pc?.getReceivers().find((r) => r.track?.kind === 'video') : undefined;
    if (!receiver) return;
    const element = document.createElement('video');
    // Its sound comes through Remote Desktop.
    element.muted = true;
    element.autoplay = true;
    element.playsInline = true;
    element.setAttribute('aria-hidden', 'true');
    playWithoutBuffering(receiver);
    element.srcObject = new MediaStream([receiver.track]);
    element.onloadeddata = () => setHasPicture(true);
    setVideo(element);
    return () => {
      element.onloadeddata = null;
      element.srcObject = null;
      setVideo(null);
      setHasPicture(false);
    };
  }, [wanted, pc]);

  // An older agent, or another user's desktop: capturing for nobody would only slow it down.
  const elsewhere = wanted && connection?.status === 'connected' && !connection.inRemoteDesktop;
  useEffect(() => {
    if (!elsewhere) return;
    const timer = setTimeout(() => setGivenUp(true), GIVE_UP_MS);
    return () => clearTimeout(timer);
  }, [elsewhere]);
  useEffect(() => {
    if (!enabled) setGivenUp(false);
  }, [enabled]);

  const ready =
    wanted &&
    hasPicture &&
    connection?.status === 'connected' &&
    connection.screenAvailable === true &&
    connection.inRemoteDesktop === true;
  useEffect(() => {
    if (!ready) return;
    const timer = setTimeout(() => setSettled(true), SETTLE_MS);
    return () => {
      clearTimeout(timer);
      setSettled(false);
    };
  }, [ready]);

  const handOver = useCallback(() => {
    handedOver.current = started.current && connection?.status === 'connected';
    return handedOver.current;
  }, [connection?.status]);

  return { video, live: ready && settled, handOver };
}
