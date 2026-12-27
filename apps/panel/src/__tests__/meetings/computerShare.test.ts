import { computerTrackName, encodeControl, InputRelay, MeetingInput, parseControl, sharedComputerName, type PictureSize } from '@/lib/computerShare';
import { agentKey, keyMessage } from '@/lib/remoteInput';
import { textMessage } from '@/lib/softKeyboard';
import { recordingControl } from '@/lib/recordings';
import { selectDisplayMessage } from '@/lib/displays';
import '../signaling/textEncoding';

class FakeChannel {
  readyState = 'open';
  bufferedAmount = 0;
  sent: number[][] = [];
  send(data: ArrayBuffer) {
    this.sent.push(Array.from(new Uint8Array(data)));
  }
}

const move = (bytes: number[]) => {
  const view = new DataView(new Uint8Array(bytes).buffer);
  return { x: view.getInt32(1, true), y: view.getInt32(5, true) };
};

/** Someone in the meeting who sees the computer at `seen`, and the computer, which sends `real`. */
function setup(seen: PictureSize, real: PictureSize | null) {
  const input = new FakeChannel();
  const relay = new InputRelay(() => ({ reliable: input as unknown as RTCDataChannel }), () => real);
  const frames: (() => void)[] = [];
  const wire: { data: Uint8Array; reliable: boolean }[] = [];
  const port = new MeetingInput((data, reliable) => wire.push({ data, reliable }), () => seen, (send) => frames.push(send));
  const deliver = () => wire.splice(0).forEach(({ data, reliable }) => relay.pass(data, reliable));
  return { input, relay, port, wire, deliver, frame: () => frames.splice(0).forEach((f) => f()) };
}

describe('using a computer that is shared in a meeting', () => {
  it('lands on the same spot when the viewer gets a smaller picture', () => {
    const { input, port, deliver, frame } = setup({ width: 960, height: 540 }, { width: 1920, height: 1080 });
    port.move(240, 135);
    frame();
    port.moveNow(959, 539);
    deliver();
    expect(input.sent.map(move)).toEqual([{ x: 480, y: 270 }, { x: 1919, y: 1079 }]);
  });

  it('keeps every pixel when both see the same size', () => {
    const size = { width: 3840, height: 2160 };
    const { input, port, deliver } = setup(size, size);
    for (const [x, y] of [[0, 0], [1, 1], [1919, 1079], [3839, 2159]]) port.moveNow(x, y);
    deliver();
    expect(input.sent.map(move)).toEqual([{ x: 0, y: 0 }, { x: 1, y: 1 }, { x: 1919, y: 1079 }, { x: 3839, y: 2159 }]);
  });

  it('sends one move per frame, and none that a click has overtaken', () => {
    const size = { width: 100, height: 100 };
    const { port, wire, frame } = setup(size, size);
    port.move(1, 1);
    port.move(2, 2);
    port.moveNow(50, 50);
    frame();
    expect(wire).toHaveLength(2);
    expect(wire.map((m) => m.reliable)).toEqual([true, false]);
    expect(Array.from(wire[0].data)).toEqual(Array.from(wire[1].data));
  });

  it('drops a move that arrives after a newer one, but never the place of a click', () => {
    const size = { width: 100, height: 100 };
    const { input, relay, port, wire, frame } = setup(size, size);
    port.move(10, 10);
    frame();
    port.moveNow(20, 20);
    port.move(30, 30);
    frame();
    const [first, click, last] = wire;
    relay.pass(last.data, last.reliable);
    relay.pass(first.data, first.reliable);
    relay.pass(click.data, click.reliable);
    expect(input.sent.map(move)).toEqual([{ x: 30, y: 30 }, { x: 20, y: 20 }]);
  });

  it('passes on the mouse and the keyboard, and nothing else the channel can do', () => {
    const { input, relay } = setup({ width: 1, height: 1 }, { width: 1, height: 1 });
    const key = agentKey({ code: 'KeyA', keyCode: 65, location: 0, key: 'a' });
    const allowed = [new Uint8Array([2, 0]).buffer, new Uint8Array([3, 0]).buffer, keyMessage(true, key), keyMessage(false, key), textMessage('ğ')];
    const refused = [recordingControl(true), selectDisplayMessage('1'), new Uint8Array([2, 9]).buffer, new Uint8Array([5, 1]).buffer, new Uint8Array([8, 1]).buffer, new ArrayBuffer(0), textMessage('x'.repeat(5000))];
    for (const message of [...allowed, ...refused]) relay.pass(new Uint8Array(message as ArrayBuffer), true);
    expect(input.sent).toEqual(allowed.map((m) => Array.from(new Uint8Array(m))));
  });

  it('lets go of what is held when control ends', () => {
    const { input, relay } = setup({ width: 1, height: 1 }, { width: 1, height: 1 });
    const win = agentKey({ code: 'MetaLeft', keyCode: 91, location: 1, key: 'Meta' });
    const a = agentKey({ code: 'KeyA', keyCode: 65, location: 0, key: 'a' });
    for (const m of [keyMessage(true, win), keyMessage(true, a), keyMessage(false, a), new Uint8Array([2, 1]).buffer]) relay.pass(new Uint8Array(m), true);
    input.sent = [];
    relay.release();
    relay.release();
    expect(input.sent).toEqual([Array.from(new Uint8Array(keyMessage(false, win))), [3, 1]]);
  });

  it('does nothing before the picture is there', () => {
    const { input, port, deliver } = setup({ width: 100, height: 100 }, null);
    port.moveNow(1, 1);
    deliver();
    expect(input.sent).toEqual([]);
  });
});

describe('what the panels tell each other about it', () => {
  it('reads what it writes and ignores the rest', () => {
    for (const message of [{ type: 'ask' }, { type: 'state', controller: 'u:1' }, { type: 'state', controller: null }] as const) {
      expect(parseControl(encodeControl(message))).toEqual(message);
    }
    for (const text of ['', 'null', '{"type":"state"}', '{"type":"state","controller":5}', '{"type":"format"}']) {
      expect(parseControl(new TextEncoder().encode(text))).toBeNull();
    }
  });

  it('tells a computer from a shared screen', () => {
    expect(sharedComputerName(computerTrackName('PC: 1'))).toBe('PC: 1');
    expect(sharedComputerName('')).toBeNull();
    expect(sharedComputerName(undefined)).toBeNull();
  });
});
