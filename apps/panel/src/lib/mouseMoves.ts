// Mouse moves to the remote computer.
//
// They used to go one message per browser mousemove event on the reliable, ordered "input"
// channel. On a weak Wi-Fi a lost packet holds every later message back until it is resent,
// and a fast mouse (125-1000 events a second) queues far more than the link carries: the
// remote pointer, and the picture with it, fell seconds behind.
//
// Now: at most one move per animation frame, always the latest position. Where the agent
// supports it (it greets on the channel), moves go on "input-move", unordered and never
// resent, with a sequence number so the agent drops one that arrives after a newer one.
// Otherwise a move is sent on "input" only once the previous ones have left the browser.
// Clicks and keys stay on "input": a press must land where the pointer was.

/** Label and options of the fast channel; the agent answers on it to say it understands it. */
export const FAST_MOVE_LABEL = 'input-move';
export const FAST_MOVE_OPTIONS: RTCDataChannelInit = { ordered: false, maxRetransmits: 0 };

const MOUSE_MOVE = 0x01;
/** Bytes allowed to wait in the reliable channel before a move is held back. */
const MAX_QUEUED_BYTES = 64;

const readyChannels = new WeakSet<RTCDataChannel>();

/** The agent greeted on this fast channel: it reads moves from it. */
export function markFastChannelReady(channel: RTCDataChannel): void {
  readyChannels.add(channel);
}

export function isFastChannelReady(channel: RTCDataChannel | undefined): boolean {
  return !!channel && channel.readyState === 'open' && readyChannels.has(channel);
}

/** [0x01][x int32][y int32], the move message of the "input" channel. */
export function moveMessage(x: number, y: number): ArrayBuffer {
  const data = new ArrayBuffer(9);
  const view = new DataView(data);
  view.setUint8(0, MOUSE_MOVE);
  view.setInt32(1, x, true);
  view.setInt32(5, y, true);
  return data;
}

/** The move message followed by a sequence number, for the fast channel. */
export function fastMoveMessage(x: number, y: number, seq: number): ArrayBuffer {
  const data = new ArrayBuffer(13);
  new Uint8Array(data).set(new Uint8Array(moveMessage(x, y)));
  new DataView(data).setUint32(9, seq >>> 0, true);
  return data;
}

export interface MoveChannels {
  reliable?: RTCDataChannel;
  fast?: RTCDataChannel;
}

type Schedule = (callback: () => void) => unknown;

export class MouseMoveSender {
  private pending: { x: number; y: number } | null = null;
  private scheduled = false;
  private waitingFor: RTCDataChannel | null = null;
  private seq = 0;

  constructor(
    private readonly channels: () => MoveChannels,
    private readonly schedule: Schedule = (cb) => requestAnimationFrame(cb),
  ) {}

  /** The pointer is here now; sent with the next frame. */
  move(x: number, y: number): void {
    this.pending = { x, y };
    if (this.scheduled || this.waitingFor) return;
    this.scheduled = true;
    this.schedule(() => {
      this.scheduled = false;
      this.flush();
    });
  }

  /**
   * Sends the position on the reliable channel now, ahead of a click that must land there.
   * Returns false if the channel is not open.
   */
  sendNow(x: number, y: number): boolean {
    this.pending = null;
    const { reliable, fast } = this.channels();
    if (reliable?.readyState !== 'open') return false;
    if (isFastChannelReady(fast)) {
      // With its sequence number, so the agent drops a fast move sent before it that
      // arrives after it.
      this.seq = (this.seq + 1) >>> 0;
      reliable.send(fastMoveMessage(x, y, this.seq));
    } else {
      reliable.send(moveMessage(x, y));
    }
    return true;
  }

  private flush(): void {
    const point = this.pending;
    if (!point) return;
    const { reliable, fast } = this.channels();

    if (isFastChannelReady(fast)) {
      this.pending = null;
      this.seq = (this.seq + 1) >>> 0;
      fast!.send(fastMoveMessage(point.x, point.y, this.seq));
      return;
    }
    if (reliable?.readyState !== 'open') {
      this.pending = null;
      return;
    }
    if (reliable.bufferedAmount > MAX_QUEUED_BYTES) {
      // Wait until the queue has drained, then send only the latest position.
      this.waitingFor = reliable;
      reliable.bufferedAmountLowThreshold = MAX_QUEUED_BYTES;
      const resume = () => {
        reliable.removeEventListener('bufferedamountlow', resume);
        reliable.removeEventListener('close', resume);
        this.waitingFor = null;
        this.flush();
      };
      reliable.addEventListener('bufferedamountlow', resume);
      reliable.addEventListener('close', resume);
      return;
    }
    this.pending = null;
    reliable.send(moveMessage(point.x, point.y));
  }
}
