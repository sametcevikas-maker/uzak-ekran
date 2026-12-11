'use client';

import React, { useCallback, useMemo, useRef, useState } from 'react';
import type { Screen, ScreenLayout } from '@/lib/synergy/types';
import {
  applyPlacements,
  normalizePlacements,
  overlaps,
  placementsOf,
  rect,
  snapPlacement,
  type Placement,
} from '@/lib/synergy/arrange';

interface SynergyLayoutEditorProps {
  layout: ScreenLayout;
  /** Called with a new layout (links recomputed, version raised) after every change. */
  onLayoutChange: (layout: ScreenLayout) => void;
  onRemoveScreen: (screenId: string) => void;
  /** Screens whose computer has an open connection. */
  onlineScreenIds?: Set<string>;
}

const CANVAS_HEIGHT = 320;
const CANVAS_PADDING = 24;
/** Snap distance on screen, in canvas pixels. */
const SNAP_PX = 12;

interface DragState {
  id: string;
  pointerId: number;
  startClientX: number;
  startClientY: number;
  origin: Placement;
  scale: number;
}

const ARROWS: Record<string, string> = { leftOf: '←', rightOf: '→', above: '↑', below: '↓' };

/**
 * Drag monitors to arrange them the way they stand on the desk. Edges snap
 * together; touching edges become the links the agents use to switch screens.
 */
