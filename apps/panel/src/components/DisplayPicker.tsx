'use client';

import { useEffect, useRef, useState } from 'react';
import { Loader2, Monitor } from 'lucide-react';
import { arrangeDisplays, displayTitle, type RemoteDisplay } from '@/lib/displays';

/** The agent usually switches within half a second; after this the choice counts as not done. */
export const SWITCH_WAIT_MS = 4000;
/** The drawing of the remote desktop fits in this box, in pixels. */
const MAP = { width: 248, height: 120 };

interface DisplayPickerProps {
  displays: RemoteDisplay[] | undefined;
  /** The id of the screen in the picture. */
  shown: string | undefined;
  onSelect: (id: string) => void;
  /** The size and shape of the button, to match its neighbours in the bar. */
  className: string;
}

/** Chooses which of the remote computer's screens to see. Nothing to choose, nothing shown. */
export function DisplayPicker({ displays, shown, onSelect, className }: DisplayPickerProps) {
  const [open, setOpen] = useState(false);
  // The choice the agent has not shown yet.
  const [pending, setPending] = useState<string | null>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!pending) return;
    if (pending === shown) {
      setPending(null);
      return;
    }
    const timer = setTimeout(() => setPending(null), SWITCH_WAIT_MS);
    return () => clearTimeout(timer);
  }, [pending, shown]);

  if (!displays || displays.length < 2) return null;

  const current = displays.findIndex((d) => d.id === (pending ?? shown));
  const map = arrangeDisplays(displays);
  const mapWidth = Math.min(MAP.width, MAP.height * map.aspect);

  const choose = (id: string) => {
    setOpen(false);
    if (id === shown && !pending) return;
    setPending(id);
    onSelect(id);
  };

  return (
    <div
      onKeyDown={(e) => {
        if (e.key !== 'Escape' || !open) return;
        setOpen(false);
        buttonRef.current?.focus();
      }}
    >
      <button
        ref={buttonRef}
        type="button"
        onClick={() => setOpen(!open)}
        className={`relative ${className} ${open ? 'bg-accent' : ''}`}
        aria-label={current < 0 ? 'Ekran seç' : `Ekran seç: ${current + 1}, ${displayTitle(displays[current])}`}
        aria-expanded={open}
        aria-busy={!!pending}
      >
        {pending ? <Loader2 className="h-5 w-5 animate-spin" /> : <Monitor className="h-5 w-5" />}
        {!pending && current >= 0 && (
          <span className="absolute inset-0 flex items-center justify-center pb-1 text-[10px] font-bold leading-none" aria-hidden="true">
            {current + 1}
          </span>
        )}
      </button>

      {open && (
        <>
          {/* Covers the page only while no bar around it has a (backdrop) filter: that would confine it. */}
          <div className="fixed inset-0" onClick={() => setOpen(false)} aria-hidden="true" />
          <div className="absolute right-1 top-full mt-1 max-h-[70vh] w-72 max-w-[calc(100vw-0.5rem)] overflow-y-auto rounded-lg border border-border bg-card p-1 shadow-lg">
            {/* The list below says the same to a screen reader. */}
            <div className="flex justify-center px-2 py-3" aria-hidden="true">
              <div className="relative" style={{ width: mapWidth, height: mapWidth / map.aspect }}>
                {map.boxes.map((box, index) => (
                  <div
                    key={box.id}
                    data-testid="display-box"
                    onClick={() => choose(box.id)}
                    className="absolute cursor-pointer p-0.5 touch-manipulation"
                    style={{ left: `${box.left}%`, top: `${box.top}%`, width: `${box.width}%`, height: `${box.height}%` }}
                  >
                    <div
                      className={`flex h-full w-full items-center justify-center rounded border text-sm font-semibold ${
                        index === current ? 'border-primary bg-primary text-primary-foreground' : 'border-border bg-muted text-muted-foreground'
                      }`}
                    >
                      {index + 1}
                    </div>
                  </div>
                ))}
              </div>
            </div>
            <div role="radiogroup" aria-label="Görülecek ekran" className="border-t border-border pt-1">
              {displays.map((display, index) => (
                <button
                  key={display.id}
                  type="button"
                  role="radio"
                  aria-checked={index === current}
                  onClick={() => choose(display.id)}
                  className={`flex min-h-11 w-full items-center gap-3 rounded-md px-3 py-2 text-left touch-manipulation hover:bg-accent ${
                    index === current ? 'bg-primary/10' : ''
                  }`}
                >
                  <span className={`w-4 shrink-0 text-center text-sm font-semibold ${index === current ? 'text-primary' : ''}`}>{index + 1}</span>
                  <span className="min-w-0">
                    <span className="block truncate text-sm font-medium">{displayTitle(display)}</span>
                    <span className="block text-xs text-muted-foreground">
                      {display.primary && 'Ana ekran · '}
                      {display.width}x{display.height}
                    </span>
                  </span>
                </button>
              ))}
            </div>
          </div>
        </>
      )}
    </div>
  );
}
