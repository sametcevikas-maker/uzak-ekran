'use client';

import { useEffect, useRef, type ReactNode } from 'react';
import { RemoteTrack, Track, type Participant } from 'livekit-client';
import { EyeOff, Keyboard, Loader2, Monitor, MousePointerClick, Pin, X, ZoomIn } from 'lucide-react';
import { DisplayPicker } from '@/components/DisplayPicker';
import { nameOf, pictureOf } from '@/components/meeting/Tile';
import { SoftKeyboard, type SoftKeyboardHandle } from '@/components/SoftKeyboard';
import { TOUCH_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { useRemoteInput } from '@/hooks/useRemoteInput';
import type { ComputerControl, ComputerShare } from '@/hooks/useSharedComputer';
import { useTouchControl } from '@/hooks/useTouchControl';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { sharedComputerName } from '@/lib/computerShare';
import { playWithoutBuffering } from '@/lib/lowLatency';
import { useAppStore } from '@/store';

/** The computer a participant shares, or null: they share nothing, or a screen of their browser. */
export const computerOf = (participant: Participant): string | null =>
  sharedComputerName(participant.getTrackPublication(Track.Source.ScreenShare)?.trackName);

/**
 * A shared computer: its picture, and above it, where nothing of the picture is covered, who uses
 * it and how to become that person. `share` is given to whoever shares it.
 */
export function SharedComputer({
  participant,
  people,
  control,
  share,
  typing,
  onTyping,
  onHide,
  pinned,
  onPin,
}: {
  participant: Participant;
  people: Participant[];
  control: ComputerControl;
  share?: ComputerShare;
  /** A phone's keyboard is open for this computer, and takes half of the screen. */
  typing: boolean;
  onTyping: (typing: boolean) => void;
  onHide?: () => void;
  pinned?: boolean;
  onPin?: () => void;
}) {
  const track = pictureOf(participant, Track.Source.ScreenShare);
  const name = computerOf(participant) ?? '';
  const inControl = !!control.port;
  const touchDevice = useMediaQuery(TOUCH_QUERY);
  const touchMode = useAppStore((s) => s.touchMode);
  const surface = useRef<HTMLDivElement>(null);
  const video = useRef<HTMLVideoElement>(null);
  const cursor = useRef<HTMLDivElement>(null);
  const keyboard = useRef<SoftKeyboardHandle>(null);
  const area = useVisibleArea(touchDevice);

  useEffect(() => {
    const element = video.current;
    if (!element || !track) return;
    const { seen } = control;
    track.attach(element);
    seen.current = element;
    return () => {
      track.detach(element);
      seen.current = null;
    };
    // `seen` is a ref: the same for as long as this is on the screen.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [track]);

  // Whoever uses the computer wants each frame at once; a phone's connection needs the buffer.
  useEffect(() => {
    if (inControl && !touchDevice) showAtOnce(track);
  }, [inControl, touchDevice, track]);

  useEffect(() => {
    if (!inControl) return;
    if (!touchDevice) video.current?.focus();
    return () => onTyping(false);
  }, [inControl, touchDevice, onTyping]);

  const input = useRemoteInput({ videoRef: video, port: control.port });
  const { zoomed, toggleZoom } = useTouchControl({
    surfaceRef: surface,
    videoRef: video,
    cursorRef: cursor,
    // Whoever only watches can still zoom in.
    mode: !inControl ? 'view' : touchDevice ? touchMode : 'touch',
    session: track,
    output: input.output,
  });

  const user = people.find((p) => p.identity === control.controller);
  const status = inControl
    ? 'Kontrol sizde'
    : user
      ? `Kontrol: ${nameOf(user)}`
      : participant.isLocal
        ? 'Siz paylaşıyorsunuz'
        : `${nameOf(participant)} paylaşıyor`;

  return (
    // Square at the bottom: round corners would take the corners of the remote screen away.
    <div className="flex h-full min-w-0 flex-col rounded-t-xl bg-card" data-participant={participant.identity} data-source="computer">
      {/* Above the picture, for the list of screens that hangs from it. */}
      <div className="relative z-10 flex min-h-11 shrink-0 items-center gap-1 px-2 compact:min-h-10">
        <Monitor className={`h-4 w-4 shrink-0 ${inControl ? 'text-primary' : 'text-muted-foreground'}`} aria-hidden="true" />
        <p className="min-w-0 flex-1 truncate px-1 text-sm" role="status">
          <span className="font-medium">{name}</span>
          <span className="text-muted-foreground"> · {control.refused && !control.asking ? 'İzin verilmedi' : status}</span>
        </p>

        {share && (
          <div className="relative">
            <DisplayPicker
              displays={share.displays}
              shown={share.shownDisplay}
              onSelect={share.showDisplay}
              className="rounded-lg p-2 hover:bg-accent"
            />
          </div>
        )}
        {touchDevice && inControl && <Tool label="Klavye" icon={Keyboard} on={typing} onClick={() => keyboard.current?.toggle()} />}
        {touchDevice && <Tool label={zoomed ? 'Tüm ekranı göster' : 'Yakınlaştır'} icon={ZoomIn} on={zoomed} onClick={() => toggleZoom()} />}
        {inControl ? (
          <Action onClick={control.leave} label="Kontrolü bırak">
            <X className="h-4 w-4" />
            <span className="compact:hidden">Kontrolü bırak</span>
          </Action>
        ) : control.asking ? (
          <Action onClick={control.leave} label="Kontrol isteğinden vazgeç">
            <Loader2 className="h-4 w-4 animate-spin" />
            <span className="compact:hidden">İstendi,</span> vazgeç
          </Action>
        ) : (
          <Action onClick={control.ask} strong>
            <MousePointerClick className="h-4 w-4" /> {share ? 'Kontrol et' : 'Kontrol iste'}
          </Action>
        )}
        {onHide && <Tool label="Burada gösterme" icon={EyeOff} onClick={onHide} />}
        {onPin && <Tool label={pinned ? 'Büyük göstermeyi bırak' : 'Büyük göster'} icon={Pin} on={pinned} onClick={onPin} />}
      </div>

      <div ref={surface} className="relative min-h-0 flex-1 touch-none select-none overflow-hidden bg-black">
        <video
          ref={video}
          muted
          autoPlay
          playsInline
          aria-label={`${name}: bilgisayar ekranı`}
          tabIndex={inControl ? 0 : undefined}
          {...input.handlers}
          className={`absolute inset-0 h-full w-full object-contain outline-none ${inControl ? 'cursor-crosshair' : ''}`}
        />
        <div ref={cursor} className="touch-cursor" style={{ display: 'none' }} aria-hidden="true">
          <svg width="22" height="22" viewBox="0 0 22 22">
            <path d="M1 1v16l4.2-4 2.8 6.6 3-1.3-2.8-6.4H14z" fill="white" stroke="black" strokeWidth="1.4" strokeLinejoin="round" />
          </svg>
        </div>
      </div>

      {touchDevice && inControl && (
        <SoftKeyboard ref={keyboard} onOpenChange={onTyping} visible={area?.keyboard ?? false} send={(messages) => messages.forEach((m) => control.port?.send(m))} />
      )}
    </div>
  );
}

/** Plays the next frames of a track from the meeting without buffering them; one's own has no buffer. */
function showAtOnce(track: Track | undefined) {
  if (track instanceof RemoteTrack && track.receiver) playWithoutBuffering(track.receiver);
}

function Tool({ label, icon: Icon, on, onClick }: { label: string; icon: typeof X; on?: boolean; onClick: () => void }) {
  return (
    <button
      type="button"
      onClick={onClick}
      // Keeps the focus, and with it a phone's keyboard, where it is.
      onMouseDown={(e) => e.preventDefault()}
      aria-label={label}
      aria-pressed={on}
      title={label}
      className={`shrink-0 rounded-lg p-2 hover:bg-accent ${on ? 'text-primary' : ''}`}
    >
      <Icon className="h-5 w-5" />
    </button>
  );
}

function Action({ strong, label, onClick, children }: { strong?: boolean; label?: string; onClick: () => void; children: ReactNode }) {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-label={label}
      className={`inline-flex shrink-0 items-center gap-1.5 whitespace-nowrap rounded-lg px-3 py-1.5 text-sm font-medium ${
        strong ? 'bg-primary text-primary-foreground hover:bg-primary/90' : 'bg-secondary hover:bg-secondary/70'
      }`}
    >
      {children}
    </button>
  );
}
