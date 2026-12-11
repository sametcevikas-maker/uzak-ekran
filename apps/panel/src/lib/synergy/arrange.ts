/**
 * Layout canvas geometry for the Synergy editor.
 *
 * Screens are placed on a virtual desk (position.xOffset / yOffset, in pixels).
 * The agent switches screens by the leftOf/rightOf/above/below links only, so the
 * links are recomputed from the placement every time a screen moves.
 * Link meaning matches the agent: position.rightOf = id of the screen to the right.
 */

import type { RectInt32, Screen, ScreenLayout, ScreenPosition } from './types';

export interface Placement {
  id: string;
  x: number;
  y: number;
  width: number;
  height: number;
}

export type LinkKey = 'leftOf' | 'rightOf' | 'above' | 'below';

export const DEFAULT_SCREEN_WIDTH = 1920;
export const DEFAULT_SCREEN_HEIGHT = 1080;

export function rect(x: number, y: number, width: number, height: number): RectInt32 {
  return { x, y, width, height, left: x, top: y, right: x + width, bottom: y + height };
}

function sizeOf(screen: Screen): { width: number; height: number } {
  const width = screen.bounds?.width > 0 ? screen.bounds.width : DEFAULT_SCREEN_WIDTH;
  const height = screen.bounds?.height > 0 ? screen.bounds.height : DEFAULT_SCREEN_HEIGHT;
  return { width, height };
}

/**
 * Where each screen sits on the desk. Screens without a stored placement are
 * put in a row to the right of everything placed so far.
 */
export function placementsOf(screens: Screen[]): Placement[] {
  const placed: Placement[] = [];
  let nextX = 0;
  for (const s of screens) {
    if (typeof s.position?.xOffset === 'number' && typeof s.position?.yOffset === 'number') {
      const p = { id: s.id, x: s.position.xOffset, y: s.position.yOffset, ...sizeOf(s) };
      placed.push(p);
      nextX = Math.max(nextX, p.x + p.width);
    }
  }
  for (const s of screens) {
    if (placed.some((p) => p.id === s.id)) continue;
    const p = { id: s.id, x: nextX, y: 0, ...sizeOf(s) };
    placed.push(p);
    nextX += p.width;
  }
  // Keep the input order.
  return screens.map((s) => placed.find((p) => p.id === s.id)!);
}

function overlapLength(a1: number, a2: number, b1: number, b2: number): number {
  return Math.min(a2, b2) - Math.max(a1, b1);
}

export function overlaps(a: Placement, b: Placement): boolean {
  return (
    overlapLength(a.x, a.x + a.width, b.x, b.x + b.width) > 0 &&
    overlapLength(a.y, a.y + a.height, b.y, b.y + b.height) > 0
  );
}

/**
 * Snaps a dragged screen against the others: an edge within `threshold` pixels
 * of another screen's edge is pulled onto it. Each axis snaps to the closest
 * candidate. Returns the snapped position (rounded to whole pixels).
 */
export function snapPlacement(moving: Placement, others: Placement[], threshold: number): Placement {
  let bestDx: number | null = null;
  let bestDy: number | null = null;

  const consider = (current: number | null, delta: number) =>
    Math.abs(delta) <= threshold && (current === null || Math.abs(delta) < Math.abs(current)) ? delta : current;

  for (const o of others) {
    if (o.id === moving.id) continue;
    const xs = [o.x, o.x + o.width];
    const ys = [o.y, o.y + o.height];
    for (const target of xs) {
      bestDx = consider(bestDx, target - moving.x);
      bestDx = consider(bestDx, target - (moving.x + moving.width));
    }
    for (const target of ys) {
      bestDy = consider(bestDy, target - moving.y);
      bestDy = consider(bestDy, target - (moving.y + moving.height));
    }
  }

  return {
    ...moving,
    x: Math.round(moving.x + (bestDx ?? 0)),
    y: Math.round(moving.y + (bestDy ?? 0)),
  };
}

/**
 * Neighbour links from geometry. Two screens are neighbours when their edges
 * touch (within `tolerance` pixels) and they share some length along that
 * edge. When several screens touch the same edge, the one sharing the longest
 * stretch wins.
 */
