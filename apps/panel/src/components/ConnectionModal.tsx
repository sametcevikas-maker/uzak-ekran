'use client';

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useWebRTC } from './WebRTCProvider';
import { useAppStore } from '@/store';
import { agentKey, agentMouseButton, keyMessage, pointerToVideo, type AgentKey } from '@/lib/remoteInput';
import {
  inboundAudioCounters,
  inboundVideoCounters,
  summarizeAudio,
  summarizeReceive,
  type AudioReceiveSummary,
  type InboundAudioCounters,
  type InboundVideoCounters,
  type ReceiveSummary,
} from '@/lib/receiveStats';
import { playWithoutBuffering } from '@/lib/lowLatency';
import { FAST_MOVE_LABEL, MouseMoveSender, type MoveChannels } from '@/lib/mouseMoves';
import { TOUCH_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { useTouchControl, type TouchMode } from '@/hooks/useTouchControl';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { selectDisplayMessage } from '@/lib/displays';
import { DisplayPicker } from './DisplayPicker';
import { SoftKeyboard, type SoftKeyboardHandle } from './SoftKeyboard';
import { TouchBar } from './TouchBar';
import { ChevronDown, X, Maximize2, Minimize2, Camera, Download, Clipboard, Monitor, Settings, Wifi, WifiOff, Volume2, VolumeX, RotateCcw, AlertTriangle, Activity, Lock } from 'lucide-react';

interface ConnectionModalProps {
  // Controlled by store
}

export function ConnectionModal() {
  const {
    selectedComputerId,
    setSelectedComputerId,
    getComputer,
    addNotification,
    touchMode,
    setTouchMode,
    touchHintSeen,
    setTouchHintSeen,
    setPrivateComputerId,
  } = useAppStore();
  const { peerConnections, dataChannels, connections, disconnect, sendInput, requestScreenshot, toggleFullscreen, setQuality } = useWebRTC();
  const [isFullscreen, setIsFullscreen] = useState(false);
  const [quality, setQualityState] = useState<'low' | 'medium' | 'high'>('high');
  const [audioEnabled, setAudioEnabled] = useState(true);
  // The browser may refuse to start sound before the user clicks or types on the page.
  const [audioBlocked, setAudioBlocked] = useState(false);
  const videoRef = useRef<HTMLVideoElement>(null);
  const audioRef = useRef<HTMLAudioElement>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);
  // Phones and tablets: one small bar, gestures and the on-screen keyboard.
  const touchDevice = useMediaQuery(TOUCH_QUERY);
  const rootRef = useRef<HTMLDivElement>(null);
  const surfaceRef = useRef<HTMLDivElement>(null);
  const cursorRef = useRef<HTMLDivElement>(null);
  const keyboardRef = useRef<SoftKeyboardHandle>(null);
  const [keyboardOpen, setKeyboardOpen] = useState(false);
  const [barHidden, setBarHidden] = useState(false);

  const computer = selectedComputerId ? getComputer(selectedComputerId) : null;
  // Live connection state lives in WebRTCProvider, not in the store.
  const connection = selectedComputerId ? connections.get(selectedComputerId) : null;
  const pc = selectedComputerId ? peerConnections.get(selectedComputerId) : null;

  // Starts the remote computer's sound. Called again from a click or key press when the
  // browser's autoplay policy refused it.
  const playAudio = useCallback(() => {
    const audio = audioRef.current;
    if (!audio?.srcObject) return;
    audio.play().then(
      () => setAudioBlocked(false),
      (error: unknown) => {
        if (error instanceof DOMException && error.name === 'NotAllowedError') {
          setAudioBlocked(true);
        } else {
          console.warn('Could not play the remote audio', error);
        }
      },
    );
  }, []);

  // Attach the video and audio streams when their tracks are available. Sound plays in its
  // own element: if the browser blocks it, the picture still plays.
  useEffect(() => {
    if (!pc || !videoRef.current) return;

    const attach = (track: MediaStreamTrack) => {
      if (track.kind === 'video' && videoRef.current) {
        const receiver = pc.getReceivers().find((r) => r.track === track);
        if (receiver) playWithoutBuffering(receiver);
        videoRef.current.srcObject = new MediaStream([track]);
        videoRef.current.play().catch(console.error);
      } else if (track.kind === 'audio' && audioRef.current) {
        audioRef.current.srcObject = new MediaStream([track]);
        playAudio();
      }
    };

    const handleTrack = (event: RTCTrackEvent) => attach(event.track);

    pc.addEventListener('track', handleTrack);

    // Check for existing remote streams
    pc.getReceivers().forEach((receiver) => {
      if (receiver.track) attach(receiver.track);
    });

    const video = videoRef.current;
    const audio = audioRef.current;
    return () => {
      pc.removeEventListener('track', handleTrack);
      // The tracks belong to the session, which may go on without this window. Stopping one is
      // final: the window would show nothing but black when it is opened again.
      for (const element of [video, audio]) {
        if (element) element.srcObject = null;
      }
    };
  }, [pc, playAudio]);

  useEffect(() => {
    if (audioRef.current) audioRef.current.muted = !audioEnabled;
  }, [audioEnabled]);

  const audioOn = audioEnabled && !audioBlocked;
  const toggleAudio = () => {
    const audio = audioRef.current;
    if (audioOn) {
      setAudioEnabled(false);
      if (audio) audio.muted = true;
      return;
    }
    setAudioEnabled(true);
    if (audio) audio.muted = false;
    // This click lets the browser start the sound.
    playAudio();
  };

  // What the browser receives: shows whether a freeze is lost packets waiting for a
  // keyframe, or no packets at all.
  const [showStatsChoice, setShowStats] = useState<boolean | null>(null);
  // On a phone the line would cover a good part of the picture.
  const showStats = showStatsChoice ?? !touchDevice;
  const [receive, setReceive] = useState<ReceiveSummary | null>(null);
  const [audioReceive, setAudioReceive] = useState<AudioReceiveSummary | null>(null);
  useEffect(() => {
    // A new session starts from nothing: figures left from the previous one made a
    // stuck "Bağlanıyor..." look like a session that was receiving video.
    setReceive(null);
    setAudioReceive(null);
    if (!pc || !showStats) return;
    let prev: InboundVideoCounters | null = null;
    let prevAudio: InboundAudioCounters | null = null;
    let stopped = false;
    const timer = setInterval(async () => {
      try {
        const report = await pc.getStats();
        const stats = Array.from(report.values()) as Record<string, unknown>[];
        const audioCounters = inboundAudioCounters(stats);
        if (!stopped && audioCounters) {
          setAudioReceive(summarizeAudio(prevAudio, audioCounters));
          prevAudio = audioCounters;
        }
        const counters = inboundVideoCounters(stats);
        if (stopped || !counters) return;
        setReceive(summarizeReceive(prev, counters));
        prev = counters;
      } catch {
        // The connection closed between ticks.
      }
    }, 1000);
    return () => {
      stopped = true;
      clearInterval(timer);
    };
  }, [pc, showStats]);

  // Handle connection state changes
  useEffect(() => {
    if (!connection) return;

    if (connection.status === 'disconnected' || connection.status === 'failed') {
      if (connection.error) {
        addNotification({
          type: 'error',
          title: 'Bağlantı Kesildi',
          message: `${computer?.name || 'Bilgisayar'}: ${connection.error}`,
        });
      }
      setSelectedComputerId(null);
    }
  }, [connection, computer, addNotification, setSelectedComputerId]);

  const handleClose = () => {
    if (selectedComputerId) {
      disconnect(selectedComputerId);
    }
    setSelectedComputerId(null);
  };

  const handleScreenshot = () => {
    if (selectedComputerId) {
      requestScreenshot(selectedComputerId);
      addNotification({
        type: 'success',
        title: 'Ekran Görüntüsü',
        message: 'Ekran görüntüsü panonuza kopyalandı.',
      });
    }
  };

  const handleDownloadFrame = () => {
    if (videoRef.current && canvasRef.current) {
      const canvas = canvasRef.current;
      const video = videoRef.current;
      canvas.width = video.videoWidth;
      canvas.height = video.videoHeight;
      const ctx = canvas.getContext('2d');
      if (ctx) {
        ctx.drawImage(video, 0, 0);
        const link = document.createElement('a');
        link.download = `uzek-${computer?.name || 'screenshot'}-${Date.now()}.png`;
        link.href = canvas.toDataURL('image/png');
        link.click();
      }
    }
  };

  const handleQualityChange = (newQuality: 'low' | 'medium' | 'high') => {
    setQualityState(newQuality);
    if (selectedComputerId) {
      setQuality(selectedComputerId, newQuality);
    }
  };

  const sendToInputChannel = (data: ArrayBuffer): boolean => {
    if (!selectedComputerId) return false;
    const inputChannel = dataChannels.get(selectedComputerId)?.get('input');
    if (inputChannel?.readyState !== 'open') return false;
    inputChannel.send(data);
    return true;
  };

  // Keys and buttons pressed on the remote computer, so that they can be released when
  // the browser stops seeing them: otherwise a Windows key that opens the local Start
  // menu, or Alt+Tab, leaves the key held down over there and every later key press
  // becomes a shortcut.
  const heldKeysRef = useRef(new Map<string, AgentKey>());
  const heldButtonsRef = useRef(new Set<number>());

  const releaseHeldInput = () => {
    heldKeysRef.current.forEach((key) => sendToInputChannel(keyMessage(false, key)));
    heldKeysRef.current.clear();
    heldButtonsRef.current.forEach((button) => sendToInputChannel(new Uint8Array([0x03, button]).buffer));
    heldButtonsRef.current.clear();
  };
  const releaseHeldInputRef = useRef(releaseHeldInput);
  releaseHeldInputRef.current = releaseHeldInput;
  const sendToInputChannelRef = useRef(sendToInputChannel);
  sendToInputChannelRef.current = sendToInputChannel;

  useEffect(() => {
    // A button released outside the video (dragging out of it) still has to come up there.
    const onWindowMouseUp = (e: MouseEvent) => {
      if (e.target === videoRef.current) return;
      const button = agentMouseButton(e.button);
      if (button === null || !heldButtonsRef.current.has(button)) return;
      heldButtonsRef.current.delete(button);
      sendToInputChannelRef.current(new Uint8Array([0x03, button]).buffer);
    };
    const onWindowBlur = () => releaseHeldInputRef.current();
    window.addEventListener('mouseup', onWindowMouseUp);
    window.addEventListener('blur', onWindowBlur);
    return () => {
      window.removeEventListener('mouseup', onWindowMouseUp);
      window.removeEventListener('blur', onWindowBlur);
      releaseHeldInputRef.current();
    };
  }, [selectedComputerId]);

  const handleKeyDown = (e: React.KeyboardEvent) => {
    // Keys go to the remote computer, not to the browser (Tab, Backspace, Space, F5...).
    e.preventDefault();
    if (audioBlocked && audioEnabled) playAudio();
    const key = agentKey(e);
    if (sendToInputChannel(keyMessage(true, key))) {
      heldKeysRef.current.set(e.code || `vk${key.virtualKey}`, key);
    }
  };

  const handleKeyUp = (e: React.KeyboardEvent) => {
    e.preventDefault();
    const id = e.code || `vk${e.keyCode}`;
    // Release what was pressed, even if the layout changed in between.
    const key = heldKeysRef.current.get(id) ?? agentKey(e);
    heldKeysRef.current.delete(id);
    sendToInputChannel(keyMessage(false, key));
  };

  const handleDisplay = (id: string) => {
    // A button held down here would come up on the other screen.
    releaseHeldInput();
    sendToInputChannel(selectDisplayMessage(id));
    // The keyboard goes on to the remote computer. A phone's keyboard has its own field.
    if (!touchDevice) videoRef.current?.focus();
  };

  // One move per frame, the latest position; see lib/mouseMoves.
  const moveSenderRef = useRef<MouseMoveSender | null>(null);
  const moveChannelsRef = useRef<MoveChannels>({});
  moveChannelsRef.current = selectedComputerId
    ? { reliable: dataChannels.get(selectedComputerId)?.get('input'), fast: dataChannels.get(selectedComputerId)?.get(FAST_MOVE_LABEL) }
    : {};
  if (!moveSenderRef.current) moveSenderRef.current = new MouseMoveSender(() => moveChannelsRef.current);

  const pointerOnPicture = (e: React.MouseEvent<HTMLVideoElement>) => {
    const video = videoRef.current;
    if (!selectedComputerId || !video) return null;
    // The video is letterboxed (object-fit: contain): map onto the picture, not the element.
    return pointerToVideo(e.clientX, e.clientY, video.getBoundingClientRect(), video.videoWidth, video.videoHeight);
  };

  const pressButton = (button: number) => {
    // MouseDown = 0x02; agent buttons: 0=left, 1=right, 2=middle
    if (sendToInputChannel(new Uint8Array([0x02, button]).buffer)) {
      heldButtonsRef.current.add(button);
    }
  };

  const releaseButton = (button: number) => {
    heldButtonsRef.current.delete(button);
    sendToInputChannel(new Uint8Array([0x03, button]).buffer); // MouseUp = 0x03
  };

  /** Agent expects pixels (about 100 per wheel notch). */
  const sendWheel = (deltaX: number, deltaY: number) => {
    const data = new ArrayBuffer(9);
    const view = new DataView(data);
    view.setUint8(0, 4); // MouseWheel = 0x04
    view.setInt32(1, Math.round(deltaX), true);
    view.setInt32(5, Math.round(deltaY), true);
    sendToInputChannel(data);
  };

  // A laptop with a touchscreen has no bar to pick a mode on: a tap clicks where it lands.
  const mode: TouchMode = touchDevice ? touchMode : 'touch';
  const { zoomed, toggleZoom } = useTouchControl({
    surfaceRef,
    videoRef,
    cursorRef,
    mode,
    session: selectedComputerId ? pc ?? selectedComputerId : null,
    output: {
      move: (x, y) => moveSenderRef.current?.move(x, y),
      moveNow: (x, y) => moveSenderRef.current?.sendNow(x, y),
      button: (down, button) => (down ? pressButton(button) : releaseButton(button)),
      wheel: (deltaY) => sendWheel(0, deltaY),
    },
    onTouchEnd: () => {
      // As with a click: the browser lets sound start now.
      if (audioBlocked && audioEnabled) playAudio();
    },
  });
  const visibleArea = useVisibleArea(touchDevice && !!selectedComputerId);

  // Real full screen, where the browser offers it to pages (Android, not iPhone).
  const [browserFullscreen, setBrowserFullscreen] = useState(false);
  useEffect(() => {
    const update = () => setBrowserFullscreen(!!document.fullscreenElement);
    document.addEventListener('fullscreenchange', update);
    return () => document.removeEventListener('fullscreenchange', update);
  }, []);
  const toggleBrowserFullscreen = () => {
    const request = document.fullscreenElement ? document.exitFullscreen() : rootRef.current?.requestFullscreen();
    request?.catch((error: unknown) => console.warn('Full screen refused', error));
  };

  const handleMouseMove = (e: React.MouseEvent<HTMLVideoElement>) => {
    const point = pointerOnPicture(e);
    if (point) moveSenderRef.current?.move(point.x, point.y);
  };

  /** The position right now, on the reliable channel, ahead of a press or release. */
  const movePointerNow = (e: React.MouseEvent<HTMLVideoElement>) => {
    const point = pointerOnPicture(e);
    if (point) moveSenderRef.current?.sendNow(point.x, point.y);
  };

  const handleMouseDown = (e: React.MouseEvent<HTMLVideoElement>) => {
    // Keyboard events only reach the video while it has focus.
    videoRef.current?.focus();
    // A click lets the browser start sound it refused to autoplay.
    if (audioBlocked && audioEnabled) playAudio();
    const button = agentMouseButton(e.button);
    if (button === null) return;
    // Press where the pointer is, even if no move was sent since it entered the picture.
    movePointerNow(e);
    pressButton(button);
  };

  const handleMouseUp = (e: React.MouseEvent<HTMLVideoElement>) => {
    const button = agentMouseButton(e.button);
    if (button === null) return;
    // Release where the pointer is: a drag ends at the last position, not an older one.
    movePointerNow(e);
    releaseButton(button);
  };

  const handleWheel = (e: React.WheelEvent<HTMLVideoElement>) => {
    // Firefox may report lines or pages instead of pixels.
    const scale = e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 800 : 1;
    sendWheel(e.deltaX * scale, e.deltaY * scale);
  };

  const handleContextMenu = (e: React.MouseEvent) => {
    e.preventDefault();
  };

  if (!selectedComputerId || !computer) return null;

  const connectionQuality = connection?.quality || 'good';
  const qualityColors = {
    excellent: 'text-green-500',
    good: 'text-blue-500',
    fair: 'text-yellow-500',
    poor: 'text-red-500',
  };

  return (
    <div
      ref={rootRef}
      className={`fixed inset-0 z-50 flex flex-col ${isFullscreen ? 'fullscreen' : ''}`}
      // Above the on-screen keyboard, which covers the page instead of resizing it.
      style={visibleArea ? { top: visibleArea.top, height: visibleArea.height, bottom: 'auto' } : undefined}
    >
      {/* Header Bar */}
      {touchDevice ? !barHidden && (
        <TouchBar
          name={computer.name}
          mode={mode}
          onModeChange={setTouchMode}
          displays={connection?.displays}
          shownDisplay={connection?.shownDisplay}
          onDisplay={handleDisplay}
          keyboardOpen={keyboardOpen}
          onKeyboard={() => keyboardRef.current?.toggle()}
          zoomed={zoomed}
          onZoom={toggleZoom}
          audioOn={audioOn}
          onAudio={toggleAudio}
          onFullscreen={typeof document.documentElement.requestFullscreen === 'function' ? toggleBrowserFullscreen : undefined}
          fullscreen={browserFullscreen}
          showStats={showStats}
          onStats={() => setShowStats(!showStats)}
          onHide={() => setBarHidden(true)}
          onClose={handleClose}
        />
      ) : (
      <div className="h-14 bg-card border-b border-border flex items-center justify-between px-4 z-30">
        <div className="flex items-center gap-4">
          <button
            onClick={handleClose}
            className="p-2 rounded-lg hover:bg-accent transition-colors"
            aria-label="Kapat"
          >
            <X className="w-5 h-5" />
          </button>

          <div className="flex items-center gap-3">
            <div className="w-10 h-10 rounded-lg bg-primary/10 flex items-center justify-center">
              <Monitor className="w-5 h-5 text-primary" />
            </div>
            <div>
              <h3 className="font-semibold">{computer.name}</h3>
              <p className="text-xs text-muted-foreground">{computer.hostname} · {computer.os}</p>
            </div>
          </div>

          {/* Connection Quality */}
          <div className="flex items-center gap-2 ml-4 px-3 py-1 rounded-full bg-muted">
            <span
              className={`w-2 h-2 rounded-full ${qualityColors[connectionQuality]}`}
            />
            <span className={`text-xs font-medium ${qualityColors[connectionQuality]}`}>
              {connectionQuality}
            </span>
            {connection?.latency && (
              <span className="text-xs text-muted-foreground">{connection.latency}ms</span>
            )}
            {connection?.bitrate && (
              <span className="text-xs text-muted-foreground">{(connection.bitrate / 1_000_000).toFixed(1)} Mbps</span>
            )}
            {connection?.fps && (
              <span className="text-xs text-muted-foreground">{connection.fps} fps</span>
            )}
          </div>
        </div>

        <div className="flex items-center gap-2">
          <div className="relative">
            <DisplayPicker
              displays={connection?.displays}
              shown={connection?.shownDisplay}
              onSelect={handleDisplay}
              className="p-2 rounded-lg hover:bg-accent transition-colors"
            />
          </div>

          {/* Quality Selector */}
          <select
            value={quality}
            onChange={(e) => handleQualityChange(e.target.value as any)}
            className="px-2 py-1 text-sm border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
            aria-label="Video kalitesi"
          >
            <option value="high">Yüksek (1080p/60fps)</option>
            <option value="medium">Orta (720p/30fps)</option>
            <option value="low">Düşük (480p/15fps)</option>
          </select>

          {/* Audio Toggle */}
          <button
            onClick={toggleAudio}
            className="p-2 rounded-lg hover:bg-accent transition-colors"
            aria-label={audioOn ? 'Sesi kapat' : 'Sesi aç'}
          >
            {audioOn ? <Volume2 className="w-5 h-5" /> : <VolumeX className="w-5 h-5" />}
          </button>

          {/* Receive statistics */}
          <button
            onClick={() => setShowStats(!showStats)}
            className={`p-2 rounded-lg hover:bg-accent transition-colors ${showStats ? 'text-primary' : ''}`}
            aria-label={showStats ? 'Bağlantı istatistiklerini gizle' : 'Bağlantı istatistiklerini göster'}
          >
            <Activity className="w-5 h-5" />
          </button>

          {/* Fullscreen Toggle */}
          <button
            onClick={() => {
              setIsFullscreen(!isFullscreen);
              if (selectedComputerId) toggleFullscreen(selectedComputerId);
            }}
            className="p-2 rounded-lg hover:bg-accent transition-colors"
            aria-label={isFullscreen ? 'Tam ekrandan çık' : 'Tam ekran'}
          >
            {isFullscreen ? <Minimize2 className="w-5 h-5" /> : <Maximize2 className="w-5 h-5" />}
          </button>

          {/* Screenshot */}
          <button
            onClick={handleScreenshot}
            className="p-2 rounded-lg hover:bg-accent transition-colors"
            aria-label="Ekran görüntüsü al"
          >
            <Camera className="w-5 h-5" />
          </button>

          {/* Download Frame */}
          <button
            onClick={handleDownloadFrame}
            className="p-2 rounded-lg hover:bg-accent transition-colors"
            aria-label="Kare indir"
          >
            <Download className="w-5 h-5" />
          </button>
        </div>
      </div>
      )}

      {/* Video Area */}
      <div ref={surfaceRef} className="flex-1 min-h-0 relative bg-black overflow-hidden touch-none select-none">
        <canvas ref={canvasRef} className="hidden" />

        <video
          ref={videoRef}
          className="video-element"
          autoPlay
          playsInline
          // Its sound plays in the <audio> below. Phones refuse to autoplay a video that is not muted.
          muted
          onMouseMove={handleMouseMove}
          onMouseDown={handleMouseDown}
          onMouseUp={handleMouseUp}
          onContextMenu={handleContextMenu}
          onWheel={handleWheel}
          onKeyDown={handleKeyDown}
          onKeyUp={handleKeyUp}
          onBlur={releaseHeldInput}
          tabIndex={0}
          style={{ cursor: 'crosshair' }}
        />

        {/* The pointer a finger moves; its tip is at the top left corner. */}
        <div ref={cursorRef} data-testid="touch-cursor" className="touch-cursor" style={{ display: 'none' }} aria-hidden="true">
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

        {touchDevice && !touchHintSeen && connection?.status === 'connected' && (
          <button
            type="button"
            onClick={() => setTouchHintSeen(true)}
            className="absolute inset-x-3 bottom-3 z-20 mx-auto max-w-sm rounded-lg bg-black/80 p-3 text-left text-sm text-white touch-manipulation"
          >
            <span className="block">Parmağını sürükle: imleci oynat</span>
            <span className="block">Dokun: tıkla · Basılı tut: sağ tık</span>
            <span className="block">İki parmak: kaydır, aç/kapa: yakınlaştır</span>
            <span className="mt-2 block font-semibold">Anladım</span>
          </button>
        )}

        {showStats && receive && connection?.status === 'connected' && (
          <div className="absolute bottom-2 left-2 z-10 rounded bg-black/60 px-2 py-1 font-mono text-xs text-white pointer-events-none">
            {receive.width}x{receive.height} · {receive.fps} fps · {receive.kbps} kbps · kayıp {receive.lostPackets} (%{receive.lostPercent}) ·
            kare isteği {receive.pli} · tam kare {receive.keyFrames} · donma {receive.freezes} ({receive.freezeSeconds} sn)
            {receive.rttMs > 0 && <> · gidiş-dönüş {receive.rttMs} ms</>} · tampon {receive.bufferMs} ms · çözme {receive.decodeMs} ms
            {audioReceive && <> · ses {audioReceive.kbps} kbps{audioReceive.lostPackets > 0 && ` (kayıp ${audioReceive.lostPackets})`}</>}
          </div>
        )}

        {/* The remote computer's sound; the browser may need a click before it plays. */}
        <audio ref={audioRef} autoPlay className="hidden" />
        {audioBlocked && audioEnabled && connection?.status === 'connected' && (
          <button
            onClick={playAudio}
            className="absolute top-3 left-1/2 -translate-x-1/2 z-20 flex items-center gap-2 rounded-full bg-black/70 px-4 py-2 text-sm text-white hover:bg-black/80"
          >
            <VolumeX className="w-4 h-4" />
            Uzak bilgisayarın sesini açmak için tıklayın
          </button>
        )}

        {/* Connection Status Overlay */}
        {!connection || connection.status !== 'connected' ? (
          <div className={`absolute inset-0 flex items-center justify-center z-10 ${connection?.reconnecting ? 'bg-black/40' : 'bg-black/80'}`}>
            <div className="text-center p-8">
              <div className="w-16 h-16 mx-auto mb-4 border-4 border-primary/30 border-t-primary rounded-full animate-spin" />
              <p className="text-lg text-white">
                {connection?.reconnecting ? 'Bağlantı koptu, yeniden bağlanıyor...' :
                 connection?.status === 'connecting' ? 'Bağlanıyor...' :
                 connection?.status === 'failed' ? 'Bağlantı başarısız' :
                 'Bağlantı bekleniyor...'}
              </p>
              {connection?.error && (
                <p className="text-red-400 text-sm mt-2">{connection.error}</p>
              )}
            </div>
          </div>
        ) : connection.screenAvailable === false ? (
          <LockedScreen
            onPrivate={() => {
              handleClose();
              setPrivateComputerId(selectedComputerId);
            }}
          />
        ) : null}

      </div>

      {touchDevice && (
        <SoftKeyboard
          ref={keyboardRef}
          onOpenChange={setKeyboardOpen}
          visible={visibleArea?.keyboard ?? false}
          send={(messages) => messages.forEach((m) => sendToInputChannel(m))}
        />
      )}

      {/* Toolbar (Bottom) */}
      {!touchDevice && <div className="h-14 bg-card/95 backdrop-blur-sm border-t border-border flex items-center justify-center gap-2 px-4 z-10">
        <div className="flex items-center gap-1">
          <kbd className="px-2 py-1 text-xs bg-muted rounded border border-border font-mono">Ctrl</kbd>
          <span className="px-1 text-muted-foreground">+</span>
          <kbd className="px-2 py-1 text-xs bg-muted rounded border border-border font-mono">Alt</kbd>
          <span className="px-1 text-muted-foreground">+</span>
          <kbd className="px-2 py-1 text-xs bg-muted rounded border border-border font-mono">Del</kbd>
          <span className="px-2 text-muted-foreground">Task Manager</span>
        </div>

        <div className="w-px h-6 bg-border mx-2" />

        <div className="flex items-center gap-1">
          <kbd className="px-2 py-1 text-xs bg-muted rounded border border-border font-mono">Win</kbd>
          <span className="px-1 text-muted-foreground">+</span>
          <kbd className="px-2 py-1 text-xs bg-muted rounded border border-border font-mono">L</kbd>
          <span className="px-2 text-muted-foreground">Kilitle</span>
        </div>

        <div className="w-px h-6 bg-border mx-2" />

        <button
          onClick={handleScreenshot}
          className="p-2 rounded-lg hover:bg-accent transition-colors"
          title="Ekran görüntüsü al"
        >
          <Camera className="w-5 h-5" />
        </button>

        <button
          onClick={() => { if (selectedComputerId) toggleFullscreen(selectedComputerId); setIsFullscreen(!isFullscreen); }}
          className="p-2 rounded-lg hover:bg-accent transition-colors"
          title={isFullscreen ? 'Tam ekrandan çık' : 'Tam ekran'}
        >
          {isFullscreen ? <Minimize2 className="w-5 h-5" /> : <Maximize2 className="w-5 h-5" />}
        </button>

        <button
          onClick={toggleAudio}
          className="p-2 rounded-lg hover:bg-accent transition-colors"
          title={audioEnabled ? 'Sesi kapat' : 'Sesi aç'}
        >
          {audioEnabled ? <Volume2 className="w-5 h-5" /> : <VolumeX className="w-5 h-5" />}
        </button>
      </div>}
    </div>
  );
}

