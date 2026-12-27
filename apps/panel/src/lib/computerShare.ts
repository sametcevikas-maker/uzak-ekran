// A computer shown in a meeting, and the person who may use it from there.
//
// Whoever shares it has the only session with the computer: their panel passes the picture on to
// the meeting, and passes back what the one person they allowed does with the mouse and keys.
// Those come over the meeting's own data channel, where the media server says who sent them.

import { fastMoveMessage, MouseMoveSender, type MoveChannels } from '@/lib/mouseMoves';
import { keyMessage, type AgentKey, type InputPort } from '@/lib/remoteInput';

/** Data topics: who may use the computer (JSON), and what they do with it (input messages). */
export const CONTROL_TOPIC = 'computer';
export const INPUT_TOPIC = 'computer-input';

const TRACK_PREFIX = 'computer:';

/** The name under which a computer's picture is published: tells it from a browser's shared screen. */
export const computerTrackName = (name: string) => TRACK_PREFIX + name;

/** The computer's name, or null for an ordinary shared screen. */
export const sharedComputerName = (trackName: string | undefined): string | null =>
  trackName?.startsWith(TRACK_PREFIX) ? trackName.slice(TRACK_PREFIX.length) : null;

/**
 * What the panels say to each other.
 * To whoever shares: `hello` (who uses it now?), `ask` (may I?), `leave` (I am done, or never mind).
 * From them: `state` (this person uses it now), `refused` (not you).
 */
export type ControlMessage = { type: 'hello' | 'ask' | 'leave' | 'refused' } | { type: 'state'; controller: string | null };

const PLAIN = ['hello', 'ask', 'leave', 'refused'] as const;

export const encodeControl = (message: ControlMessage): Uint8Array<ArrayBuffer> => new TextEncoder().encode(JSON.stringify(message));

export function parseControl(payload: Uint8Array): ControlMessage | null {
  try {
    const message = JSON.parse(new TextDecoder().decode(payload)) as { type?: unknown; controller?: unknown } | null;
    const plain = PLAIN.find((type) => type === message?.type);
    if (plain) return { type: plain };
    if (message?.type === 'state' && (message.controller === null || typeof message.controller === 'string')) {
      return { type: 'state', controller: message.controller };
    }
  } catch {
    // not from a panel
  }
  return null;
}

/**
 * Positions travel as parts of the picture, not as its pixels: the media server may send a
 * smaller picture than the computer's to somebody on a weak connection. 0 is the first pixel and
 * FULL the last one, so that the corners of the screen stay within reach.
 */
const FULL = 0xffff;

export interface PictureSize {
  width: number;
  height: number;
}

const within = (value: number, max: number) => Math.min(max, Math.max(0, Math.round(value)));
const toPart = (pixel: number, size: number) => within((pixel / Math.max(1, size - 1)) * FULL, FULL);
const toPixel = (part: number, size: number) => within((part / FULL) * (size - 1), size - 1);

const MOVE = 0x01;
const BUTTON_DOWN = 0x02;
const BUTTON_UP = 0x03;
const WHEEL = 0x04;
const KEY_DOWN = 0x05;
const KEY_UP = 0x06;
const TEXT = 0x07;
const MAX_TEXT_BYTES = 4096;

/** Whether this is something a mouse or keyboard does. The input channel also starts recordings: not for guests. */
function isInput(data: Uint8Array): boolean {
  switch (data[0]) {
    case MOVE:
      return data.length === 13;
    case BUTTON_DOWN:
    case BUTTON_UP:
      return data.length === 2 && data[1] <= 4;
    case WHEEL:
      return data.length === 9;
    case KEY_DOWN:
    case KEY_UP:
      return data.length === 6;
    case TEXT:
      return data.length > 1 && data.length <= MAX_TEXT_BYTES;
    default:
      return false;
  }
}

/** Sends what this person does on the picture they see to whoever shares the computer. */
export class MeetingInput implements InputPort {
  private seq = 0;
  private pending: ArrayBuffer | null = null;

