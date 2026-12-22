'use client';

import { useEffect, useState } from 'react';
import { useAppStore } from '@/store';
import { useWebRTC } from './WebRTCProvider';
import { TOUCH_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { Monitor, Camera, Download, Clipboard, Maximize2, Minimize2, Volume2, VolumeX, Settings, X, MousePointer2, Keyboard, Wifi, WifiOff } from 'lucide-react';

export function Toolbar() {
  const { selectedComputerId, setSelectedComputerId } = useAppStore();
  const { dataChannels, connections, disconnect, requestScreenshot, toggleFullscreen, setQuality } = useWebRTC();
  const [visible, setVisible] = useState(false);
  const [isFullscreen, setIsFullscreen] = useState(false);
  const [audioEnabled, setAudioEnabled] = useState(true);
  const [quality, setQualityState] = useState<'low' | 'medium' | 'high'>('high');

  // Live connection state lives in WebRTCProvider, not in the store.
  const connection = selectedComputerId ? connections.get(selectedComputerId) : null;

  useEffect(() => {
    setVisible(!!selectedComputerId && connection?.status === 'connected');
  }, [selectedComputerId, connection]);

  // On a phone it would cover the picture; the remote screen has its own bar there.
  const touchDevice = useMediaQuery(TOUCH_QUERY);

  if (!visible || touchDevice) return null;

  const handleClose = () => {
    if (selectedComputerId) {
      disconnect(selectedComputerId);
    }
    setSelectedComputerId(null);
  };

  return (
    <div className="toolbar animate-slide-up">
      <div className="flex items-center gap-1">
        {/* Connection Status */}
        <div className="flex items-center gap-2 px-3 py-1 rounded-lg bg-muted">
          <span className="status-dot status-connected" />
          <span className="text-sm font-medium">Bağlı</span>
          <span className="text-xs text-muted-foreground">
            {connection?.latency}ms · {(connection?.bitrate || 0) / 1_000_000} Mbps
          </span>
        </div>

        <div className="w-px h-6 bg-border mx-1" />

        {/* Quality Selector */}
        <select
          value={quality}
          onChange={(e) => {
            setQualityState(e.target.value as any);
            if (selectedComputerId) setQuality(selectedComputerId, e.target.value as any);
          }}
          className="px-2 py-1 text-sm border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
          aria-label="Video kalitesi"
        >
          <option value="high">Yüksek</option>
          <option value="medium">Orta</option>
          <option value="low">Düşük</option>
        </select>

        <div className="w-px h-6 bg-border mx-1" />

        {/* Tool Buttons */}
        <button
          onClick={() => selectedComputerId && requestScreenshot(selectedComputerId)}
          className="toolbar-button"
          title="Ekran görüntüsü al (S)"
        >
          <Camera className="w-5 h-5" />
        </button>

        <button
          onClick={() => {
            if (selectedComputerId) toggleFullscreen(selectedComputerId);
            setIsFullscreen(!isFullscreen);
          }}
          className={`toolbar-button ${isFullscreen ? 'active' : ''}`}
          title={isFullscreen ? 'Tam ekrandan çık (F)' : 'Tam ekran (F)'}
        >
          {isFullscreen ? <Minimize2 className="w-5 h-5" /> : <Maximize2 className="w-5 h-5" />}
        </button>

        <button
          onClick={() => setAudioEnabled(!audioEnabled)}
          className={`toolbar-button ${!audioEnabled ? 'active' : ''}`}
          title={audioEnabled ? 'Sesi kapat' : 'Sesi aç'}
        >
          {audioEnabled ? <Volume2 className="w-5 h-5" /> : <VolumeX className="w-5 h-5" />}
        </button>

        <div className="w-px h-6 bg-border mx-1" />

        {/* Quick Actions */}
        <button className="toolbar-button" title="Klavye kısayolları">
          <Keyboard className="w-5 h-5" />
        </button>

        <button className="toolbar-button" title="Fare modu">
          <MousePointer2 className="w-5 h-5" />
        </button>

        <div className="w-px h-6 bg-border mx-1" />

        {/* Close Button */}
        <button
          onClick={handleClose}
          className="toolbar-button text-destructive hover:bg-destructive/10"
          title="Bağlantıyı kes"
        >
          <X className="w-5 h-5" />
        </button>
      </div>

      <style jsx>{`
        @keyframes slide-up {
          from {
            opacity: 0;
            transform: translateY(20px);
          }
          to {
            opacity: 1;
            transform: translateY(0);
          }
        }
        .animate-slide-up {
          animation: slide-up 0.2s ease-out;
        }
      `}</style>
    </div>
  );
}