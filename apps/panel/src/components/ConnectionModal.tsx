'use client';

import React, { useEffect, useRef, useState } from 'react';
import { useWebRTC } from './WebRTCProvider';
import { useAppStore } from '@/store';
import { useWebRTCStats } from '@/hooks/useWebRTCStats';
import { X, Maximize2, Minimize2, Camera, Download, Clipboard, Monitor, Settings, Wifi, WifiOff, Volume2, VolumeX, RotateCcw, AlertTriangle, Gauge, Cpu } from 'lucide-react';

interface ConnectionModalProps {
  // Controlled by store
}

export function ConnectionModal() {
  const { selectedComputerId, setSelectedComputerId, getComputer, getConnection, addNotification } = useAppStore();
  const { peerConnections, dataChannels, disconnect, sendInput, requestScreenshot, toggleFullscreen, setQuality } = useWebRTC();
  const [isFullscreen, setIsFullscreen] = useState(false);
  const [quality, setQualityState] = useState<'low' | 'medium' | 'high'>('high');
  const [audioEnabled, setAudioEnabled] = useState(true);
  const videoRef = useRef<HTMLVideoElement>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);

  const computer = selectedComputerId ? getComputer(selectedComputerId) : null;
  const connection = selectedComputerId ? getConnection(selectedComputerId) : null;
  const pc = selectedComputerId ? peerConnections.get(selectedComputerId) : null;

  // WebRTC stats monitoring
  const { stats: webrtcStats, isCollecting } = useWebRTCStats({
    peerConnection: pc ?? null,
    enabled: !!pc,
    interval: 1000
  });

  // Attach video stream when track is available
  useEffect(() => {
    if (!pc || !videoRef.current) return;

    const handleTrack = (event: RTCTrackEvent) => {
      if (event.track.kind === 'video' && videoRef.current) {
        videoRef.current.srcObject = new MediaStream([event.track]);
        videoRef.current.play().catch(console.error);
      }
    };

    pc.addEventListener('track', handleTrack);

    // Check for existing remote streams
    pc.getReceivers().forEach((receiver) => {
      if (receiver.track?.kind === 'video' && videoRef.current) {
        videoRef.current.srcObject = new MediaStream([receiver.track]);
        videoRef.current.play().catch(console.error);
      }
    });

    return () => {
      pc.removeEventListener('track', handleTrack);
      if (videoRef.current?.srcObject) {
        (videoRef.current.srcObject as MediaStream).getTracks().forEach((t) => t.stop());
        videoRef.current.srcObject = null;
      }
    };
  }, [pc]);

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

  const handleKeyDown = (e: React.KeyboardEvent) => {
    // Send keyboard events to remote (matches agent protocol)
    if (selectedComputerId && dataChannels.has(selectedComputerId)) {
      const channels = dataChannels.get(selectedComputerId);
      const inputChannel = channels?.get('input');
      if (inputChannel?.readyState === 'open') {
        // Send key event - KeyDown = 0x05
        // Format: [type(1), virtualKey(2), scanCode(2), extended(1)]
        const data = new ArrayBuffer(6);
        const view = new DataView(data);
        view.setUint8(0, 5); // KeyDown = 0x05
        view.setUint16(1, e.keyCode || 0, true); // virtualKey
        view.setUint16(3, 0, true); // scanCode (0 = use MapVirtualKey)
        view.setUint8(5, e.location === KeyboardEvent.DOM_KEY_LOCATION_RIGHT ? 1 : 0); // extended
        inputChannel.send(data);
      }
    }
  };

  const handleKeyUp = (e: React.KeyboardEvent) => {
    if (selectedComputerId && dataChannels.has(selectedComputerId)) {
      const channels = dataChannels.get(selectedComputerId);
      const inputChannel = channels?.get('input');
      if (inputChannel?.readyState === 'open') {
        // Send key event - KeyUp = 0x06
        const data = new ArrayBuffer(6);
        const view = new DataView(data);
        view.setUint8(0, 6); // KeyUp = 0x06
        view.setUint16(1, e.keyCode || 0, true);
        view.setUint16(3, 0, true);
        view.setUint8(5, e.location === KeyboardEvent.DOM_KEY_LOCATION_RIGHT ? 1 : 0);
        inputChannel.send(data);
      }
    }
  };

  const handleMouseMove = (e: React.MouseEvent<HTMLVideoElement>) => {
    if (!selectedComputerId || !videoRef.current) return;

    const video = videoRef.current;
    const rect = video.getBoundingClientRect();
    const x = ((e.clientX - rect.left) / rect.width) * video.videoWidth;
    const y = ((e.clientY - rect.top) / rect.height) * video.videoHeight;

    const channels = dataChannels.get(selectedComputerId);
    const inputChannel = channels?.get('input');
    if (inputChannel?.readyState === 'open') {
      const data = new ArrayBuffer(9);
      const view = new DataView(data);
      view.setUint8(0, 1); // MouseMove = 0x01
      view.setInt32(1, Math.round(x), true);
      view.setInt32(5, Math.round(y), true);
      inputChannel.send(data);
    }
  };

  const handleMouseDown = (e: React.MouseEvent<HTMLVideoElement>, button: number) => {
    if (!selectedComputerId) return;

    const channels = dataChannels.get(selectedComputerId);
    const inputChannel = channels?.get('input');
    if (inputChannel?.readyState === 'open') {
      const data = new ArrayBuffer(2);
      const view = new DataView(data);
      view.setUint8(0, 2); // MouseDown = 0x02
      view.setUint8(1, button); // 0=left, 1=right, 2=middle
      inputChannel.send(data);
    }
  };

  const handleMouseUp = (e: React.MouseEvent<HTMLVideoElement>, button: number) => {
    if (!selectedComputerId) return;

    const channels = dataChannels.get(selectedComputerId);
    const inputChannel = channels?.get('input');
    if (inputChannel?.readyState === 'open') {
      const data = new ArrayBuffer(2);
      const view = new DataView(data);
      view.setUint8(0, 3); // MouseUp = 0x03
      view.setUint8(1, button);
      inputChannel.send(data);
    }
  };

  const handleWheel = (e: React.WheelEvent<HTMLVideoElement>) => {
    if (!selectedComputerId) return;

    const channels = dataChannels.get(selectedComputerId);
    const inputChannel = channels?.get('input');
    if (inputChannel?.readyState === 'open') {
      const data = new ArrayBuffer(9);
      const view = new DataView(data);
      view.setUint8(0, 4); // MouseWheel = 0x04
      view.setInt32(1, Math.round(e.deltaX), true);
      view.setInt32(5, Math.round(e.deltaY), true);
      inputChannel.send(data);
    }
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
    <div className={`fixed inset-0 z-50 flex flex-col ${isFullscreen ? 'fullscreen' : ''}`}>
      {/* Header Bar */}
      <div className="h-14 bg-card/95 backdrop-blur-sm border-b border-border flex items-center justify-between px-4 z-10">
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
            onClick={() => setAudioEnabled(!audioEnabled)}
            className="p-2 rounded-lg hover:bg-accent transition-colors"
            aria-label={audioEnabled ? 'Sesi kapat' : 'Sesi aç'}
          >
            {audioEnabled ? <Volume2 className="w-5 h-5" /> : <VolumeX className="w-5 h-5" />}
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

      {/* Video Area */}
      <div className="flex-1 relative bg-black overflow-hidden">
        <canvas ref={canvasRef} className="hidden" />

        <video
          ref={videoRef}
          className="video-element"
          autoPlay
          playsInline
          onMouseMove={handleMouseMove}
          onMouseDown={(e) => handleMouseDown(e, 0)}
          onMouseUp={(e) => handleMouseUp(e, 0)}
          onContextMenu={handleContextMenu}
          onWheel={handleWheel}
          onKeyDown={handleKeyDown}
          onKeyUp={handleKeyUp}
          tabIndex={0}
          style={{ cursor: 'crosshair' }}
        />

        {/* Connection Status Overlay */}
        {!connection || connection.status !== 'connected' ? (
          <div className="absolute inset-0 flex items-center justify-center bg-black/80 z-10">
            <div className="text-center p-8">
              <div className="w-16 h-16 mx-auto mb-4 border-4 border-primary/30 border-t-primary rounded-full animate-spin" />
              <p className="text-lg text-white">
                {connection?.status === 'connecting' ? 'Bağlanıyor...' :
                 connection?.status === 'failed' ? 'Bağlantı başarısız' :
                 'Bağlantı bekleniyor...'}
              </p>
              {connection?.error && (
                <p className="text-red-400 text-sm mt-2">{connection.error}</p>
              )}
            </div>
          </div>
        ) : null}

        {/* Stats Overlay (Dev + Production) */}
        {(process.env.NODE_ENV === 'development' || webrtcStats) && (connection?.status === 'connected' || webrtcStats) && (
          <div className="absolute bottom-4 left-4 bg-black/70 text-white text-xs p-2 rounded font-mono pointer-events-none">
            {webrtcStats ? (
              <React.Fragment>
                <div className="flex items-center gap-1 mb-1">
                  <Gauge className="w-3 h-3" />
                  <span className="font-medium">WebRTC Stats</span>
                  <span className={`px-1.5 py-0.5 rounded text-xs ${
                    webrtcStats.quality === 'excellent' ? 'bg-green-500' :
                    webrtcStats.quality === 'good' ? 'bg-blue-500' :
                    webrtcStats.quality === 'fair' ? 'bg-yellow-500' : 'bg-red-500'
                  }`}>
                    {webrtcStats.quality}
                  </span>
                </div>
                <div className="grid grid-cols-2 gap-2 text-xs">
                  <div><span className="text-muted-foreground">Latency:</span> {webrtcStats.rtt}ms</div>
                  <div><span className="text-muted-foreground">Jitter:</span> {webrtcStats.jitter}ms</div>
                  <div><span className="text-muted-foreground">Packet Loss:</span> {(webrtcStats.packetLoss * 100).toFixed(2)}%</div>
                  <div><span className="text-muted-foreground">FPS:</span> {webrtcStats.videoFps}</div>
                  <div><span className="text-muted-foreground">Bitrate:</span> {webrtcStats.videoBitrate} kbps</div>
                  <div><span className="text-muted-foreground">Resolution:</span> {webrtcStats.videoWidth}x{webrtcStats.videoHeight}</div>
                  <div><span className="text-muted-foreground">Codec:</span> {webrtcStats.videoCodec.toUpperCase()}</div>
                  <div><span className="text-muted-foreground">ICE:</span> {webrtcStats.iceState || 'N/A'}</div>
                </div>
                {webrtcStats.audioBitrate > 0 && (
                  <div className="mt-1 border-t border-white/20 pt-1">
                    <div className="flex items-center gap-1 text-xs">
                      <span className="text-muted-foreground">Audio:</span>
                      <span>{webrtcStats.audioBitrate} kbps ({webrtcStats.audioCodec.toUpperCase()})</span>
                    </div>
                  </div>
                )}
              </React.Fragment>
            ) : (
              <React.Fragment>
                <div className="flex items-center gap-1 mb-1">
                  <Gauge className="w-3 h-3" />
                  <span className="font-medium">Legacy Stats</span>
                </div>
                <div className="grid grid-cols-2 gap-2 text-xs">
                  <div><span className="text-muted-foreground">Latency:</span> {connection?.latency ?? 0}ms</div>
                  <div><span className="text-muted-foreground">Bitrate:</span> {(((connection?.bitrate ?? 0) / 1_000_000).toFixed(1))} Mbps</div>
                  <div><span className="text-muted-foreground">FPS:</span> {connection?.fps ?? 0}</div>
                  <div><span className="text-muted-foreground">Quality:</span> {connection?.quality ?? 'unknown'}</div>
                </div>
              </React.Fragment>
            )}
          </div>
        )}
      </div>

      {/* Toolbar (Bottom) */}
      <div className="h-14 bg-card/95 backdrop-blur-sm border-t border-border flex items-center justify-center gap-2 px-4 z-10">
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
          onClick={() => setAudioEnabled(!audioEnabled)}
          className="p-2 rounded-lg hover:bg-accent transition-colors"
          title={audioEnabled ? 'Sesi kapat' : 'Sesi aç'}
        >
          {audioEnabled ? <Volume2 className="w-5 h-5" /> : <VolumeX className="w-5 h-5" />}
        </button>
      </div>
    </div>
  );
}