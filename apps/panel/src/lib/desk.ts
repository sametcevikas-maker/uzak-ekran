// Where the computers stand on the desk: rectangles in pixels that touch but never overlap.

export interface Box {
  id: string;
  x: number;
  y: number;
  width: number;
  height: number;
}

export type Side = 'left' | 'right' | 'up' | 'down';

/** The computers beside one, by their ID. */
export type Beside = Partial<Record<Side, string>>;

/** How much of the shorter edge two boxes share at least once they are pulled together. */
const MIN_SHARED = 0.25;

const shared = (a1: number, a2: number, b1: number, b2: number) => Math.min(a2, b2) - Math.max(a1, b1);
const sharedX = (a: Box, b: Box) => shared(a.x, a.x + a.width, b.x, b.x + b.width);
const sharedY = (a: Box, b: Box) => shared(a.y, a.y + a.height, b.y, b.y + b.height);

export const overlap = (a: Box, b: Box) => sharedX(a, b) > 0 && sharedY(a, b) > 0;

/** The side of a on which b stands and how much of the edge they share, or null when they do not touch. */
function touching(a: Box, b: Box): { side: Side; length: number } | null {
  const sides: [Side, number, number][] = [
    ['right', b.x - (a.x + a.width), sharedY(a, b)],
    ['left', a.x - (b.x + b.width), sharedY(a, b)],
    ['down', b.y - (a.y + a.height), sharedX(a, b)],
    ['up', a.y - (b.y + b.height), sharedX(a, b)],
  ];
  const found = sides.find(([, gap, length]) => Math.abs(gap) <= 1 && length > 0);
  return found ? { side: found[0], length: found[2] } : null;
}

/** Which box is beside which. Of several on one side it is the one that shares the most of the edge. */
export function besides(boxes: Box[]): Map<string, Beside> {
  return new Map(
    boxes.map((a) => {
      const beside: Beside = {};
      const longest: Partial<Record<Side, number>> = {};
      for (const b of boxes) {
        const touch = a.id === b.id ? null : touching(a, b);
        if (touch && touch.length > (longest[touch.side] ?? 0)) {
          beside[touch.side] = b.id;
          longest[touch.side] = touch.length;
        }
      }
      return [a.id, beside];
    }),
  );
}

/** Pulls the edges of a dragged box onto those of the others when they are this close. */
export function snap(moving: Box, others: Box[], distance: number): Box {
  const pull = (from: number, size: number, targets: number[]) => {
    const steps = targets.flatMap((t) => [t - from, t - (from + size)]).filter((d) => Math.abs(d) <= distance);
    return from + steps.reduce((best, d) => (Math.abs(d) < Math.abs(best) ? d : best), steps[0] ?? 0);
  };
  const rest = others.filter((o) => o.id !== moving.id);
  return {
    ...moving,
    x: pull(moving.x, moving.width, rest.flatMap((o) => [o.x, o.x + o.width])),
    y: pull(moving.y, moving.height, rest.flatMap((o) => [o.y, o.y + o.height])),
  };
}

/** The closest place where the box touches one of the others and covers none. */
function settle(box: Box, others: Box[]): Box {
  if (others.length === 0) return box;
  const fits = (b: Box) => !others.some((o) => overlap(b, o));
  if (fits(box) && others.some((o) => touching(o, box))) return box;
  const clamp = (v: number, min: number, max: number) => Math.min(Math.max(v, min), max);
  const places = others.flatMap((o) => {
    const [h, v] = [Math.min(o.height, box.height) * MIN_SHARED, Math.min(o.width, box.width) * MIN_SHARED];
    const y = clamp(box.y, o.y - box.height + h, o.y + o.height - h);
    const x = clamp(box.x, o.x - box.width + v, o.x + o.width - v);
    // At the height it was dropped at, and lined up with the other one in case that is taken.
    return [y, o.y].flatMap((top) => [{ x: o.x + o.width, y: top }, { x: o.x - box.width, y: top }])
      .concat([x, o.x].flatMap((left) => [{ x: left, y: o.y + o.height }, { x: left, y: o.y - box.height }]));
  });
  const far = (p: { x: number; y: number }) => Math.hypot(p.x - box.x, p.y - box.y);
  const free = places.map((p) => ({ ...box, ...p })).filter(fits);
  // The far right of the rightmost one is always free.
  const last = others.reduce((a, b) => (b.x + b.width > a.x + a.width ? b : a));
  return free.reduce((best, p) => (far(p) < far(best) ? p : best), free[0] ?? { ...box, x: last.x + last.width, y: last.y });
}

/**
 * Closes gaps and takes overlaps apart, so that every box touches another. The moved
 * one goes last: the others make room for it only where it left a gap. The top left ends at 0,0.
 */
export function arrange(boxes: Box[], movedId?: string): Box[] {
  const placed: Box[] = [];
  const waiting = boxes.filter((b) => b.id !== movedId);
  while (waiting.length > 0) {
    // Those that already stand right stay where they are.
    const right = waiting.findIndex((b) => placed.length === 0 || (placed.some((p) => touching(p, b)) && !placed.some((p) => overlap(p, b))));
    const [next] = waiting.splice(Math.max(right, 0), 1);
    placed.push(settle(next, placed));
  }
  const moved = boxes.find((b) => b.id === movedId);
  if (moved) placed.push(settle(moved, placed));
  const [left, top] = [Math.min(...placed.map((b) => b.x)), Math.min(...placed.map((b) => b.y))];
  return boxes.map((b) => {
    const p = placed.find((q) => q.id === b.id)!;
    return { ...p, x: Math.round(p.x - left), y: Math.round(p.y - top) };
  });
}

/** Moves a box to that side of the one closest to it: what an arrow key does. */
export function moveBeside(boxes: Box[], id: string, side: Side): Box[] {
  const box = boxes.find((b) => b.id === id);
  const others = boxes.filter((b) => b.id !== id);
  if (!box || others.length === 0) return boxes;
  const middle = (b: Box) => [b.x + b.width / 2, b.y + b.height / 2];
  const far = (b: Box) => Math.hypot(middle(b)[0] - middle(box)[0], middle(b)[1] - middle(box)[1]);
  const to = others.reduce((best, b) => (far(b) < far(best) ? b : best));
  const place = {
    left: { x: to.x - box.width, y: to.y },
    right: { x: to.x + to.width, y: to.y },
    up: { x: to.x, y: to.y - box.height },
    down: { x: to.x, y: to.y + to.height },
  }[side];
  return arrange(boxes.map((b) => (b.id === id ? { ...b, ...place } : b)), id);
}
