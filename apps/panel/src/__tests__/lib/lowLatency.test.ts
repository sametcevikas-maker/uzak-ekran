import { playWithoutBuffering } from '@/lib/lowLatency';

describe('playWithoutBuffering', () => {
  it('sets both buffer hints to zero where the browser has them', () => {
    const receiver = { jitterBufferTarget: null, playoutDelayHint: 1 } as unknown as RTCRtpReceiver;
    expect(playWithoutBuffering(receiver)).toBe(true);
    expect((receiver as any).jitterBufferTarget).toBe(0);
    expect((receiver as any).playoutDelayHint).toBe(0);
  });

  it('leaves a browser without either alone', () => {
    const receiver = {} as RTCRtpReceiver;
    expect(playWithoutBuffering(receiver)).toBe(false);
    expect('jitterBufferTarget' in receiver).toBe(false);
  });

  it('survives a browser that refuses the value', () => {
    const receiver = {
      get jitterBufferTarget() { return null; },
      set jitterBufferTarget(_v: number | null) { throw new RangeError('no'); },
      playoutDelayHint: 0.5,
    } as unknown as RTCRtpReceiver;
    expect(playWithoutBuffering(receiver)).toBe(true);
    expect((receiver as any).playoutDelayHint).toBe(0);
  });
});
