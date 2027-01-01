'use client';

import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { AlertTriangle, Aperture, Loader2, Mic, MicOff, Video, VideoOff, X } from 'lucide-react';
import { createLocalAudioTrack, createLocalVideoTrack, VideoPresets, type LocalAudioTrack, type LocalVideoTrack } from 'livekit-client';
import { DeviceChoice, isMirrored, Picture, SoundLevel, type DeviceKind } from '@/components/meeting/media';
import type { Entrance } from '@/hooks/useEnterRoom';
import { BLUR_FAILED, blurSupported, setBlur } from '@/lib/backgroundBlur';
import { deviceProblem, devicesAllowed, initials, personColor } from '@/lib/meetings';
import { useAppStore } from '@/store';

/** What stands on the door. */
export interface DoorSign {
  title: string;
  /** Who runs it, and when it is or who is in. */
  details: string;
  recording: boolean;
  /** What this person is called, as far as that is known. */
  name: string;
  /** The same door on the https address, '' when there is none. */
  secureLink: string;
}

/** Keeps a camera or a microphone open while it is wanted. `handOver(true)`: closing the lobby leaves it open. */
function useDevice<T extends LocalAudioTrack | LocalVideoTrack>(wanted: boolean, id: string | undefined, open: (id?: string) => Promise<T>, what: 'Kamera' | 'Mikrofon') {
  const [track, setTrack] = useState<T | null>(null);
  const [problem, setProblem] = useState('');
  const taken = useRef(false);

  useEffect(() => {
    if (!wanted || !devicesAllowed()) return;
    let gone = false;
    let opened: T | null = null;
    setProblem('');
    open(id).then(
      (t) => {
        if (gone) return t.stop();
        opened = t;
        setTrack(t);
      },
      (error: unknown) => {
        if (!gone) setProblem(deviceProblem(error, what));
      },
    );
    return () => {
      gone = true;
      setTrack(null);
      if (!taken.current) opened?.stop();
    };
  }, [wanted, id, open, what]);

  const handOver = useCallback((yes: boolean) => {
    taken.current = yes;
  }, []);
  return { track, problem, handOver };
}

const REFRESH_MS = 4000;

const openMicrophone = (deviceId?: string) => createLocalAudioTrack({ deviceId });
const openCamera = (deviceId?: string) => createLocalVideoTrack({ deviceId, resolution: VideoPresets.h720.resolution });

/**
 * Before the door: see yourself, choose devices and a name, then join.
 * `onJoin` answers whether that worked; the tracks it took are then the
 * caller's, also when the lobby was closed meanwhile. `waiting`: why it takes a
 * while, for who has to be let in; `onCancel` gives that up.
 */
