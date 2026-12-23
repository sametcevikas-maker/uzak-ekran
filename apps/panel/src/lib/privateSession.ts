// One private mode session: Guacamole's client, wrapped to what the screen needs.
// Free of React; see components/PrivateScreen.

import { endReason, tunnelUrl } from '@/lib/privateDesktop';
import { wheelNotches, type KeysymEvent } from '@/lib/privateInput';
import { AgentMouseButton } from '@/lib/remoteInput';

export type Guacamole = typeof import('guacamole-common-js');

/** Loaded when the private mode is first used; the rest of the panel does not need it. */
export async function loadGuacamole(): Promise<Guacamole> {
  // Its type declarations describe the default export as if it were the module.
  return ((await import('guacamole-common-js')) as unknown as { default: Guacamole }).default;
}

/**
 * What this browser can play, for the server to choose from. Not WebP: guacd encodes on one
 * core, WebP takes it more than twice as long as JPEG, and with a video on the remote screen
 * that halved the pictures per second (measured: 27 against 53).
 */
export function supportedMedia(guac: Guacamole) {
  return {
    audio: guac.AudioPlayer.getSupportedTypes(),
    video: guac.VideoPlayer.getSupportedTypes(),
    image: ['image/jpeg', 'image/png'],
  };
}

export interface SessionEnd {
  /** Guacamole status code; 0 when nothing went wrong. */
  code: number;
  /** In words; null when the session was closed here. */
  reason: string | null;
}

export interface SessionEvents {
  /** The remote desktop is on the screen. */
  connected(): void;
  /** Called once, whoever ended it. */
  ended(end: SessionEnd): void;
  /** The remote desktop's size in pixels. */
  resized(width: number, height: number): void;
  /** The remote pointer's shape, with the pixel that points. */
  cursor(image: HTMLCanvasElement, x: number, y: number): void;
  /** Text was copied on the remote computer. */
  copied(text: string): void;
}

/** Windows needs this long to take new clipboard text before the Ctrl+V that wants it. */
const CLIPBOARD_SETTLE_MS = 150;

export class PrivateSession {
  private readonly client: InstanceType<Guacamole['Client']>;
  private readonly buttons = { left: false, middle: false, right: false };
  private position = { x: 0, y: 0 };
  private moveScheduled = false;
  private wheelRest = 0;
  private heldKeys: KeysymEvent[] | null = null;
  private holdTimer: ReturnType<typeof setTimeout> | undefined;
  private localText = '';
  private remoteTextIsNewer = false;
  private over = false;
  private isConnected = false;
  muted = false;

  constructor(private readonly guac: Guacamole, private readonly events: SessionEvents) {
    const tunnel = new guac.WebSocketTunnel(tunnelUrl());
    const client = (this.client = new guac.Client(tunnel));
    const display = client.getDisplay();
    // The browser draws the pointer itself, without waiting for the network.
    display.showCursor(false);
    display.onresize = (width, height) => events.resized(width, height);
    display.oncursor = (image, x, y) => events.cursor(image, x, y);

    client.onstatechange = (state) => {
      if (state === guac.Client.State.CONNECTED && !this.over) {
        this.isConnected = true;
        events.connected();
      }
      if (state === guac.Client.State.DISCONNECTED) this.end(0, 'Windows oturumu kapandı.');
    };
    client.onerror = tunnel.onerror = (status) => this.end(status.code, endReason(status.code, this.isConnected));
    tunnel.onstatechange = (state) => {
      if (state === guac.Tunnel.State.CLOSED) this.end(0, 'Windows oturumu kapandı.');
    };

    client.onaudio = (stream, mimetype) => {
      const player = guac.AudioPlayer.getInstance(stream, mimetype);
      const play = stream.onblob;
      stream.onblob = (data) => {
        if (!this.muted) play?.(data);
      };
      return player;
    };
    client.onclipboard = (stream, mimetype) => {
      if (!mimetype.startsWith('text/')) return;
      const reader = new guac.StringReader(stream);
      let text = '';
      reader.ontext = (part) => {
        text += part;
      };
      reader.onend = () => {
        this.remoteTextIsNewer = true;
        events.copied(text);
      };
    };
  }

  /** The remote desktop's picture. */
  get element(): HTMLElement {
    return this.client.getDisplay().getElement();
  }

