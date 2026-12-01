'use client';

import { useAppStore } from '@/store';
import { Camera, Download, Trash2, Check, Copy, RotateCcw, Maximize2, Minimize2, X } from 'lucide-react';
import { useState } from 'react';

export function ScreenshotPanel() {
  const { screenshots, removeScreenshot } = useAppStore();
  const [selectedScreenshot, setSelectedScreenshot] = useState<string | null>(null);

  if (screenshots.length === 0) {
    return (
      <div className="flex h-full items-center justify-center">
        <div className="text-center">
          <Camera className="w-16 h-16 mx-auto text-muted-foreground/50 mb-4" />
          <h3 className="text-lg font-medium mb-1">Henüz ekran görüntüsü yok</h3>
          <p className="text-muted-foreground">
            Bağlı bir bilgisayardan araç çubuğundaki kamera ikonuna tıklayarak ekran görüntüsü alın.
          </p>
        </div>
      </div>
    );
  }

  return (
    <div className="h-full flex flex-col">
      <div className="flex items-center justify-between mb-6">
        <div>
          <h2 className="text-2xl font-bold">Ekran Görüntüleri</h2>
          <p className="text-muted-foreground">{screenshots.length} görüntü</p>
        </div>
      </div>

      {/* Modal for fullscreen view */}
      {selectedScreenshot && (
        <ScreenshotModal
          screenshot={screenshots.find((s) => s.id === selectedScreenshot)!}
          onClose={() => setSelectedScreenshot(null)}
        />
      )}

      {/* Grid */}
      <div className="flex-1 overflow-auto">
        <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
          {screenshots.map((screenshot) => (
            <ScreenshotCard
              key={screenshot.id}
              screenshot={screenshot}
              onClick={() => setSelectedScreenshot(screenshot.id)}
              onDelete={() => removeScreenshot(screenshot.id)}
            />
          ))}
        </div>
      </div>
    </div>
  );
}

function ScreenshotCard({
  screenshot,
  onClick,
  onDelete,
}: {
  screenshot: any;
  onClick: () => void;
  onDelete: () => void;
}) {
  return (
    <div className="bg-card border border-border rounded-xl overflow-hidden group" onClick={onClick}>
      <div className="relative aspect-video bg-black overflow-hidden">
        <img
          src={screenshot.dataUrl}
          alt={`Screenshot of ${screenshot.computerId}`}
          className="w-full h-full object-cover transition-transform duration-300 group-hover:scale-105"
          loading="lazy"
        />
        <div className="absolute inset-0 bg-black/50 flex items-center justify-center opacity-0 group-hover:opacity-100 transition-opacity">
          <Maximize2 className="w-8 h-8 text-white" />
        </div>
      </div>

      <div className="p-3 space-y-2">
        <div className="flex items-center justify-between text-xs text-muted-foreground">
          <span>ID: {screenshot.computerId.substring(0, 8)}...</span>
          <span>{new Date(screenshot.timestamp).toLocaleString()}</span>
        </div>

        <div className="flex items-center justify-between">
          <span className="text-sm font-mono text-muted-foreground">
            {screenshot.width} × {screenshot.height}
          </span>

          <div className="flex items-center gap-1">
            <button
              onClick={(e) => { e.stopPropagation(); onDelete(); }}
              className="p-1.5 rounded hover:bg-accent transition-colors text-muted-foreground hover:text-destructive"
              title="Sil"
            >
              <Trash2 className="w-4 h-4" />
            </button>
            <button
              onClick={(e) => { e.stopPropagation(); navigator.clipboard.writeText(screenshot.dataUrl); }}
              className="p-1.5 rounded hover:bg-accent transition-colors text-muted-foreground hover:text-primary"
              title="Kopyala"
            >
              <Copy className="w-4 h-4" />
            </button>
            <a
              href={screenshot.dataUrl}
              download={`screenshot-${screenshot.computerId.substring(0, 8)}-${Date.now()}.png`}
              onClick={(e) => e.stopPropagation()}
              className="p-1.5 rounded hover:bg-accent transition-colors text-muted-foreground hover:text-green-500"
              title="İndir"
            >
              <Download className="w-4 h-4" />
            </a>
          </div>
        </div>
      </div>
    </div>
  );
}

