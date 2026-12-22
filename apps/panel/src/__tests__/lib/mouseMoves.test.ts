import { MouseMoveSender, fastMoveMessage, markFastChannelReady, moveMessage, type MoveChannels } from '@/lib/mouseMoves';

class FakeChannel extends EventTarget {
  readyState: RTCDataChannelState = 'open';
  bufferedAmount = 0;
  bufferedAmountLowThreshold = 0;
  sent: ArrayBuffer[] = [];
  constructor(public label: string) { super(); }
  send(data: ArrayBuffer) { this.sent.push(data); }
}

const decode = (data: ArrayBuffer) => {
  const v = new DataView(data);
  return { type: v.getUint8(0), x: v.getInt32(1, true), y: v.getInt32(5, true), seq: data.byteLength >= 13 ? v.getUint32(9, true) : undefined };
};

const setup = (opts: { fastReady?: boolean } = {}) => {
  const reliable = new FakeChannel('input');
  const fast = new FakeChannel('input-move');
  if (opts.fastReady) markFastChannelReady(fast as unknown as RTCDataChannel);
  const frames: (() => void)[] = [];
  const channels: MoveChannels = { reliable: reliable as unknown as RTCDataChannel, fast: fast as unknown as RTCDataChannel };
  const sender = new MouseMoveSender(() => channels, (cb) => frames.push(cb));
  const nextFrame = () => frames.splice(0).forEach((cb) => cb());
  return { reliable, fast, sender, nextFrame };
};

describe('MouseMoveSender', () => {
  it('sends one move per frame, the latest position', () => {
    const { reliable, sender, nextFrame } = setup();
    sender.move(1, 1);
    sender.move(2, 2);
    sender.move(3, 4);
    expect(reliable.sent).toHaveLength(0);
    nextFrame();
    expect(reliable.sent.map(decode)).toEqual([{ type: 1, x: 3, y: 4, seq: undefined }]);
  });

  it('holds moves back while the reliable channel has a queue, then sends only the latest', () => {
    const { reliable, sender, nextFrame } = setup();
    reliable.bufferedAmount = 1000;
    sender.move(1, 1);
    nextFrame();
    sender.move(5, 6);
    nextFrame();
    expect(reliable.sent).toHaveLength(0);

    reliable.bufferedAmount = 0;
    reliable.dispatchEvent(new Event('bufferedamountlow'));
    expect(reliable.sent.map(decode)).toEqual([{ type: 1, x: 5, y: 6, seq: undefined }]);
  });

  it('uses the fast channel with rising sequence numbers once the agent greeted', () => {
    const { reliable, fast, sender, nextFrame } = setup({ fastReady: true });
    sender.move(1, 2);
    nextFrame();
    sender.move(3, 4);
    nextFrame();
    expect(reliable.sent).toHaveLength(0);
    expect(fast.sent.map(decode)).toEqual([
      { type: 1, x: 1, y: 2, seq: 1 },
      { type: 1, x: 3, y: 4, seq: 2 },
    ]);
  });

  it('does not use a fast channel the agent never greeted on (older agents)', () => {
    const { reliable, fast, sender, nextFrame } = setup();
    sender.move(7, 8);
    nextFrame();
    expect(fast.sent).toHaveLength(0);
    expect(reliable.sent).toHaveLength(1);
  });

  it('sends the position ahead of a click on the reliable channel, numbered after the fast moves', () => {
    const { reliable, fast, sender, nextFrame } = setup({ fastReady: true });
    sender.move(1, 1);
    nextFrame();
    sender.move(2, 2); // pending, replaced by the click position
    expect(sender.sendNow(9, 9)).toBe(true);
    nextFrame();
    expect(fast.sent).toHaveLength(1);
    expect(reliable.sent.map(decode)).toEqual([{ type: 1, x: 9, y: 9, seq: 2 }]);
  });

  it('builds the messages the agent reads', () => {
    expect(decode(moveMessage(-5, 70000))).toEqual({ type: 1, x: -5, y: 70000, seq: undefined });
    expect(decode(fastMoveMessage(1, 2, 0xffffffff))).toEqual({ type: 1, x: 1, y: 2, seq: 0xffffffff });
  });
});