  get connected(): boolean {
    return this.isConnected && !this.over;
  }

  connect(ticket: string): void {
    this.client.connect(`ticket=${encodeURIComponent(ticket)}`);
  }

  /** Leaves the computer locked. */
  close(): void {
    this.releaseKeys();
    this.end(0, null);
  }

  private end(code: number, reason: string | null): void {
    if (this.over) return;
    this.over = true;
    clearTimeout(this.holdTimer);
    this.client.disconnect();
    this.events.ended({ code, reason });
  }

  scale(factor: number): void {
    this.client.getDisplay().scale(factor);
  }

  resize(width: number, height: number): void {
    this.client.sendSize(width, height);
  }

  /** The pointer is here; sent with the next frame, the latest position only. */
  move(x: number, y: number): void {
    this.position = { x, y };
    if (this.moveScheduled) return;
    this.moveScheduled = true;
    requestAnimationFrame(() => {
      if (this.moveScheduled) this.sendMouse();
    });
  }

  /** Every mouse message carries the position, so a click lands where the pointer is. */
  moveNow(x: number, y: number): void {
    this.position = { x, y };
    this.sendMouse();
  }

  button(down: boolean, button: number): void {
    if (button === AgentMouseButton.Left) this.buttons.left = down;
    else if (button === AgentMouseButton.Middle) this.buttons.middle = down;
    else if (button === AgentMouseButton.Right) this.buttons.right = down;
    else return; // RDP through Guacamole has no back and forward buttons
    this.sendMouse();
  }

  releaseButtons(): void {
    if (!this.buttons.left && !this.buttons.middle && !this.buttons.right) return;
    Object.assign(this.buttons, { left: false, middle: false, right: false });
    this.sendMouse();
  }

  /** Browser wheel pixels: 100 is one notch, positive scrolls down. */
  wheel(deltaY: number): void {
    const { notches, rest } = wheelNotches(this.wheelRest, deltaY);
    this.wheelRest = rest;
    for (let i = 0; i < Math.abs(notches); i++) {
      this.sendMouse(notches < 0, notches > 0);
      this.sendMouse();
    }
  }

  private sendMouse(up = false, down = false): void {
    this.moveScheduled = false;
    if (this.over) return;
    const { x, y } = this.position;
    const { left, middle, right } = this.buttons;
    this.client.sendMouseState(new this.guac.Mouse.State(x, y, left, middle, right, up, down));
  }

  key(down: boolean, keysym: number): void {
    if (this.heldKeys) this.heldKeys.push({ down, keysym });
    else if (!this.over) this.client.sendKeyEvent(down ? 1 : 0, keysym);
  }

  keys(events: KeysymEvent[]): void {
    events.forEach(({ down, keysym }) => this.key(down, keysym));
  }

  /** Keeps keys back this long, then sends them in order. */
  holdKeys(ms: number): void {
    this.heldKeys ??= [];
    clearTimeout(this.holdTimer);
    this.holdTimer = setTimeout(() => this.releaseKeys(), ms);
  }

  private releaseKeys(): void {
    clearTimeout(this.holdTimer);
    const held = this.heldKeys ?? [];
    this.heldKeys = null;
    this.keys(held);
  }

  /**
   * Ctrl+V was pressed here with this text on the local clipboard. The keys were held
   * back; they follow once the text is on the remote clipboard. Text copied over there
   * since this window was entered is newer than the local one and stays.
   */
  paste(text: string): void {
    const fresh = text !== '' && text !== this.localText && !this.remoteTextIsNewer;
    this.localText = text;
    if (!fresh) {
      this.releaseKeys();
      return;
    }
    this.sendClipboard(text);
    this.holdKeys(CLIPBOARD_SETTLE_MS);
  }

  /** The user went to another window, where something may be copied. */
  windowLeft(): void {
    this.remoteTextIsNewer = false;
  }

  /** The local clipboard holds this text now: pasting it back would change nothing. */
  localClipboardIs(text: string): void {
    this.localText = text;
  }

  sendClipboard(text: string): void {
    if (this.over) return;
    this.remoteTextIsNewer = false;
    const writer = new this.guac.StringWriter(this.client.createClipboardStream('text/plain'));
    writer.sendText(text);
    writer.sendEnd();
  }
}