function ScreenshotModal({
  screenshot,
  onClose,
}: {
  screenshot: any;
  onClose: () => void;
}) {
  const [scale, setScale] = useState(1);
  const [position, setPosition] = useState({ x: 0, y: 0 });
  const [dragging, setDragging] = useState(false);
  const dragStartRef = useRef({ x: 0, y: 0 });

  const handleWheel = (e: React.WheelEvent) => {
    e.preventDefault();
    setScale((prev) => Math.max(0.5, Math.min(3, prev - e.deltaY * 0.001)));
  };

  const handleMouseDown = (e: React.MouseEvent<HTMLDivElement>) => {
    if (scale > 1) {
      setDragging(true);
      dragStartRef.current = { x: e.clientX - position.x, y: e.clientY - position.y };
    }
  };

  const handleMouseMove = (e: React.MouseEvent<HTMLDivElement>) => {
    if (dragging && scale > 1) {
      setPosition({
        x: e.clientX - dragStartRef.current.x,
        y: e.clientY - dragStartRef.current.y,
      });
    }
  };

  const handleMouseUp = () => {
    setDragging(false);
  };

  // Native event handlers for window.addEventListener
  const handleWindowMouseMove = (e: MouseEvent) => {
    if (dragging && scale > 1) {
      setPosition({
        x: e.clientX - dragStartRef.current.x,
        y: e.clientY - dragStartRef.current.y,
      });
    }
  };

  const handleWindowMouseUp = () => {
    setDragging(false);
  };

  useEffect(() => {
    if (dragging) {
      window.addEventListener('mousemove', handleWindowMouseMove);
      window.addEventListener('mouseup', handleWindowMouseUp);
    }
    return () => {
      window.removeEventListener('mousemove', handleWindowMouseMove);
      window.removeEventListener('mouseup', handleWindowMouseUp);
    };
  }, [dragging]);

  const handleKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'Escape') onClose();
  };

  useEffect(() => {
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, []);

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/95"
      onClick={onClose}
    >
      <div
        className="relative max-w-[90vw] max-h-[90vh]"
        onClick={(e) => e.stopPropagation()}
        onWheel={handleWheel}
        onMouseDown={handleMouseDown}
        onMouseMove={handleMouseMove}
        onMouseUp={handleMouseUp}
        onMouseLeave={handleMouseUp}
      >
        <img
          src={screenshot.dataUrl}
          alt={`Screenshot of ${screenshot.computerId}`}
          style={{
            transform: `translate(${position.x}px, ${position.y}px) scale(${scale})`,
            transformOrigin: 'center center',
            maxWidth: '90vw',
            maxHeight: '90vh',
            cursor: scale > 1 ? (dragging ? 'grabbing' : 'grab') : 'zoom-in',
          }}
        />

        {/* Controls */}
        <div className="absolute bottom-4 left-1/2 -translate-x-1/2 flex items-center gap-2">
          <button
            onClick={(e) => { e.stopPropagation(); setScale(1); setPosition({ x: 0, y: 0 }); }}
            className="p-2 bg-black/70 text-white rounded-lg hover:bg-black/90 transition-colors"
            title="Sıfırla"
          >
            <RotateCcw className="w-5 h-5" />
          </button>
          <button
            onClick={(e) => { e.stopPropagation(); setScale((s) => Math.min(3, s * 1.2)); }}
            className="p-2 bg-black/70 text-white rounded-lg hover:bg-black/90 transition-colors"
            title="Yakınlaştır"
          >
            <Maximize2 className="w-5 h-5" />
          </button>
          <button
            onClick={(e) => { e.stopPropagation(); setScale((s) => Math.max(0.5, s / 1.2)); }}
            className="p-2 bg-black/70 text-white rounded-lg hover:bg-black/90 transition-colors"
            title="Uzaklaştır"
          >
            <Minimize2 className="w-5 h-5" />
          </button>
          <span className="px-3 py-1 bg-black/70 text-white rounded-lg text-sm font-mono">
            {Math.round(scale * 100)}%
          </span>
        </div>

        <button
          onClick={(e) => { e.stopPropagation(); onClose(); }}
          className="absolute top-4 right-4 p-2 bg-black/70 text-white rounded-full hover:bg-black/90 transition-colors"
        >
          <X className="w-6 h-6" />
        </button>
      </div>
    </div>
  );
}

import { useEffect, useRef } from 'react';