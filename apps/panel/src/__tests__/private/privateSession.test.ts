import '@testing-library/jest-dom';
import { PrivateSession, type Guacamole, type SessionEvents } from '@/lib/privateSession';

/** Stands in for guacamole-common-js: records what the session sends. */
class FakeClient {
  static last: FakeClient;
  static State = { CONNECTED: 3, DISCONNECTED: 5 };
  sent: string[] = [];
  onstatechange: ((state: number) => void) | null = null;
  onerror: ((status: { code: number }) => void) | null = null;
  onaudio: ((stream: any, mimetype: string) => unknown) | null = null;
  onclipboard: ((stream: any, mimetype: string) => void) | null = null;
  element = document.createElement('div');
  display = { showCursor: jest.fn(), getElement: () => this.element, scale: jest.fn(), onresize: null, oncursor: null };
  constructor(private tunnel: FakeTunnel) {
    FakeClient.last = this;
  }
  /** A picture from guacd was drawn. */
  drew = (timestamp: number) => this.tunnel.sendMessage('sync', timestamp);
  getDisplay = () => this.display;
  connect = (data: string) => void this.sent.push(`connect ${data}`);
  disconnect = () => {
    this.sent.push('disconnect');
    this.onstatechange?.(FakeClient.State.DISCONNECTED);
  };
  sendKeyEvent = (down: number, keysym: number) => void this.sent.push(`${down ? 'down' : 'up'} ${keysym.toString(16)}`);
  sendMouseState = (s: any) =>
    void this.sent.push(['mouse', `${s.x},${s.y}`, ...['left', 'middle', 'right', 'up', 'down'].filter((k) => s[k])].join(' '));
  createClipboardStream = () => ({});
}
class FakeTunnel {
  static State = { CLOSED: 2 };
  onerror = null;
  onstatechange = null;
  sendMessage(...message: unknown[]) {
    FakeClient.last.sent.push(message.join(' '));
  }
}
const guac = {
  Client: FakeClient,
  Tunnel: FakeTunnel,
  WebSocketTunnel: FakeTunnel,
  Mouse: {
    State: class {
      constructor(public x: number, public y: number, public left: boolean, public middle: boolean, public right: boolean, public up: boolean, public down: boolean) {}
    },
  },
  StringWriter: class {
    sendText = (text: string) => void FakeClient.last.sent.push(`clipboard ${text}`);
    sendEnd = () => {};
  },
  StringReader: class {
    ontext: ((text: string) => void) | null = null;
    onend: (() => void) | null = null;
    constructor(stream: { reader?: unknown }) {
      stream.reader = this;
    }
  },
  AudioPlayer: {
    getInstance: (stream: any) => {
      stream.onblob = (data: string) => FakeClient.last.sent.push(`play ${data}`);
      return {};
    },
  },
} as unknown as Guacamole;

let session: PrivateSession;
let client: FakeClient;
let events: jest.Mocked<SessionEvents>;
let frames: FrameRequestCallback[];

const V = 0x76;
const CTRL = 0xffe3;
/** Ctrl+V as components/PrivateScreen handles it: the browser's paste comes after the key. */
const pressPaste = (localText: string) => {
  session.key(true, CTRL);
  session.holdKeys(60);
  session.key(true, V);
  session.paste(localText);
  session.key(false, V);
  session.key(false, CTRL);
};
const copyThere = (text: string) => {
  const stream: any = {};
  client.onclipboard?.(stream, 'text/plain');
  stream.reader.ontext(text);
  stream.reader.onend();
};

beforeEach(() => {
  jest.useFakeTimers();
  frames = [];
  jest.spyOn(window, 'requestAnimationFrame').mockImplementation((cb) => frames.push(cb));
  events = { connected: jest.fn(), ended: jest.fn(), resized: jest.fn(), cursor: jest.fn(), copied: jest.fn() };
  session = new PrivateSession(guac, events);
  client = FakeClient.last;
  session.connect('a+b');
  client.onstatechange?.(FakeClient.State.CONNECTED);
  client.sent = [];
});
afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});

it('opens the tunnel with the ticket', () => {
  new PrivateSession(guac, events).connect('a+b');
  expect(FakeClient.last.sent).toEqual(['connect ticket=a%2Bb']);
});