  /** @param seen the size of the picture on this screen. */
  constructor(
    private readonly publish: (data: Uint8Array<ArrayBuffer>, reliable: boolean) => void,
    private readonly seen: () => PictureSize | null,
    private readonly schedule: (send: () => void) => unknown = (send) => requestAnimationFrame(send),
  ) {}

  send(data: ArrayBuffer): boolean {
    this.publish(new Uint8Array(data), true);
    return true;
  }

  move(x: number, y: number): void {
    const waiting = this.pending !== null;
    this.pending = this.message(x, y);
    if (waiting || !this.pending) return;
    this.schedule(() => {
      if (this.pending) this.publish(new Uint8Array(this.pending), false);
      this.pending = null;
    });
  }

  moveNow(x: number, y: number): void {
    const move = this.message(x, y);
    // The frame that waits to be sent would take the pointer back.
    if (this.pending) this.pending = move;
    if (move) this.publish(new Uint8Array(move), true);
  }

  private message(x: number, y: number): ArrayBuffer | null {
    const size = this.seen();
    if (!size) return null;
    this.seq = (this.seq + 1) >>> 0;
    return fastMoveMessage(toPart(x, size.width), toPart(y, size.height), this.seq);
  }
}

/** Passes what the person in control does on to the computer, and lets go of everything when they are done. */
export class InputRelay {
  private readonly keys = new Map<string, AgentKey>();
  private readonly buttons = new Set<number>();
  private readonly moves: MouseMoveSender;
  private lastSeq: number | null = null;

  /** @param size of the picture the computer sends now; null while there is none. */
  constructor(
    private readonly channels: () => MoveChannels,
    private readonly size: () => PictureSize | null,
  ) {
    // Moves come once per frame of the sender's screen. This page may be in the background,
    // where the browser draws no frames to wait for.
    this.moves = new MouseMoveSender(channels, (send) => send());
  }

  /** @param reliable false for a message that may come late, after ones sent later. */
  pass(data: Uint8Array, reliable: boolean): void {
    if (!isInput(data)) return;
    const view = new DataView(data.buffer, data.byteOffset, data.byteLength);

    if (data[0] === MOVE) {
      const seq = view.getUint32(9, true);
      // Also right after the number has wrapped around.
      const newer = this.lastSeq === null || ((seq - this.lastSeq) | 0) > 0;
      // One that leads to a click counts even if a later move overtook it.
      if (!newer && !reliable) return;
      if (newer) this.lastSeq = seq;
      const size = this.size();
      if (!size) return;
      const x = toPixel(view.getInt32(1, true), size.width);
      const y = toPixel(view.getInt32(5, true), size.height);
      if (reliable) this.moves.sendNow(x, y);
      else this.moves.move(x, y);
      return;
    }

    if (!this.send(data.slice().buffer)) return;
    if (data[0] === BUTTON_DOWN) this.buttons.add(data[1]);
    else if (data[0] === BUTTON_UP) this.buttons.delete(data[1]);
    else if (data[0] === KEY_DOWN || data[0] === KEY_UP) {
      const key: AgentKey = { virtualKey: view.getUint16(1, true), scanCode: view.getUint16(3, true), extended: data[5] !== 0 };
      const id = `${key.virtualKey}/${key.scanCode}/${key.extended}`;
      if (data[0] === KEY_DOWN) this.keys.set(id, key);
      else this.keys.delete(id);
    }
  }

  /** Lets go of the keys and buttons still held, before somebody else takes over. */
  release(): void {
    this.keys.forEach((key) => this.send(keyMessage(false, key)));
    this.buttons.forEach((button) => this.send(new Uint8Array([BUTTON_UP, button]).buffer));
    this.keys.clear();
    this.buttons.clear();
    this.lastSeq = null;
  }

  private send(data: ArrayBuffer): boolean {
    const { reliable } = this.channels();
    if (reliable?.readyState !== 'open') return false;
    reliable.send(data);
    return true;
  }
}