/** After a private session ends, or a permission prompt closes, the screen is back within this time. */
const SCREEN_BACK_MS = 5000;

/** Covers the stand-in picture the agent sends while Windows keeps the screen to itself. */
function LockedScreen({ onPrivate }: { onPrivate: () => void }) {
  const [waited, setWaited] = useState(false);
  useEffect(() => {
    const timer = setTimeout(() => setWaited(true), SCREEN_BACK_MS);
    return () => clearTimeout(timer);
  }, []);

  return (
    <div className="absolute inset-0 z-10 flex items-center justify-center bg-black p-6">
      <div className="max-w-sm text-center text-white" role="status">
        {waited ? (
          <>
            <Lock className="mx-auto mb-4 h-12 w-12" />
            <p className="text-lg font-semibold">Bilgisayarın ekranı kilitli</p>
            <p className="mt-2 text-sm text-white/80">
              Windows kilitliyken ya da yönetici izni sorarken normal bağlantı ekranı gösteremez. Özel bağlanıp &quot;Normal
              bağlantıya geç&quot; seçeneğiyle ekranı açabilirsiniz.
            </p>
            <button
              type="button"
              onClick={onPrivate}
              className="mt-5 rounded-lg bg-primary px-5 py-2.5 font-medium text-primary-foreground touch-manipulation hover:bg-primary/90"
            >
              Özel bağlan
            </button>
          </>
        ) : (
          <>
            <div className="mx-auto mb-4 h-14 w-14 animate-spin rounded-full border-4 border-primary/30 border-t-primary" />
            <p className="text-lg">Bilgisayarın ekranı bekleniyor...</p>
          </>
        )}
      </div>
    </div>
  );
}