export function computeLinks(placements: Placement[], tolerance = 1): Map<string, Partial<Record<LinkKey, string>>> {
  const links = new Map<string, Partial<Record<LinkKey, string>>>();
  const best = new Map<string, number>();

  const offer = (from: Placement, key: LinkKey, to: Placement, shared: number) => {
    const slot = `${from.id}:${key}`;
    if (shared <= 0 || shared <= (best.get(slot) ?? 0)) return;
    best.set(slot, shared);
    const entry = links.get(from.id) ?? {};
    entry[key] = to.id;
    links.set(from.id, entry);
  };

  for (const a of placements) {
    links.set(a.id, links.get(a.id) ?? {});
    for (const b of placements) {
      if (a.id === b.id) continue;
      const vertical = overlapLength(a.y, a.y + a.height, b.y, b.y + b.height);
      const horizontal = overlapLength(a.x, a.x + a.width, b.x, b.x + b.width);
      if (Math.abs(b.x - (a.x + a.width)) <= tolerance) offer(a, 'rightOf', b, vertical);
      if (Math.abs(a.x - (b.x + b.width)) <= tolerance) offer(a, 'leftOf', b, vertical);
      if (Math.abs(b.y - (a.y + a.height)) <= tolerance) offer(a, 'below', b, horizontal);
      if (Math.abs(a.y - (b.y + b.height)) <= tolerance) offer(a, 'above', b, horizontal);
    }
  }
  return links;
}

/**
 * Returns a new layout with the given placements stored on the screens, links
 * recomputed from them, and the version raised by one.
 */
export function applyPlacements(layout: ScreenLayout, placements: Placement[]): ScreenLayout {
  const byId = new Map(placements.map((p) => [p.id, p]));
  const links = computeLinks(placements);

  const screens = layout.screens.map((s): Screen => {
    const p = byId.get(s.id);
    if (!p) return s;
    const l = links.get(s.id) ?? {};
    const position: ScreenPosition = {
      leftOf: l.leftOf,
      rightOf: l.rightOf,
      above: l.above,
      below: l.below,
      xOffset: Math.round(p.x),
      yOffset: Math.round(p.y),
    };
    return { ...s, position };
  });

  return { ...layout, screens, version: (layout.version ?? 0) + 1 };
}

/** Pulls the arrangement back to the origin, so the top-left screen is at (0, 0). */
export function normalizePlacements(placements: Placement[]): Placement[] {
  if (placements.length === 0) return placements;
  const minX = Math.min(...placements.map((p) => p.x));
  const minY = Math.min(...placements.map((p) => p.y));
  return placements.map((p) => ({ ...p, x: p.x - minX, y: p.y - minY }));
}

/**
 * The screen the agent creates for itself has id "screen-<machine name>" and
 * computerId = machine name (see SynergyDefaults.CreateDefaultLayout), so the
 * panel uses the same ids for a computer it adds.
 */
export function screenForComputer(hostname: string, name: string, width = DEFAULT_SCREEN_WIDTH, height = DEFAULT_SCREEN_HEIGHT): Screen {
  return {
    id: `screen-${hostname}`,
    computerId: hostname,
    name,
    bounds: rect(0, 0, width, height),
    physicalBounds: rect(0, 0, width, height),
    position: {},
    dpiScale: 1,
    isPrimary: true,
  };
}

/** Removes a screen and every link that pointed at it. */
export function removeScreen(layout: ScreenLayout, screenId: string): ScreenLayout {
  const screens = layout.screens
    .filter((s) => s.id !== screenId)
    .map((s) => {
      const position = { ...s.position };
      (['leftOf', 'rightOf', 'above', 'below'] as LinkKey[]).forEach((k) => {
        if (position[k] === screenId) delete position[k];
      });
      return { ...s, position };
    });
  const currentScreenId = layout.currentScreenId === screenId ? screens[0]?.id ?? '' : layout.currentScreenId;
  return { ...layout, screens, currentScreenId, version: (layout.version ?? 0) + 1 };
}
