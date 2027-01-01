'use client';

import { useEffect, useRef, useState } from 'react';
import { createAudioAnalyser, Room, supportsAudioOutputSelection, type LocalAudioTrack, type LocalVideoTrack, type Track } from 'livekit-client';

/** A camera or a shared screen, over all of the element around it. Its sound, if any, plays elsewhere (Sound). */
export function Picture({ track, mirrored, whole, label }: { track: Track; mirrored?: boolean; whole?: boolean; label?: string }) {
  const ref = useRef<HTMLVideoElement>(null);
  useEffect(() => {
    const element = ref.current;
    if (!element) return;
    track.attach(element);
    return () => {
      track.detach(element);
    };
  }, [track]);
  return (
    <video
      ref={ref}
      muted
      autoPlay
      playsInline
      aria-label={label}
      className={`absolute inset-0 h-full w-full ${whole ? 'object-contain' : 'object-cover'}`}
      style={mirrored ? { transform: 'scaleX(-1)' } : undefined}
    />
  );
}

/** Plays what somebody says, or the sound of a shared screen. */
export function Sound({ track }: { track: Track }) {
  const ref = useRef<HTMLAudioElement>(null);
  useEffect(() => {
    const element = ref.current;
    if (!element) return;
    track.attach(element);
    return () => {
      track.detach(element);
    };
  }, [track]);
  return <audio ref={ref} autoPlay />;
}

/** Your own camera looks like a mirror; a phone's back camera does not. */
export function isMirrored(track: Track) {
  // With the background blurred, what is shown no longer says which camera it came from.
  const camera = track as Partial<Pick<LocalVideoTrack, 'getSourceTrackSettings'>> & Track;
  const settings = camera.getSourceTrackSettings ? camera.getSourceTrackSettings() : track.mediaStreamTrack.getSettings?.();
  return settings?.facingMode !== 'environment';
}

/** A bar that moves while the microphone hears something. */
export function SoundLevel({ track }: { track: LocalAudioTrack }) {
  const bar = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    const { calculateVolume, cleanup } = createAudioAnalyser(track, { smoothingTimeConstant: 0.5 });
    const timer = setInterval(() => {
      if (bar.current) bar.current.style.transform = `scaleX(${Math.min(1, calculateVolume() * 1.6).toFixed(2)})`;
    }, 80);
    return () => {
      clearInterval(timer);
      void cleanup();
    };
  }, [track]);
  return (
    <span className="block h-1.5 w-full overflow-hidden rounded-full bg-muted" role="presentation">
      <span ref={bar} className="block h-full w-full origin-left rounded-full bg-green-500 transition-transform duration-75" style={{ transform: 'scaleX(0)' }} />
    </span>
  );
}

const KINDS = [
  { kind: 'audioinput', label: 'Mikrofon' },
  { kind: 'videoinput', label: 'Kamera' },
  { kind: 'audiooutput', label: 'Hoparlör' },
] as const;

export type DeviceKind = (typeof KINDS)[number]['kind'];

/**
 * Which microphone, camera and speaker to use. Browsers name them only once
 * the page may use them, so it has to be asked again after that (`refresh`).
 */
export function DeviceChoice({ chosen, onChoose, refresh }: { chosen: Partial<Record<DeviceKind, string>>; onChoose: (kind: DeviceKind, id: string) => void; refresh?: unknown }) {
  const [devices, setDevices] = useState<MediaDeviceInfo[]>([]);

  useEffect(() => {
    let gone = false;
    const load = () =>
      Promise.all(KINDS.map(({ kind }) => Room.getLocalDevices(kind, false))).then(
        (lists) => {
          if (!gone) setDevices(lists.flat());
        },
        () => undefined, // no list, no choice
      );
    void load();
    navigator.mediaDevices?.addEventListener?.('devicechange', load);
    return () => {
      gone = true;
      navigator.mediaDevices?.removeEventListener?.('devicechange', load);
    };
  }, [refresh]);

  return (
    <div className="space-y-3">
      {KINDS.map(({ kind, label }) => {
        const list = devices.filter((d) => d.kind === kind && d.deviceId && d.label);
        if (list.length === 0 || (kind === 'audiooutput' && !supportsAudioOutputSelection())) return null;
        const value = list.some((d) => d.deviceId === chosen[kind]) ? chosen[kind] : list[0].deviceId;
        return (
          <label key={kind} className="block text-sm">
            <span className="mb-1 block font-medium">{label}</span>
            <select
              value={value}
              onChange={(e) => onChoose(kind, e.target.value)}
              className="w-full rounded-lg border border-input bg-background px-3 py-2 text-foreground focus:outline-none focus:ring-2 focus:ring-primary"
            >
              {list.map((d) => (
                <option key={d.deviceId} value={d.deviceId}>
                  {d.label}
                </option>
              ))}
            </select>
          </label>
        );
      })}
    </div>
  );
}
