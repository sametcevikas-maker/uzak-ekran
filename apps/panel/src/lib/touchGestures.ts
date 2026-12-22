// Turns the raw touches on the remote screen into gestures. It knows nothing about the
// remote computer: hooks/useTouchControl decides what a tap or a drag does in each mode.
//
//   one finger   tap, drag, hold (long press), hold and drag
//   two fingers  tap, scroll (both move together), pinch (they move apart or closer)
//
// A gesture is decided once and kept until the fingers are lifted, so that a scroll does
// not turn into a zoom halfway.

export interface TouchPoint {
  id: number;
  x: number;
  y: number;
}

export interface GestureHandlers {
  /** One finger tapped at x, y. */
  tap(x: number, y: number): void;
  /** Two fingers tapped together, around x, y. */
  twoFingerTap(x: number, y: number): void;
  /** One finger moved by dx, dy to x, y, `dt` ms after the last move. */
  drag(dx: number, dy: number, x: number, y: number, dt: number): void;
  /** The finger has rested long enough: lifting it now is a hold, moving it a held drag. */
  holdReady(x: number, y: number): void;
  /** The finger was lifted after a hold, without moving. */
  hold(x: number, y: number): void;
  /** A held finger starts to move, from x, y. */
  heldDragStart(x: number, y: number): void;
  heldDrag(dx: number, dy: number, x: number, y: number, dt: number): void;
  heldDragEnd(): void;
  /** Two fingers moved together by dx, dy; x, y is the point between them. */
  scroll(dx: number, dy: number, x: number, y: number): void;
  /** The fingers' distance changed by `factor` around x, y, which itself moved by dx, dy. */
  pinch(factor: number, x: number, y: number, dx: number, dy: number): void;
}

/** A finger that moves less than this is still tapping (CSS pixels). */
export const TAP_SLOP = 10;
/** A finger that rests this long is holding (ms). */
export const HOLD_MS = 500;
/** Two fingers lifted within this time have tapped (ms). */
export const TWO_FINGER_TAP_MS = 350;
/** How far the distance between two fingers must change to be a pinch (CSS pixels). */
export const PINCH_SLOP = 18;

type State =
  | 'idle'
  | 'pressed' // one finger down, not moved yet
  | 'drag'
  | 'held' // rested for HOLD_MS
  | 'heldDrag'
  | 'two' // two fingers down, not decided yet
  | 'scroll'
  | 'pinch'
  | 'done'; // decided and finished; waiting for the last finger to lift

const distance = (a: TouchPoint, b: TouchPoint) => Math.hypot(a.x - b.x, a.y - b.y);
const middle = (a: TouchPoint, b: TouchPoint) => ({ x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 });

export class TouchGestures {
  private state: State = 'idle';
  private first: TouchPoint = { id: -1, x: 0, y: 0 };
  private last: TouchPoint = { id: -1, x: 0, y: 0 };
  private lastTime = 0;
  private second: TouchPoint = { id: -1, x: 0, y: 0 };
  private twoStart = { x: 0, y: 0, distance: 1, time: 0 };
  private twoLast = { x: 0, y: 0, distance: 1 };
  private holdTimer: ReturnType<typeof setTimeout> | null = null;

  constructor(private readonly on: GestureHandlers) {}

  /** A finger went down; `touches` are all fingers now on the surface. */
  start(touches: TouchPoint[], time: number): void {
    if (touches.length === 1) {
      // The only finger: whatever went on before is over, even if its end was not reported.
      if (this.state !== 'idle') this.cancel();
      this.state = 'pressed';
      this.first = this.last = touches[0];
      this.lastTime = time;
      this.holdTimer = setTimeout(() => {
        this.holdTimer = null;
        if (this.state !== 'pressed') return;
        this.state = 'held';
        this.on.holdReady(this.last.x, this.last.y);
      }, HOLD_MS);
      return;
    }
    // A third finger, or a second one while something is being dragged, changes nothing.
    if (touches.length !== 2 || !['idle', 'pressed', 'drag', 'held'].includes(this.state)) return;
    this.clearHold();
    const [a, b] = touches;
    // A finger added to a drag that is under way is not a two-finger tap.
    const fresh = this.state === 'idle' || this.state === 'pressed';
    this.state = 'two';
    this.first = a;
    this.second = b;
    const m = middle(a, b);
    this.twoStart = { ...m, distance: Math.max(1, distance(a, b)), time: fresh ? time : -Infinity };
    this.twoLast = { ...m, distance: this.twoStart.distance };
  }

