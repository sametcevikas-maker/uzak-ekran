'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { AlertTriangle, Loader2, Mic, MicOff, Video, VideoOff, X } from 'lucide-react';
import { createLocalAudioTrack, createLocalVideoTrack, VideoPresets, type LocalAudioTrack, type LocalVideoTrack } from 'livekit-client';
import { DeviceChoice, isMirrored, Picture, SoundLevel, type DeviceKind } from '@/components/meeting/media';
import { deviceProblem, devicesAllowed, fetchMeeting, formatMeetingTime, initials, meetingLink, personColor, type Meeting } from '@/lib/meetings';
import { useAppStore } from '@/store';

/** What a person comes in with. A track that is missing was switched off. */
export interface Entrance {
  name: string;
  /** What the meeting is called. */
  title: string;
  microphone?: LocalAudioTrack;
  camera?: LocalVideoTrack;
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
 * `onJoin` answers whether that worked; the tracks are then the caller's, also
 * when the lobby was closed meanwhile.
 */
export function Lobby({ id, busy, error, onJoin, onClose }: { id: string; busy: boolean; error: string; onJoin: (entrance: Entrance) => Promise<boolean>; onClose: () => void }) {
  const prefs = useAppStore((s) => s.meetingPrefs);
  const setPrefs = useAppStore((s) => s.setMeetingPrefs);
  const [meeting, setMeeting] = useState<Meeting | null>(null);
  const [secureUrl, setSecureUrl] = useState('');
  const [problem, setProblem] = useState('');
  const [name, setName] = useState(prefs.name ?? '');
  const allowed = devicesAllowed();

  useEffect(() => {
    let gone = false;
    fetchMeeting(id).then(
      (found) => {
        if (gone) return;
        setMeeting(found.meeting);
        setSecureUrl(found.secureUrl);
        setName((typed) => typed || found.name);
      },
      (err: unknown) => {
        if (!gone) setProblem(err instanceof Error ? err.message : 'Toplantı açılamadı.');
      },
    );
    // Others come in meanwhile.
    const timer = setInterval(() => {
      fetchMeeting(id).then(
        (found) => {
          if (!gone) setMeeting(found.meeting);
        },
        () => undefined,
      );
    }, REFRESH_MS);
    return () => {
      gone = true;
      clearInterval(timer);
    };
  }, [id]);

  const microphone = useDevice(prefs.microphone && !problem, prefs.microphoneId, openMicrophone, 'Mikrofon');
  const camera = useDevice(prefs.camera && !problem, prefs.cameraId, openCamera, 'Kamera');

  const choose = (kind: DeviceKind, device: string) =>
    setPrefs(kind === 'audioinput' ? { microphoneId: device } : kind === 'videoinput' ? { cameraId: device } : { speakerId: device });

  const join = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!name.trim() || !meeting) return;
    setPrefs({ name: name.trim() });
    microphone.handOver(true);
    camera.handOver(true);
    if (await onJoin({ name: name.trim(), title: meeting.title, microphone: microphone.track ?? undefined, camera: camera.track ?? undefined })) return;
    microphone.handOver(false);
    camera.handOver(false);
  };

  return (
    <div className="flex h-full overflow-y-auto p-4">
      <div className="relative m-auto w-full max-w-4xl">
        <button type="button" onClick={onClose} className="absolute right-0 top-0 rounded-lg p-2 hover:bg-accent" aria-label="Kapat">
          <X className="h-5 w-5" />
        </button>
        <h2 className="break-words pr-12 text-2xl font-bold">{meeting?.title ?? 'Toplantı'}</h2>
        <p className="mb-4 min-h-6 text-muted-foreground">
          {meeting &&
            [
              meeting.people > 0 ? `${meeting.people} kişi içeride` : meeting.startsAt && !meeting.endedAt ? formatMeetingTime(meeting.startsAt) : 'Henüz kimse yok',
              `yöneten ${meeting.hostName}`,
            ].join(', ')}
        </p>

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
              {[microphone.problem, camera.problem].filter(Boolean).map((text) => (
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
                  {secureUrl && (
                    <a href={meetingLink(id, secureUrl)} className="mt-2 inline-block font-medium underline">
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
              <button
                type="submit"
                disabled={busy || !meeting || !name.trim()}
                className="flex w-full items-center justify-center gap-2 rounded-lg bg-primary py-2.5 font-medium text-primary-foreground hover:bg-primary/90 disabled:opacity-50"
              >
                {busy && <Loader2 className="h-4 w-4 animate-spin" />}
                {allowed ? 'Katıl' : 'İzleyerek katıl'}
              </button>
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