export function Lobby({
  look,
  busy,
  error,
  waiting,
  onJoin,
  onCancel,
  onClose,
  children,
}: {
  look: () => Promise<DoorSign>;
  busy: boolean;
  error: string;
  waiting?: string;
  onJoin: (entrance: Entrance) => Promise<boolean>;
  onCancel?: () => void;
  onClose?: () => void;
  /** Stands below the button. */
  children?: ReactNode;
}) {
  const prefs = useAppStore((s) => s.meetingPrefs);
  const setPrefs = useAppStore((s) => s.setMeetingPrefs);
  const [meeting, setMeeting] = useState<DoorSign | null>(null);
  const [problem, setProblem] = useState('');
  const [name, setName] = useState(prefs.name ?? '');
  const allowed = devicesAllowed();
  // On a phone it opens below the edge.
  const notice = useRef<HTMLDivElement>(null);
  const waits = busy && !!waiting;
  useEffect(() => {
    if (waits) notice.current?.scrollIntoView({ block: 'nearest' });
  }, [waits]);

  useEffect(() => {
    let gone = false;
    look().then(
      (found) => {
        if (gone) return;
        setMeeting(found);
        setName((typed) => typed || found.name);
      },
      (err: unknown) => {
        if (!gone) setProblem(err instanceof Error ? err.message : 'Toplantı açılamadı.');
      },
    );
    // Others come in meanwhile.
    const timer = setInterval(() => {
      look().then(
        (found) => {
          if (!gone) setMeeting(found);
        },
        () => undefined,
      );
    }, REFRESH_MS);
    return () => {
      gone = true;
      clearInterval(timer);
    };
  }, [look]);

  const microphone = useDevice(prefs.microphone && !problem, prefs.microphoneId, openMicrophone, 'Mikrofon');
  const camera = useDevice(prefs.camera && !problem, prefs.cameraId, openCamera, 'Kamera');

  const blur = !!prefs.blur && blurSupported();
  const [blurring, setBlurring] = useState(false);
  const [blurProblem, setBlurProblem] = useState('');
  useEffect(() => {
    const track = camera.track;
    if (!track) return;
    let gone = false;
    setBlurring(blur);
    setBlur(track, blur).then(
      () => {
        if (!gone) setBlurring(false);
      },
      () => {
        if (gone) return;
        setBlurring(false);
        setBlurProblem(`${BLUR_FAILED}. Katılırsanız arka planınız net görünür.`);
        setPrefs({ blur: false });
      },
    );
    return () => {
      gone = true;
    };
  }, [camera.track, blur, setPrefs]);

  // They can still be switched while somebody waits to be let in.
  const tracks = useRef<ReturnType<Entrance['take']>>({});
  tracks.current = { microphone: microphone.track ?? undefined, camera: camera.track ?? undefined };

  const choose = (kind: DeviceKind, device: string) =>
    setPrefs(kind === 'audioinput' ? { microphoneId: device } : kind === 'videoinput' ? { cameraId: device } : { speakerId: device });

  const join = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!name.trim() || !meeting) return;
    setPrefs({ name: name.trim() });
    const take = () => {
      microphone.handOver(true);
      camera.handOver(true);
      return tracks.current;
    };
    if (await onJoin({ name: name.trim(), title: meeting.title, take })) return;
    microphone.handOver(false);
    camera.handOver(false);
  };

  return (
    <div className="flex h-full overflow-y-auto p-4">
      <div className="relative m-auto w-full max-w-4xl">
        {onClose && (
          <button type="button" onClick={onClose} className="absolute right-0 top-0 rounded-lg p-2 hover:bg-accent" aria-label="Kapat">
            <X className="h-5 w-5" />
          </button>
        )}
        <h2 className="break-words pr-12 text-2xl font-bold">{meeting?.title ?? 'Toplantı'}</h2>
        <p className="mb-4 min-h-6 text-muted-foreground">{meeting?.details}</p>

        {problem ? (
          <p role="alert" className="flex items-start gap-2 text-red-400">
            <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0" />
            {problem}
          </p>
        ) : (
          <div className="grid items-start gap-6 md:grid-cols-[3fr_2fr]">
            <div className="space-y-3">
              <div className="relative flex aspect-video items-center justify-center overflow-hidden rounded-xl bg-muted">
                {camera.track ? (
                  <Picture track={camera.track} mirrored={isMirrored(camera.track)} label="Kameranız" />
                ) : (
                  <span className="flex h-24 w-24 items-center justify-center rounded-full text-3xl font-medium text-white" style={{ backgroundColor: personColor(name) }}>
                    {initials(name)}
                  </span>
                )}
              </div>
              {allowed && (
                <div className="flex justify-center gap-3">
                  <DeviceToggle on={prefs.microphone} onClick={() => setPrefs({ microphone: !prefs.microphone })} label="Mikrofon" On={Mic} Off={MicOff} />
                  <DeviceToggle on={prefs.camera} onClick={() => setPrefs({ camera: !prefs.camera })} label="Kamera" On={Video} Off={VideoOff} />
                </div>
              )}
              {allowed && blurSupported() && (
                <div className="flex justify-center">
                  <button
                    type="button"
                    onClick={() => {
                      setBlurProblem('');
                      setPrefs({ blur: !blur });
                    }}
                    aria-pressed={blur}
                    className={`flex items-center gap-2 rounded-full px-4 py-2 text-sm ${blur ? 'bg-primary text-primary-foreground hover:bg-primary/90' : 'bg-secondary hover:bg-secondary/80'}`}
                  >
                    {blurring ? <Loader2 className="h-4 w-4 animate-spin" /> : <Aperture className="h-4 w-4" />}
                    Arka planı bulanıklaştır
                  </button>
                </div>
              )}
              {[microphone.problem, camera.problem, blurProblem].filter(Boolean).map((text) => (
                <p key={text} role="alert" className="flex items-start gap-2 text-sm text-yellow-400">
                  <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
                  {text}
                </p>
              ))}
            </div>

            <form onSubmit={join} className="space-y-4">
              {!allowed && (
                <div className="rounded-lg border border-yellow-700 bg-yellow-950/50 p-3 text-sm text-yellow-200">
                  <p>Bu adres şifreli (https) olmadığı için tarayıcı kamera, mikrofon ve ekran paylaşımına izin vermiyor. Buradan yalnız izleyip dinleyebilir ve yazabilirsiniz.</p>
                  {meeting?.secureLink && (
                    <a href={meeting.secureLink} className="mt-2 inline-block font-medium underline">
                      Kamera ve mikrofonla katılmak için güvenli adresi aç
                    </a>
                  )}
                </div>
              )}
              <label className="block">
                <span className="mb-1 block text-sm font-medium">Adınız</span>
                <input
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                  maxLength={60}
                  required
                  disabled={busy}
                  autoComplete="name"
                  className="w-full rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-primary"
                />
              </label>
              {allowed && (
                <>
                  <DeviceChoice
                    chosen={{ audioinput: prefs.microphoneId, videoinput: prefs.cameraId, audiooutput: prefs.speakerId }}
                    onChoose={choose}
                    refresh={`${!!microphone.track} ${!!camera.track}`}
                  />
                  {microphone.track && (
                    <div className="space-y-1">
                      <p className="text-sm text-muted-foreground">Konuşunca bu çubuk oynamalı:</p>
                      <SoundLevel track={microphone.track} />
                    </div>
                  )}
                </>
              )}
              {meeting?.recording && (
                <p role="status" className="flex items-center gap-2 text-sm">
                  <span className="h-2.5 w-2.5 shrink-0 animate-pulse rounded-full bg-red-500" aria-hidden="true" />
                  Bu toplantı şu an kaydediliyor.
                </p>
              )}
              {error && (
                <p role="alert" className="flex items-start gap-2 text-sm text-red-400">
                  <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
                  {error}
                </p>
              )}
              {waits && (
                <div ref={notice} role="status" className="space-y-3 rounded-lg border border-border p-3">
                  <p className="flex items-start gap-2">
                    <Loader2 className="mt-1 h-4 w-4 shrink-0 animate-spin" />
                    {waiting}
                  </p>
                  <button type="button" onClick={onCancel} className="rounded-lg border border-border px-3 py-1.5 text-sm hover:bg-accent">
                    Vazgeç
                  </button>
                </div>
              )}
              <button
                type="submit"
                disabled={busy || !meeting || !name.trim()}
                className={`w-full items-center justify-center gap-2 rounded-lg bg-primary py-2.5 font-medium text-primary-foreground hover:bg-primary/90 disabled:opacity-50 ${waits ? 'hidden' : 'flex'}`}
              >
                {busy && <Loader2 className="h-4 w-4 animate-spin" />}
                {allowed ? 'Katıl' : 'İzleyerek katıl'}
              </button>
              {children}
            </form>
          </div>
        )}
      </div>
    </div>
  );
}

function DeviceToggle({ on, onClick, label, On, Off }: { on: boolean; onClick: () => void; label: string; On: typeof Mic; Off: typeof Mic }) {
  const Icon = on ? On : Off;
  return (
    <button
      type="button"
      onClick={onClick}
      aria-pressed={on}
      aria-label={label}
      title={on ? `${label} açık` : `${label} kapalı`}
      className={`flex h-12 w-12 items-center justify-center rounded-full ${on ? 'bg-secondary hover:bg-secondary/80' : 'bg-red-600 text-white hover:bg-red-700'}`}
    >
      <Icon className="h-5 w-5" />
    </button>
  );
}
