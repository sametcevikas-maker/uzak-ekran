'use client';

import { useState } from 'react';
import {
  Activity,
  ChevronUp,
  Eye,
  Hand,
  Keyboard,
  Maximize2,
  Minimize2,
  MousePointer2,
  Volume2,
  VolumeX,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import type { TouchMode } from '@/hooks/useTouchControl';
import type { RemoteDisplay } from '@/lib/displays';
import { DisplayPicker } from './DisplayPicker';

const MODES: { id: TouchMode; label: string; help: string; icon: typeof Eye }[] = [
  {
    id: 'pointer',
    label: 'İmleç',
    help: 'Parmağını sürükle, imleç gider. Dokun: tıkla. Basılı tut: sağ tık. Basılı tutup sürükle: taşı.',
    icon: MousePointer2,
  },
  { id: 'touch', label: 'Dokunma', help: 'Dokunduğun yere tıklar. Sürükle: sayfayı kaydır. Basılı tut: sağ tık.', icon: Hand },
  { id: 'view', label: 'Yalnız izle', help: 'Bilgisayara hiçbir şey gitmez. Sürükle ve yakınlaştır.', icon: Eye },
];

interface TouchBarProps {
  name: string;
  mode: TouchMode;
  onModeChange: (mode: TouchMode) => void;
  /** The remote computer's screens. Undefined where there is no choice (the private mode, an older agent). */
  displays?: RemoteDisplay[];
  shownDisplay?: string;
  onDisplay?: (id: string) => void;
  keyboardOpen: boolean;
  onKeyboard: () => void;
  zoomed: boolean;
  onZoom: () => void;
  audioOn: boolean;
  onAudio: () => void;
  /** Undefined where the browser has no full screen for pages (iPhone). */
  onFullscreen?: () => void;
  fullscreen: boolean;
  /** Undefined where there are no figures to show (the private mode). */
  showStats?: boolean;
  onStats?: () => void;
  /** More entries for the menu. */
  actions?: { label: string; icon: typeof Eye; onSelect: () => void }[];
  onHide: () => void;
  onClose: () => void;
}

/** The remote screen's only bar on a phone; everything else is picture. */
export function TouchBar(props: TouchBarProps) {
  const [menuOpen, setMenuOpen] = useState(false);
  const mode = MODES.find((m) => m.id === props.mode) ?? MODES[0];
  const ModeIcon = mode.icon;
  const button = 'flex h-11 w-11 shrink-0 items-center justify-center rounded-lg touch-manipulation active:bg-accent';

  return (
    <div className="relative z-30 flex h-12 shrink-0 items-center border-b border-border bg-card px-1">
      <button type="button" onClick={props.onClose} className={button} aria-label="Bağlantıyı kes">
        <X className="h-5 w-5" />
      </button>
      <span className="min-w-0 flex-1 truncate px-1 text-sm font-semibold">{props.name}</span>

      {props.onDisplay && (
        // Keeps the focus on the text field: losing it closes the keyboard.
        <div onMouseDown={(e) => e.preventDefault()}>
          <DisplayPicker displays={props.displays} shown={props.shownDisplay} onSelect={props.onDisplay} className={button} />
        </div>
      )}
      <button
        type="button"
        onClick={() => setMenuOpen(!menuOpen)}
        className={`${button} ${menuOpen ? 'bg-accent' : ''}`}
        aria-label={`Dokunma biçimi: ${mode.label}`}
        aria-expanded={menuOpen}
      >
        <ModeIcon className="h-5 w-5" />
      </button>
      {props.mode !== 'view' && (
        <button
          type="button"
          // Keeps the focus on the text field, so that a second tap can close the keyboard.
          onMouseDown={(e) => e.preventDefault()}
          onClick={props.onKeyboard}
          className={`${button} ${props.keyboardOpen ? 'text-primary' : ''}`}
          aria-label={props.keyboardOpen ? 'Klavyeyi kapat' : 'Klavyeyi aç'}
        >
          <Keyboard className="h-5 w-5" />
        </button>
      )}
      <button
        type="button"
        onMouseDown={(e) => e.preventDefault()}
        onClick={props.onZoom}
        className={button}
        aria-label={props.zoomed ? 'Tüm ekranı göster' : 'Yakınlaştır'}
      >
        {props.zoomed ? <ZoomOut className="h-5 w-5" /> : <ZoomIn className="h-5 w-5" />}
      </button>
      <button type="button" onClick={props.onAudio} className={button} aria-label={props.audioOn ? 'Sesi kapat' : 'Sesi aç'}>
        {props.audioOn ? <Volume2 className="h-5 w-5" /> : <VolumeX className="h-5 w-5" />}
      </button>
      {props.onFullscreen && (
        <button
          type="button"
          onClick={props.onFullscreen}
          className={button}
          aria-label={props.fullscreen ? 'Tam ekrandan çık' : 'Tam ekran'}
        >
          {props.fullscreen ? <Minimize2 className="h-5 w-5" /> : <Maximize2 className="h-5 w-5" />}
        </button>
      )}
      <button type="button" onClick={props.onHide} className={button} aria-label="Çubuğu gizle">
        <ChevronUp className="h-5 w-5" />
      </button>

      {menuOpen && (
        <>
          <div className="fixed inset-0" onClick={() => setMenuOpen(false)} aria-hidden="true" />
          <div className="absolute right-1 top-full mt-1 max-h-[70vh] w-72 max-w-[calc(100vw-0.5rem)] overflow-y-auto rounded-lg border border-border bg-card p-1 shadow-lg">
            <div role="radiogroup" aria-label="Dokunma biçimi">
              {MODES.map(({ id, label, help, icon: Icon }) => (
                <button
                  key={id}
                  type="button"
                  role="radio"
                  aria-checked={id === props.mode}
                  onClick={() => {
                    props.onModeChange(id);
                    setMenuOpen(false);
                  }}
                  className={`flex w-full items-start gap-3 rounded-md px-3 py-2.5 text-left ${id === props.mode ? 'bg-primary/10' : ''}`}
                >
                  <Icon className={`mt-0.5 h-5 w-5 shrink-0 ${id === props.mode ? 'text-primary' : ''}`} />
                  <span>
                    <span className="block text-sm font-medium">{label}</span>
                    <span className="block text-xs text-muted-foreground">{help}</span>
                  </span>
                </button>
              ))}
            </div>
            {props.onStats && (
              <button
                type="button"
                role="switch"
                aria-checked={!!props.showStats}
                onClick={props.onStats}
                className="mt-1 flex w-full items-center gap-3 border-t border-border px-3 py-2.5 text-left text-sm"
              >
                <Activity className={`h-5 w-5 shrink-0 ${props.showStats ? 'text-primary' : ''}`} />
                Bağlantı bilgisi
              </button>
            )}
            {props.actions && (
              <div className="mt-1 border-t border-border pt-1">
                {props.actions.map(({ label, icon: Icon, onSelect }) => (
                  <button
                    key={label}
                    type="button"
                    onClick={() => {
                      setMenuOpen(false);
                      onSelect();
                    }}
                    className="flex w-full items-center gap-3 rounded-md px-3 py-2.5 text-left text-sm active:bg-accent"
                  >
                    <Icon className="h-5 w-5 shrink-0" />
                    {label}
                  </button>
                ))}
              </div>
            )}
          </div>
        </>
      )}
    </div>
  );
}