  move(touches: TouchPoint[], time: number): void {
    if (this.state === 'two' || this.state === 'scroll' || this.state === 'pinch') {
      this.moveTwo(touches);
      return;
    }
    const finger = touches.find((t) => t.id === this.first.id);
    if (!finger) return;
    if (this.state === 'pressed' || this.state === 'held') {
      if (distance(this.first, finger) < TAP_SLOP) return;
      this.clearHold();
      if (this.state === 'held') {
        this.state = 'heldDrag';
        this.on.heldDragStart(this.first.x, this.first.y);
      } else {
        this.state = 'drag';
      }
      // The slop itself is not movement: otherwise the pointer would jump by it.
      this.last = finger;
      this.lastTime = time;
      return;
    }
    if (this.state !== 'drag' && this.state !== 'heldDrag') return;
    const dx = finger.x - this.last.x;
    const dy = finger.y - this.last.y;
    const dt = Math.max(1, time - this.lastTime);
    this.last = finger;
    this.lastTime = time;
    if (dx === 0 && dy === 0) return;
    if (this.state === 'drag') this.on.drag(dx, dy, finger.x, finger.y, dt);
    else this.on.heldDrag(dx, dy, finger.x, finger.y, dt);
  }

  /** A finger was lifted; `touches` are the ones still on the surface. */
  end(touches: TouchPoint[], time: number): void {
    const state = this.state;
    const firstLifted = !touches.some((t) => t.id === this.first.id);
    switch (state) {
      case 'pressed':
        this.clearHold();
        this.state = 'done';
        this.on.tap(this.first.x, this.first.y);
        break;
      case 'held':
        this.state = 'done';
        this.on.hold(this.first.x, this.first.y);
        break;
      case 'heldDrag':
        if (!firstLifted) return; // another finger that rested on the screen
        this.state = 'done';
        this.on.heldDragEnd();
        break;
      case 'two':
        this.state = 'done';
        if (time - this.twoStart.time <= TWO_FINGER_TAP_MS) this.on.twoFingerTap(this.twoStart.x, this.twoStart.y);
        break;
      default:
        this.state = 'done';
    }
    if (touches.length === 0) this.state = 'idle';
  }

  /** The browser took the touches away (a call, a system gesture): nothing is tapped. */
  cancel(): void {
    this.clearHold();
    const dragging = this.state === 'heldDrag';
    this.state = 'idle';
    if (dragging) this.on.heldDragEnd();
  }

  private moveTwo(touches: TouchPoint[]): void {
    const a = touches.find((t) => t.id === this.first.id);
    const b = touches.find((t) => t.id === this.second.id);
    if (!a || !b) return;
    const m = middle(a, b);
    const d = Math.max(1, distance(a, b));
    if (this.state === 'two') {
      const spread = Math.abs(d - this.twoStart.distance);
      const travel = Math.hypot(m.x - this.twoStart.x, m.y - this.twoStart.y);
      if (spread > PINCH_SLOP && spread > travel) this.state = 'pinch';
      else if (travel > TAP_SLOP) this.state = 'scroll';
      else return;
      this.twoLast = { ...m, distance: d };
      return;
    }
    const dx = m.x - this.twoLast.x;
    const dy = m.y - this.twoLast.y;
    const factor = d / this.twoLast.distance;
    this.twoLast = { ...m, distance: d };
    if (this.state === 'scroll') this.on.scroll(dx, dy, m.x, m.y);
    else this.on.pinch(factor, m.x, m.y, dx, dy);
  }

  private clearHold(): void {
    if (this.holdTimer !== null) clearTimeout(this.holdTimer);
    this.holdTimer = null;
  }
}
