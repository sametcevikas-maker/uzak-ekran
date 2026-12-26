'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import {
  ChevronDown,
  Circle,
  Clipboard,
  Copy,
  Film,
  Keyboard as KeyboardIcon,
  Lock,
  LockOpen,
  Maximize2,
  Minimize2,
  Square,
  Volume2,
  VolumeX,
  X,
} from 'lucide-react';
import { TOUCH_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { useTouchControl, type RemotePicture, type TouchMode } from '@/hooks/useTouchControl';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { copyText } from '@/lib/enrollment';
import { desktopSize } from '@/lib/privateDesktop';
import { Keysym, isPasteKey, keysymEvents, shortcut } from '@/lib/privateInput';
import { PrivateSession, loadGuacamole, type SessionEnd } from '@/lib/privateSession';
import type { RecordingStatus } from '@/lib/recordings';
import { agentMouseButton, pointerToVideo } from '@/lib/remoteInput';
import { useAppStore } from '@/store';
import { SoftKeyboard, type SoftKeyboardHandle } from './SoftKeyboard';
import { TouchBar } from './TouchBar';
import { RecordingIndicator } from './RecordingIndicator';

/** Height of the bar above the remote desktop (Tailwind h-12). */
export const PRIVATE_BAR_HEIGHT = 48;

/** Windows redraws everything for a new size: wait until the window stops changing. */
const RESIZE_DELAY_MS = 400;
/** If the browser reports no paste by then, there is nothing to paste from here. */
const PASTE_EVENT_MS = 60;

interface PrivateScreenProps {
  name: string;
  ticket: string;
  /** The normal mode's video of this desktop, and whether it shows it now; see useSessionVideo. */
  video: HTMLVideoElement | null;
  videoLive: boolean;
  /** Recording, while the agent's video is there; undefined when it cannot. */
  recording?: RecordingStatus;
  onRecord: (on: boolean) => void;
  /** The remote desktop is on the screen. */
  onConnected: () => void;
  /** The session is over, whoever ended it. */
  onEnd: (end: SessionEnd) => void;
  /** Gives the computer its own screen back and connects in the normal mode. */
  onSwitchToNormal: () => void;
  switching: boolean;
}

/** The remote computer's Windows session, shown only here: its own screen stays locked. */
export function PrivateScreen({
  name,
  ticket,
  video,
  videoLive,
  recording,
  onRecord,
  onConnected,
  onEnd,
  onSwitchToNormal,
  switching,
}: PrivateScreenProps) {
  const { touchMode, setTouchMode, privateVideo, setPrivateVideo } = useAppStore();
  const touchDevice = useMediaQuery(TOUCH_QUERY);
  const rootRef = useRef<HTMLDivElement>(null);
  const surfaceRef = useRef<HTMLDivElement>(null);
  const pictureRef = useRef<RemotePicture | null>(null);
  const cursorRef = useRef<HTMLDivElement>(null);
  const softKeyboardRef = useRef<SoftKeyboardHandle>(null);
  const sessionRef = useRef<PrivateSession | null>(null);
  const [connected, setConnected] = useState(false);
  const [muted, setMuted] = useState(false);
  const [keyboardOpen, setKeyboardOpen] = useState(false);
  const [barHidden, setBarHidden] = useState(false);
  const [fullscreen, setFullscreen] = useState(false);
  const [clipboardOpen, setClipboardOpen] = useState(false);
  const [remoteText, setRemoteText] = useState('');
  /** Asked before leaving: "end" also offers to leave the computer locked. */
  const [leaving, setLeaving] = useState<'end' | 'switch' | null>(null);

  const onEndRef = useRef(onEnd);
  onEndRef.current = onEnd;
  const onConnectedRef = useRef(onConnected);
  onConnectedRef.current = onConnected;
  const touchDeviceRef = useRef(touchDevice);
  touchDeviceRef.current = touchDevice;

  /** A plain element that reports its picture's size as a <video> does; see RemotePicture. */
  const setPicture = useCallback((element: HTMLDivElement | null) => {
    pictureRef.current = element && Object.assign(element, { videoWidth: 0, videoHeight: 0 });
  }, []);

  useEffect(() => {
    let stopped = false;
    let resizeTimer: ReturnType<typeof setTimeout> | undefined;
    let cleanUp = () => {};

    void loadGuacamole().then((guac) => {
      const surface = surfaceRef.current;
      const picture = pictureRef.current;
      if (stopped || !surface || !picture) return;
      let scale = 1;
      let pointer: { image: HTMLCanvasElement; x: number; y: number } | null = null;

      const paintPointer = () => {
        if (pointer) picture.style.cursor = pointerCss(pointer.image, pointer.x, pointer.y, scale);
      };
      const fit = () => {
        if (!picture.videoWidth || !surface.clientWidth) return;
        scale = Math.min(surface.clientWidth / picture.videoWidth, surface.clientHeight / picture.videoHeight);
        session.scale(scale);
        paintPointer();
      };
      /** Asks Windows for a desktop as large as the window now is. */
      const askSize = () => {
        if (touchDeviceRef.current || !session.connected || !surface.clientWidth) return;
        const size = desktopSize({ width: surface.clientWidth, height: surface.clientHeight }, false);
        if (size.width !== picture.videoWidth || size.height !== picture.videoHeight) session.resize(size.width, size.height);
      };

      const session = new PrivateSession(guac, {
        connected: () => {
          setConnected(true);
          onConnectedRef.current();
          askSize();
          if (!touchDeviceRef.current) picture.focus();
        },
        ended: (end) => {
          if (!stopped) onEndRef.current(end);
        },
        resized: (width, height) => {
          Object.assign(picture, { videoWidth: width, videoHeight: height });
          fit();
          picture.dispatchEvent(new Event('resize'));
        },
        cursor: (image, x, y) => {
          pointer = { image, x, y };
          paintPointer();
        },
        copied: (text) => {
          setRemoteText(text);
          // Only where the panel is served over https; otherwise it is in the clipboard box.
          navigator.clipboard?.writeText(text).then(
            () => session.localClipboardIs(text),
            () => {},
          );
        },
      });
      sessionRef.current = session;
      picture.replaceChildren(session.element);

      const keyboard = new guac.Keyboard(picture);
      keyboard.onkeydown = (keysym) => {
        if (!isPasteKey(keysym, keyboard.modifiers)) {
          session.key(true, keysym);
          return false;
        }
        // The browser hands over the local clipboard only for a paste of its own.
        session.holdKeys(PASTE_EVENT_MS);
        session.key(true, keysym);
        return true;
      };
      keyboard.onkeyup = (keysym) => session.key(false, keysym);

      const onPaste = (e: ClipboardEvent) => {
        if (document.activeElement !== picture) return;
        e.preventDefault();
        session.paste(e.clipboardData?.getData('text/plain') ?? '');
      };
      const releaseInput = () => {
        keyboard.reset();
        session.releaseButtons();
      };
      const onWindowBlur = () => {
        releaseInput();
        session.windowLeft();
      };
      // A button released outside the picture still has to come up over there.
      const onMouseUp = (e: MouseEvent) => {
        if (!(e.target instanceof Node) || !picture.contains(e.target)) session.releaseButtons();
      };
      document.addEventListener('paste', onPaste);
      picture.addEventListener('blur', releaseInput);
      window.addEventListener('blur', onWindowBlur);
      window.addEventListener('mouseup', onMouseUp);
      const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(() => {
        fit();
        clearTimeout(resizeTimer);
        resizeTimer = setTimeout(askSize, RESIZE_DELAY_MS);
      });
      observer?.observe(surface);

      cleanUp = () => {
        observer?.disconnect();
        document.removeEventListener('paste', onPaste);
        picture.removeEventListener('blur', releaseInput);
        window.removeEventListener('blur', onWindowBlur);
        window.removeEventListener('mouseup', onMouseUp);
        releaseInput(); // nothing stays held down over there
        keyboard.onkeydown = keyboard.onkeyup = null;
        session.close();
        sessionRef.current = null;
        picture.replaceChildren();
      };
      session.connect(ticket);
    });

    return () => {
      stopped = true;
      clearTimeout(resizeTimer);
      cleanUp();
    };
  }, [ticket]);

  useEffect(() => sessionRef.current?.setVideo(video), [video]);
  useEffect(() => sessionRef.current?.showVideo(videoLive), [videoLive]);

  const mode: TouchMode = touchDevice ? touchMode : 'touch';
  const { zoomed, toggleZoom } = useTouchControl({
    surfaceRef,
    videoRef: pictureRef,
    cursorRef,
    mode,
    session: ticket,
    output: {
      move: (x, y) => sessionRef.current?.move(x, y),
      moveNow: (x, y) => sessionRef.current?.moveNow(x, y),
      button: (down, button) => sessionRef.current?.button(down, button),
      wheel: (deltaY) => sessionRef.current?.wheel(deltaY),
    },
  });
  const visibleArea = useVisibleArea(touchDevice);

  useEffect(() => {
    const update = () => setFullscreen(!!document.fullscreenElement);
    document.addEventListener('fullscreenchange', update);
    return () => document.removeEventListener('fullscreenchange', update);
  }, []);
  const toggleFullscreen = () => {
    // The page, not this element: a meeting's small window and the notices are outside it.
    const request = document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen();
    request?.catch((error: unknown) => console.warn('Full screen refused', error));
  };

  const toggleSound = () => {
    setMuted(!muted);
    if (sessionRef.current) sessionRef.current.muted = !muted;
  };
  const end = () => sessionRef.current?.close() ?? onEnd({ code: 0, reason: null });
  // Before the desktop is there, there is nothing to give back.
  const askEnd = () => (connected ? setLeaving('end') : end());
  const signInKeys = () => sessionRef.current?.keys(shortcut(Keysym.ControlLeft, Keysym.AltLeft, Keysym.Delete));
  const startMenu = () => sessionRef.current?.keys(shortcut(Keysym.MetaLeft));

  const point = (e: React.MouseEvent) => {
    const picture = pictureRef.current;
    return picture && pointerToVideo(e.clientX, e.clientY, picture.getBoundingClientRect(), picture.videoWidth, picture.videoHeight);
  };
  const handleButton = (e: React.MouseEvent, down: boolean) => {
    const button = agentMouseButton(e.button);
    if (down) pictureRef.current?.focus();
    e.preventDefault(); // no text selection, no scrolling with the middle button
    const at = point(e);
    if (button === null || !at) return;
    sessionRef.current?.moveNow(at.x, at.y);
    sessionRef.current?.button(down, button);
  };
  const handleWheel = (e: React.WheelEvent) => {
    // Firefox may report lines or pages instead of pixels.
    sessionRef.current?.wheel(e.deltaY * (e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 800 : 1));
  };

  // It records the agent's video, which is not there on the sign-in screen.
  const canRecord = !!recording && (videoLive || recording.on);

  const barButton = 'flex h-9 items-center gap-2 rounded-lg px-2 text-sm hover:bg-accent transition-colors disabled:opacity-50';
  /** Buttons that leave the keyboard with the remote desktop. */
  const keepFocus = (e: React.MouseEvent) => e.preventDefault();

  return (
    <div
      ref={rootRef}
      className="fixed inset-0 z-50 flex flex-col bg-black"
      style={visibleArea ? { top: visibleArea.top, height: visibleArea.height, bottom: 'auto' } : undefined}
    >
      {touchDevice ? !barHidden && (
        <TouchBar
          name={name}
          mode={mode}
          onModeChange={setTouchMode}
          keyboardOpen={keyboardOpen}
          onKeyboard={() => softKeyboardRef.current?.toggle()}
          zoomed={zoomed}
          onZoom={toggleZoom}
          audioOn={!muted}
          onAudio={toggleSound}
          onFullscreen={typeof document.documentElement.requestFullscreen === 'function' ? toggleFullscreen : undefined}
          fullscreen={fullscreen}
          actions={[
            { label: 'Ctrl + Alt + Del gönder', icon: KeyboardIcon, onSelect: signInKeys },
            { label: 'Pano', icon: Clipboard, onSelect: () => setClipboardOpen(true) },
            {
              label: privateVideo ? 'Akıcı görüntüyü kapat' : 'Akıcı görüntüyü aç',
              icon: Film,
              onSelect: () => setPrivateVideo(!privateVideo),
            },
            ...(canRecord
              ? [
                  recording?.on
                    ? { label: 'Kaydı durdur', icon: Square, onSelect: () => onRecord(false) }
                    : { label: 'Kaydı başlat (sessiz video)', icon: Circle, onSelect: () => onRecord(true) },
                ]
              : []),
            { label: 'Normal bağlantıya geç', icon: LockOpen, onSelect: () => setLeaving('switch') },
          ]}
          onHide={() => setBarHidden(true)}
          onClose={askEnd}
        />
      ) : (
        <div className="z-10 flex h-12 shrink-0 items-center justify-between gap-4 border-b border-border bg-card px-2">
          <div className="flex min-w-0 items-center gap-2">
            <button type="button" onClick={askEnd} className={barButton} aria-label="Özel oturumu bitir" title="Özel oturumu bitir">
              <X className="h-5 w-5" />
            </button>
            <span className="truncate font-semibold">{name}</span>
            <span
              className="flex shrink-0 items-center gap-1 rounded-full bg-primary/10 px-2 py-0.5 text-xs font-medium text-primary"
              title="Bilgisayarın kendi ekranı kilitli; bu görüntü yalnız sizde"
            >
              <Lock className="h-3 w-3" />
              Özel oturum
            </span>
          </div>
          <div className="flex shrink-0 items-center gap-1">
            <button type="button" onMouseDown={keepFocus} onClick={signInKeys} className={barButton} disabled={!connected}>
              Ctrl+Alt+Del
            </button>
            <button type="button" onMouseDown={keepFocus} onClick={startMenu} className={barButton} disabled={!connected}>
              Başlat
            </button>
            <button type="button" onClick={() => setClipboardOpen(!clipboardOpen)} className={barButton} aria-label="Pano" title="Pano">
              <Clipboard className="h-5 w-5" />
            </button>
            <button
              type="button"
              onMouseDown={keepFocus}
              onClick={toggleSound}
              className={barButton}
              aria-label={muted ? 'Sesi aç' : 'Sesi kapat'}
            >
              {muted ? <VolumeX className="h-5 w-5" /> : <Volume2 className="h-5 w-5" />}
            </button>
            <button
              type="button"
              onMouseDown={keepFocus}
              onClick={() => setPrivateVideo(!privateVideo)}
              className={`${barButton} ${privateVideo ? 'text-primary' : ''}`}
              aria-label="Akıcı görüntü"
              aria-pressed={privateVideo}
              title={privateVideo ? 'Akıcı görüntü açık. Yazıların daha keskin olması için kapatın.' : 'Akıcı görüntü kapalı'}
            >
              <Film className="h-5 w-5" />
            </button>
            {canRecord && (
              <button
                type="button"
                onMouseDown={keepFocus}
                onClick={() => onRecord(!recording?.on)}
                className={`${barButton} ${recording?.on ? 'bg-red-500/15' : ''}`}
                aria-label={recording?.on ? 'Kaydı durdur' : 'Kaydı başlat'}
                title={recording?.on ? 'Kaydı durdur' : 'Ekranı kaydet (ses kaydedilmez)'}
              >
                {recording?.on ? <Square className="h-5 w-5 fill-red-500 text-red-500" /> : <Circle className="h-5 w-5 fill-red-500 text-red-500" />}
              </button>
            )}
            <button
              type="button"
              onMouseDown={keepFocus}
              onClick={toggleFullscreen}
              className={barButton}
              aria-label={fullscreen ? 'Tam ekrandan çık' : 'Tam ekran'}
            >
              {fullscreen ? <Minimize2 className="h-5 w-5" /> : <Maximize2 className="h-5 w-5" />}
            </button>
            <button type="button" onClick={() => setLeaving('switch')} className={barButton} disabled={!connected}>
              <LockOpen className="h-4 w-4" />
              Normal bağlantıya geç
            </button>
          </div>
        </div>
      )}

      <div ref={surfaceRef} className="relative min-h-0 flex-1 touch-none select-none overflow-hidden bg-black">
        <div
          ref={setPicture}
          data-testid="private-picture"
          tabIndex={0}
          className="flex h-full w-full items-center justify-center outline-none"
          onMouseMove={(e) => {
            const at = point(e);
            if (at) sessionRef.current?.move(at.x, at.y);
          }}
          onMouseDown={(e) => handleButton(e, true)}
          onMouseUp={(e) => handleButton(e, false)}
          onWheel={handleWheel}
          onContextMenu={(e) => e.preventDefault()}
        />

        <RecordingIndicator status={recording} />

        {/* The pointer a finger moves; its tip is at the top left corner. */}
        <div ref={cursorRef} className="touch-cursor" style={{ display: 'none' }} aria-hidden="true">
          <svg width="22" height="22" viewBox="0 0 22 22">
            <path d="M1 1v16l4.2-4 2.8 6.6 3-1.3-2.8-6.4H14z" fill="white" stroke="black" strokeWidth="1.4" strokeLinejoin="round" />
          </svg>
        </div>

        {touchDevice && barHidden && (
          <button
            type="button"
            onClick={() => setBarHidden(false)}
            className="absolute right-2 top-0 z-20 flex h-9 w-14 items-start justify-center rounded-b-lg bg-black/40 pt-1 text-white touch-manipulation"
            aria-label="Çubuğu göster"
          >
            <ChevronDown className="h-5 w-5" />
          </button>
        )}

        {(!connected || switching) && (
          <div className="absolute inset-0 z-10 flex items-center justify-center bg-black/80">
            <div className="p-8 text-center">
              <div className="mx-auto mb-4 h-14 w-14 animate-spin rounded-full border-4 border-primary/30 border-t-primary" />
              <p className="text-lg text-white">{switching ? 'Ekran geri veriliyor...' : "Windows'a giriş yapılıyor..."}</p>
            </div>
          </div>
        )}
      </div>

      {touchDevice && (
        <SoftKeyboard
          ref={softKeyboardRef}
          onOpenChange={setKeyboardOpen}
          visible={visibleArea?.keyboard ?? false}
          send={(messages) => messages.forEach((m) => sessionRef.current?.keys(keysymEvents(m)))}
        />
      )}

      {clipboardOpen && (
        <ClipboardBox
          remoteText={remoteText}
          onSend={(text) => sessionRef.current?.sendClipboard(text)}
          onCopied={(text) => sessionRef.current?.localClipboardIs(text)}
          onClose={() => {
            setClipboardOpen(false);
            if (!touchDevice) pictureRef.current?.focus();
          }}
        />
      )}

      {leaving && !switching && (
        <div className="absolute inset-0 z-30 flex items-center justify-center bg-black/60 p-4">
          <div role="alertdialog" aria-labelledby="leave-title" className="w-full max-w-md rounded-xl border border-border bg-card p-5 shadow-xl">
            <h3 id="leave-title" className="text-lg font-semibold">
              {leaving === 'end' ? 'Bilgisayar nasıl kalsın?' : 'Normal bağlantıya geçilsin mi?'}
            </h3>
            {leaving === 'end' && (
              <p className="mt-2 text-sm text-muted-foreground">
                <strong className="text-foreground">Kilitli</strong> kalırsa normal bağlantı ekranını gösteremez; yeniden özel
                bağlanmanız ya da başında kilidi açmanız gerekir.
              </p>
            )}
            <p className="mt-2 text-sm text-muted-foreground">
              {leaving === 'end' ? 'Normal bağlantıya geçerseniz bilgisayarın' : 'Bilgisayarın'} kendi ekranı{' '}
              <strong className="text-foreground">kilitsiz</strong> açılır. Başında biri varsa ekranı görür ve bilgisayarı
              kullanabilir.
            </p>
            <div className="mt-4 flex flex-wrap justify-end gap-2">
              <button type="button" onClick={() => setLeaving(null)} className="rounded-lg border border-border px-4 py-2 text-sm hover:bg-accent">
                Vazgeç
              </button>
              {leaving === 'end' && (
                <button type="button" onClick={end} className="rounded-lg border border-border px-4 py-2 text-sm font-medium hover:bg-accent">
                  Kilitli bırak
                </button>
              )}
              <button
                type="button"
                onClick={() => {
                  setLeaving(null);
                  onSwitchToNormal();
                }}
                className="rounded-lg bg-primary px-4 py-2 text-sm font-medium text-primary-foreground hover:bg-primary/90"
              >
                {leaving === 'end' ? 'Normal bağlantıya geç' : 'Ekranı aç ve geç'}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

/** The remote pointer as a CSS cursor, as large as the picture is drawn. */
function pointerCss(image: HTMLCanvasElement, x: number, y: number, scale: number): string {
  if (image.width === 0 || image.height === 0) return 'none';
  let source = image;
  let factor = 1;
  if (scale < 0.95) {
    factor = scale;
    source = document.createElement('canvas');
    source.width = Math.max(1, Math.round(image.width * scale));
    source.height = Math.max(1, Math.round(image.height * scale));
    source.getContext('2d')?.drawImage(image, 0, 0, source.width, source.height);
  }
  return `url(${source.toDataURL('image/png')}) ${Math.round(x * factor)} ${Math.round(y * factor)}, default`;
}

interface ClipboardBoxProps {
  remoteText: string;
  onSend: (text: string) => void;
  onCopied: (text: string) => void;
  onClose: () => void;
}

/** Text in both directions, for browsers that keep the clipboard from the page. */
function ClipboardBox({ remoteText, onSend, onCopied, onClose }: ClipboardBoxProps) {
  const [text, setText] = useState('');
  const [note, setNote] = useState('');
  const button = 'flex items-center gap-2 rounded-lg bg-primary px-3 py-1.5 text-sm font-medium text-primary-foreground disabled:opacity-50';

  return (
    <div role="dialog" aria-label="Pano" className="absolute right-2 top-14 z-30 w-80 max-w-[calc(100vw-1rem)] rounded-xl border border-border bg-card p-4 shadow-xl">
      <div className="mb-2 flex items-center justify-between">
        <h3 className="font-semibold">Pano</h3>
        <button type="button" onClick={onClose} className="rounded-lg p-1 hover:bg-accent" aria-label="Panoyu kapat">
          <X className="h-4 w-4" />
        </button>
      </div>
      <label className="block text-sm" htmlFor="private-clipboard">Uzak bilgisayara gönder</label>
      <textarea
        id="private-clipboard"
        value={text}
        onChange={(e) => setText(e.target.value)}
        rows={3}
        className="mt-1 w-full rounded-lg border border-input bg-background p-2 text-base"
        placeholder="Metni buraya yapıştırın"
      />
      <button
        type="button"
        disabled={!text}
        onClick={() => {
          onSend(text);
          setText('');
          setNote('Gönderildi. Uzak bilgisayarda Ctrl+V ile yapıştırın.');
        }}
        className={`mt-1 ${button}`}
      >
        Gönder
      </button>
      <p className="mt-3 text-sm">Uzak bilgisayarda son kopyalanan</p>
      <div className="mt-1 max-h-32 min-h-[2.5rem] select-text overflow-auto whitespace-pre-wrap break-words rounded-lg bg-muted p-2 text-sm">
        {remoteText || <span className="text-muted-foreground">Henüz bir şey kopyalanmadı.</span>}
      </div>
      <button
        type="button"
        disabled={!remoteText}
        onClick={async () => {
          const copied = await copyText(remoteText);
          if (copied) onCopied(remoteText);
          setNote(copied ? 'Bu cihaza kopyalandı.' : 'Kopyalanamadı; metni elle seçip kopyalayın.');
        }}
        className={`mt-1 ${button}`}
      >
        <Copy className="h-4 w-4" />
        Bu cihaza kopyala
      </button>
      {note && <p className="mt-2 text-xs text-muted-foreground" role="status">{note}</p>}
    </div>
  );
}