describe('mouse', () => {
  it('sends one move per frame, the latest', () => {
    session.move(1, 1);
    session.move(5, 6);
    expect(client.sent).toEqual([]);
    frames.forEach((f) => f(0));
    expect(client.sent).toEqual(['mouse 5,6']);
  });

  it('clicks at the position it was given, and the waiting move is not sent after it', () => {
    session.move(1, 1);
    session.moveNow(9, 9);
    session.button(true, 0);
    session.button(false, 0);
    frames.forEach((f) => f(0));
    expect(client.sent).toEqual(['mouse 9,9', 'mouse 9,9 left', 'mouse 9,9']);
  });

  it('turns the wheel in notches', () => {
    session.wheel(200);
    session.wheel(-100);
    expect(client.sent).toEqual(['mouse 0,0 down', 'mouse 0,0', 'mouse 0,0 down', 'mouse 0,0', 'mouse 0,0 up', 'mouse 0,0']);
  });

  it('releases a button once', () => {
    session.button(true, 1);
    session.releaseButtons();
    session.releaseButtons();
    expect(client.sent).toEqual(['mouse 0,0 right', 'mouse 0,0']);
  });
});

describe('Ctrl+V', () => {
  it('sends the local text first and the keys, in order, once it has settled', () => {
    pressPaste('merhaba');
    expect(client.sent).toEqual(['down ffe3', 'clipboard merhaba']);
    jest.advanceTimersByTime(200);
    expect(client.sent.slice(2)).toEqual(['down 76', 'up 76', 'up ffe3']);
  });

  it('does not wait for text that is already there', () => {
    pressPaste('merhaba');
    jest.advanceTimersByTime(200);
    client.sent = [];
    pressPaste('merhaba');
    expect(client.sent).toEqual(['down ffe3', 'down 76', 'up 76', 'up ffe3']);
  });

  it('keeps text that was copied over there', () => {
    copyThere('uzak');
    expect(events.copied).toHaveBeenCalledWith('uzak');
    pressPaste('eski yerel metin');
    expect(client.sent).not.toContain('clipboard eski yerel metin');
  });

  it('sends local text again after the user was in another window', () => {
    copyThere('uzak');
    session.windowLeft();
    pressPaste('yeni yerel metin');
    expect(client.sent).toContain('clipboard yeni yerel metin');
  });

  it('is passed on when the browser reports no paste', () => {
    session.holdKeys(60);
    session.key(true, V);
    jest.advanceTimersByTime(100);
    expect(client.sent).toEqual(['down 76']);
  });
});

it('drops sound while muted', () => {
  const stream: any = {};
  client.onaudio?.(stream, 'audio/L16');
  stream.onblob('1');
  session.muted = true;
  stream.onblob('2');
  expect(client.sent).toEqual(['play 1']);
});

describe('the end', () => {
  it('is reported once, with the first reason', () => {
    client.onerror?.({ code: 0x0209 });
    client.onstatechange?.(FakeClient.State.DISCONNECTED);
    session.close();
    expect(events.ended).toHaveBeenCalledTimes(1);
    expect(events.ended).toHaveBeenCalledWith({ code: 0x0209, reason: expect.stringMatching(/devralındı/) });
  });

  it('has no reason when it was closed here, and lets go of held keys first', () => {
    session.holdKeys(60);
    session.key(false, CTRL);
    session.close();
    expect(client.sent).toEqual(['up ffe3', 'disconnect']);
    expect(events.ended).toHaveBeenCalledWith({ code: 0, reason: null });
  });
});

describe('the normal mode\'s video over the picture', () => {
  it('lies in the display, unseen until it shows this desktop', () => {
    const video = document.createElement('video');
    session.setVideo(video);
    expect(client.element).toContainElement(video);
    expect(video.style).toMatchObject({ opacity: '0', pointerEvents: 'none' });
    session.showVideo(true);
    expect(video.style.opacity).toBe('1');
    session.showVideo(false);
    expect(video.style.opacity).toBe('0');
    session.setVideo(null);
    expect(client.element).toBeEmptyDOMElement();
  });

  it('confirms each picture late while it is covered, and at once when it is needed again', () => {
    client.drew(1);
    expect(client.sent).toEqual(['sync 1']);

    session.showVideo(true);
    client.drew(2);
    jest.advanceTimersByTime(300);
    client.drew(3);
    jest.advanceTimersByTime(200);
    expect(client.sent).toEqual(['sync 1', 'sync 2']);
    session.key(true, V); // everything else goes out as before
    expect(client.sent.at(-1)).toBe('down 76');

    client.drew(4);
    session.showVideo(false);
    expect(client.sent.slice(-2)).toEqual(['sync 3', 'sync 4']);
    client.drew(5);
    expect(client.sent.at(-1)).toBe('sync 5');
    const count = client.sent.length;
    jest.runAllTimers();
    expect(client.sent).toHaveLength(count);
  });
});
