'use client';

import { useCallback, useMemo, useRef, useState } from 'react';
import { arrange, moveBeside, snap, type Box, type Side } from '@/lib/desk';
import type { KvmScreen } from '@/lib/kvm';

export interface DeskComputer extends Box {
  name: string;
  /** Its monitors, relative to the box. */
  screens: KvmScreen[];
  /** Whether the mouse can go there now. */
  works: boolean;
}

interface Props {
  computers: DeskComputer[];
  onMove: (boxes: Box[]) => void;
}

const PADDING = 16;
/** Edges this close on the screen are pulled together (pixels). */
const SNAP = 12;
const KEYS: Record<string, Side> = { ArrowLeft: 'left', ArrowRight: 'right', ArrowUp: 'up', ArrowDown: 'down' };

/** The computers as they stand on the desk. They are dragged, or moved with the arrow keys. */
export function KvmDesk({ computers, onMove }: Props) {
  const [width, setWidth] = useState(600);
  const [drag, setDrag] = useState<{ box: Box; from: Box; pointer: number; x: number; y: number } | null>(null);
  const observer = useRef<ResizeObserver | null>(null);

  const measure = useCallback((node: HTMLDivElement | null) => {
    observer.current?.disconnect();
    observer.current = null;
    if (!node || typeof ResizeObserver === 'undefined') return;
    observer.current = new ResizeObserver(([entry]) => setWidth(entry.contentRect.width));
    observer.current.observe(node);
  }, []);

  // Everything fits, with room around it to drag to. It stays as it is during a drag.
  const view = useMemo(() => {
    const right = Math.max(1920, ...computers.map((c) => c.x + c.width));
    const bottom = Math.max(1080, ...computers.map((c) => c.y + c.height));
    // On a phone the names have to stay readable, so there is less room and less height.
    const [height, room] = width < 480 ? [200, 0.2] : [300, 0.6];
    const scale = Math.min((width - 2 * PADDING) / (right * (1 + room)), (height - 2 * PADDING) / (bottom * (1 + room)));
    return { height, scale: Math.max(scale, 0.01), left: (width - right * scale) / 2, top: (height - bottom * scale) / 2 };
  }, [computers, width]);

  const start = (e: React.PointerEvent<HTMLElement>, box: Box) => {
    if (e.button !== 0) return;
    e.currentTarget.setPointerCapture(e.pointerId);
    setDrag({ box, from: box, pointer: e.pointerId, x: e.clientX, y: e.clientY });
  };

  const move = (e: React.PointerEvent) => {
    if (drag?.pointer !== e.pointerId) return;
    const x = drag.from.x + (e.clientX - drag.x) / view.scale;
    const y = drag.from.y + (e.clientY - drag.y) / view.scale;
    setDrag({ ...drag, box: snap({ ...drag.from, x, y }, computers, SNAP / view.scale) });
  };

  const drop = (e: React.PointerEvent) => {
    if (drag?.pointer !== e.pointerId) return;
    setDrag(null);
    if (e.type === 'pointercancel' || (drag.box.x === drag.from.x && drag.box.y === drag.from.y)) return;
    onMove(arrange(computers.map((c) => (c.id === drag.from.id ? { ...c, x: drag.box.x, y: drag.box.y } : c)), drag.from.id));
  };

  const key = (e: React.KeyboardEvent, id: string) => {
    const side = KEYS[e.key];
    if (!side) return;
    e.preventDefault();
    onMove(moveBeside(computers, id, side));
  };

  return (
    <div
      ref={measure}
      role="group"
      aria-label="Bilgisayarların masadaki yeri"
      className="relative w-full select-none overflow-hidden rounded-lg border border-border bg-muted/40"
      style={{ height: view.height }}
    >
      {computers.map((c) => {
        const dragged = drag?.from.id === c.id;
        const at = dragged ? drag.box : c;
        return (
          <button
            key={c.id}
            type="button"
            aria-label={`${c.name}: sürükleyin ya da ok tuşlarıyla yanındakinin öbür tarafına geçirin`}
            onPointerDown={(e) => start(e, c)}
            onPointerMove={move}
            onPointerUp={drop}
            onPointerCancel={drop}
            onKeyDown={(e) => key(e, c.id)}
            className={`absolute touch-none cursor-grab outline-none focus-visible:ring-2 focus-visible:ring-ring active:cursor-grabbing ${dragged ? 'z-10 opacity-80' : ''}`}
            style={{
              left: view.left + at.x * view.scale,
              top: view.top + at.y * view.scale,
              width: c.width * view.scale,
              height: c.height * view.scale,
            }}
          >
            {c.screens.map((s, i) => (
              <span
                key={i}
                className={`absolute rounded border-2 bg-card ${c.works ? 'border-green-600' : 'border-muted-foreground/50'}`}
                style={{ left: s.x * view.scale + 1, top: s.y * view.scale + 1, width: s.width * view.scale - 2, height: s.height * view.scale - 2 }}
              />
            ))}
            <span className="absolute inset-0 flex items-center justify-center p-0.5">
              <span className="max-w-full truncate rounded bg-card/90 px-0.5 text-[11px] font-medium sm:px-1.5 sm:py-0.5 sm:text-xs">{c.name}</span>
            </span>
          </button>
        );
      })}
    </div>
  );
}