export function SynergyLayoutEditor({ layout, onLayoutChange, onRemoveScreen, onlineScreenIds }: SynergyLayoutEditorProps) {
  const canvasRef = useRef<HTMLDivElement>(null);
  const [drag, setDrag] = useState<DragState | null>(null);
  const [dragPos, setDragPos] = useState<Placement | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [canvasWidth, setCanvasWidth] = useState(800);

  // Track the canvas width so the arrangement scales to fit.
  const measure = useCallback((node: HTMLDivElement | null) => {
    (canvasRef as React.MutableRefObject<HTMLDivElement | null>).current = node;
    if (!node || typeof ResizeObserver === 'undefined') return;
    const ro = new ResizeObserver(([entry]) => setCanvasWidth(entry.contentRect.width));
    ro.observe(node);
    setCanvasWidth(node.clientWidth);
  }, []);

  const placements = useMemo(() => placementsOf(layout.screens), [layout.screens]);
  const shown = useMemo(
    () => (dragPos ? placements.map((p) => (p.id === dragPos.id ? dragPos : p)) : placements),
    [placements, dragPos]
  );

  // Fit the whole arrangement (plus room for one more screen) into the canvas.
  const view = useMemo(() => {
    const list = drag ? placements : shown;
    const minX = Math.min(0, ...list.map((p) => p.x));
    const minY = Math.min(0, ...list.map((p) => p.y));
    const maxX = Math.max(1920, ...list.map((p) => p.x + p.width));
    const maxY = Math.max(1080, ...list.map((p) => p.y + p.height));
    const spanX = maxX - minX + 1920;
    const spanY = maxY - minY + 1080;
    const scale = Math.min(
      (canvasWidth - CANVAS_PADDING * 2) / spanX,
      (CANVAS_HEIGHT - CANVAS_PADDING * 2) / spanY
    );
    const offsetX = CANVAS_PADDING + (canvasWidth - CANVAS_PADDING * 2 - (maxX - minX) * scale) / 2 - minX * scale;
    const offsetY = CANVAS_PADDING + (CANVAS_HEIGHT - CANVAS_PADDING * 2 - (maxY - minY) * scale) / 2 - minY * scale;
    return { scale: Math.max(scale, 0.01), offsetX, offsetY };
    // While dragging, the view stays fixed so the screen follows the pointer.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [drag ? null : shown, canvasWidth]);

  const onPointerDown = (e: React.PointerEvent, id: string) => {
    if (e.button !== 0) return;
    const origin = placements.find((p) => p.id === id);
    if (!origin) return;
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    setSelectedId(id);
    setDrag({ id, pointerId: e.pointerId, startClientX: e.clientX, startClientY: e.clientY, origin, scale: view.scale });
    setDragPos(origin);
  };

  const onPointerMove = (e: React.PointerEvent) => {
    if (!drag || e.pointerId !== drag.pointerId) return;
    const moved: Placement = {
      ...drag.origin,
      x: drag.origin.x + (e.clientX - drag.startClientX) / drag.scale,
      y: drag.origin.y + (e.clientY - drag.startClientY) / drag.scale,
    };
    setDragPos(snapPlacement(moved, placements, SNAP_PX / drag.scale));
  };

  const finishDrag = (e: React.PointerEvent) => {
    if (!drag || e.pointerId !== drag.pointerId) return;
    const final = dragPos;
    setDrag(null);
    setDragPos(null);
    if (!final || (final.x === drag.origin.x && final.y === drag.origin.y)) return;
    // Screens cannot stack on top of each other: drop back to where it was.
    if (placements.some((p) => p.id !== final.id && overlaps(final, p))) return;
    const next = normalizePlacements(placements.map((p) => (p.id === final.id ? final : p)));
    onLayoutChange(applyPlacements(layout, next));
  };

  const nudge = (id: string, dx: number, dy: number) => {
    const p = placements.find((q) => q.id === id);
    if (!p) return;
    const moved = snapPlacement({ ...p, x: p.x + dx, y: p.y + dy }, placements, 0);
    if (placements.some((q) => q.id !== id && overlaps(moved, q))) return;
    onLayoutChange(applyPlacements(layout, normalizePlacements(placements.map((q) => (q.id === id ? moved : q)))));
  };

  const onKeyDown = (e: React.KeyboardEvent, id: string) => {
    const step = e.shiftKey ? 10 : 100;
    const moves: Record<string, [number, number]> = {
      ArrowLeft: [-step, 0],
      ArrowRight: [step, 0],
      ArrowUp: [0, -step],
      ArrowDown: [0, step],
    };
    const m = moves[e.key];
    if (m) {
      e.preventDefault();
      nudge(id, m[0], m[1]);
    } else if (e.key === 'Delete') {
      e.preventDefault();
      onRemoveScreen(id);
    }
  };

  const updateScreen = (id: string, change: Partial<Pick<Screen, 'name'>> & { width?: number; height?: number }) => {
    const screens = layout.screens.map((s): Screen => {
      if (s.id !== id) return s;
      const width = change.width ?? s.bounds.width;
      const height = change.height ?? s.bounds.height;
      return {
        ...s,
        name: change.name ?? s.name,
        bounds: rect(s.bounds.x, s.bounds.y, width, height),
        physicalBounds: rect(s.physicalBounds?.x ?? 0, s.physicalBounds?.y ?? 0, width, height),
      };
    });
    const next = { ...layout, screens };
    // A size change can open or close a gap, so links are recomputed too.
    onLayoutChange(applyPlacements(next, placementsOf(screens)));
  };

  const selected = layout.screens.find((s) => s.id === selectedId) ?? null;
  const invalidDrop = dragPos && placements.some((p) => p.id !== dragPos.id && overlaps(dragPos, p));

  return (
    <div className="space-y-4">
      <div
        ref={measure}
        className="relative w-full rounded-lg border border-border bg-muted/40 overflow-hidden select-none touch-none"
        style={{ height: CANVAS_HEIGHT }}
        onPointerMove={onPointerMove}
        onPointerUp={finishDrag}
        onPointerCancel={finishDrag}
        onClick={(e) => e.target === e.currentTarget && setSelectedId(null)}
        role="application"
        aria-label="Ekran yerleşimi. Bir ekranı sürükleyin ya da seçip ok tuşlarıyla taşıyın."
      >
        {layout.screens.length === 0 && (
          <div className="absolute inset-0 flex items-center justify-center text-sm text-muted-foreground">
            Aşağıdan bir bilgisayar ekleyin.
          </div>
        )}
        {layout.screens.map((s) => {
          const p = shown.find((q) => q.id === s.id)!;
          const isDragged = dragPos?.id === s.id;
          const isSelected = selectedId === s.id;
          const online = onlineScreenIds?.has(s.id);
          const links = Object.entries(ARROWS)
            .filter(([k]) => s.position?.[k as keyof typeof ARROWS & keyof Screen['position']])
            .map(([, a]) => a)
            .join(' ');
          return (
            <div
              key={s.id}
              tabIndex={0}
              role="button"
              aria-pressed={isSelected}
              aria-label={`${s.name}, ${s.bounds.width}×${s.bounds.height}`}
              onPointerDown={(e) => onPointerDown(e, s.id)}
              onKeyDown={(e) => onKeyDown(e, s.id)}
              onFocus={() => setSelectedId(s.id)}
              className={`absolute flex flex-col items-center justify-center rounded-md border-2 text-center cursor-grab active:cursor-grabbing transition-colors outline-none focus-visible:ring-2 focus-visible:ring-ring ${
                isDragged && invalidDrop
                  ? 'border-destructive bg-destructive/10'
                  : isSelected
                    ? 'border-primary bg-primary/15'
                    : 'border-border bg-card hover:border-primary/60'
              } ${isDragged ? 'z-10 shadow-lg' : ''}`}
              style={{
                left: view.offsetX + p.x * view.scale,
                top: view.offsetY + p.y * view.scale,
                width: p.width * view.scale,
                height: p.height * view.scale,
              }}
            >
              <span className="px-1 text-xs font-medium truncate max-w-full">{s.name}</span>
              <span className="text-[10px] text-muted-foreground">
                {s.bounds.width}×{s.bounds.height}
              </span>
              {links && <span className="text-[10px] text-muted-foreground">{links}</span>}
              {onlineScreenIds && (
                <span
                  className={`absolute top-1 right-1 h-2 w-2 rounded-full ${online ? 'bg-green-500' : 'bg-muted-foreground/40'}`}
                  title={online ? 'Bağlı' : 'Bağlı değil'}
                />
              )}
            </div>
          );
        })}
      </div>

      <p className="text-xs text-muted-foreground">
        Ekranları masanızdaki gibi yan yana ya da üst üste koyun. Kenarları değen ekranlar arasında imleç geçer.
        Seçili ekranı ok tuşlarıyla (Shift ile ince ayar) taşıyabilir, Delete ile çıkarabilirsiniz.
      </p>

      {selected && (
        <div className="grid gap-3 rounded-lg border border-border p-3 sm:grid-cols-[1fr_auto_auto_auto] sm:items-end">
          <label className="text-xs space-y-1">
            <span className="text-muted-foreground">Ad</span>
            <input
              className="w-full rounded-md border border-border bg-background px-2 py-1 text-sm"
              value={selected.name}
              onChange={(e) => updateScreen(selected.id, { name: e.target.value })}
            />
          </label>
          <NumberField
            key={`${selected.id}-width-${selected.bounds.width}`}
            label="Genişlik"
            min={320}
            max={15360}
            value={selected.bounds.width}
            onCommit={(v) => updateScreen(selected.id, { width: v })}
          />
          <NumberField
            key={`${selected.id}-height-${selected.bounds.height}`}
            label="Yükseklik"
            min={240}
            max={8640}
            value={selected.bounds.height}
            onCommit={(v) => updateScreen(selected.id, { height: v })}
          />
          <button
            type="button"
            onClick={() => {
              onRemoveScreen(selected.id);
              setSelectedId(null);
            }}
            className="rounded-md border border-destructive/50 px-3 py-1.5 text-sm text-destructive hover:bg-destructive/10"
          >
            Çıkar
          </button>
        </div>
      )}
    </div>
  );
}

/** Number input that applies its value on blur or Enter, so typing "2560" is not cut short at "2". */
function NumberField({ label, value, min, max, onCommit }: { label: string; value: number; min: number; max: number; onCommit: (v: number) => void }) {
  const [draft, setDraft] = useState(String(value));
  const commit = () => {
    const v = Math.round(Number(draft));
    if (Number.isFinite(v) && v >= min && v <= max) {
      if (v !== value) onCommit(v);
    } else {
      setDraft(String(value));
    }
  };
  return (
    <label className="text-xs space-y-1">
      <span className="text-muted-foreground">{label}</span>
      <input
        type="number"
        min={min}
        max={max}
        className="w-24 rounded-md border border-border bg-background px-2 py-1 text-sm"
        value={draft}
        onChange={(e) => setDraft(e.target.value)}
        onBlur={commit}
        onKeyDown={(e) => e.key === 'Enter' && commit()}
      />
    </label>
  );
}

export default SynergyLayoutEditor;
