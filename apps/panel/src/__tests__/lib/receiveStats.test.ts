import {
  inboundAudioCounters,
  inboundVideoCounters,
  summarizeAudio,
  summarizeReceive,
  type InboundVideoCounters,
} from '@/lib/receiveStats';

const base: InboundVideoCounters = {
  timestamp: 1000, packetsReceived: 1000, packetsLost: 0, bytesReceived: 1_000_000,
  framesDecoded: 100, keyFramesDecoded: 2, framesDropped: 0, freezeCount: 0, totalFreezesDuration: 0,
  pliCount: 1, firCount: 0, nackCount: 0, frameWidth: 1280, frameHeight: 720,
};

describe('inboundVideoCounters', () => {
  it('picks the inbound video stream', () => {
    const stats = [
      { type: 'inbound-rtp', kind: 'audio', packetsLost: 9 },
      { type: 'inbound-rtp', kind: 'video', timestamp: 5, packetsLost: 3, framesDecoded: 7, freezeCount: 1 },
    ];
    const c = inboundVideoCounters(stats)!;
    expect(c.packetsLost).toBe(3);
    expect(c.framesDecoded).toBe(7);
    expect(c.freezeCount).toBe(1);
    expect(c.pliCount).toBe(0); // missing counters read as 0
  });

  it('is null before video arrives', () => {
    expect(inboundVideoCounters([{ type: 'candidate-pair' }])).toBeNull();
  });
});

describe('summarizeReceive', () => {
  it('computes interval rates and totals', () => {
    const cur = {
      ...base, timestamp: 3000, packetsReceived: 1900, packetsLost: 100, bytesReceived: 2_000_000,
      framesDecoded: 126, keyFramesDecoded: 3, freezeCount: 2, totalFreezesDuration: 9.04, pliCount: 4, firCount: 1,
    };
    expect(summarizeReceive(base, cur)).toEqual({
      fps: 13, kbps: 4000, lostPackets: 100, lostPercent: 10, pli: 5,
      freezes: 2, freezeSeconds: 9, keyFrames: 3, width: 1280, height: 720,
    });
  });

  it('gives totals only for the first sample', () => {
    const s = summarizeReceive(null, base);
    expect(s.fps).toBe(0);
    expect(s.lostPackets).toBe(0);
    expect(s.pli).toBe(1);
  });
});

describe('audio', () => {
  it('picks the inbound audio stream and sums up an interval', () => {
    const at = (timestamp: number, bytesReceived: number, packetsLost: number) =>
      inboundAudioCounters([
        { type: 'inbound-rtp', kind: 'video', bytesReceived: 5 },
        { type: 'inbound-rtp', kind: 'audio', timestamp, bytesReceived, packetsLost },
      ])!;
    const first = at(1000, 0, 1);
    expect(summarizeAudio(null, first)).toBeNull();
    // 2 s, 16 kB, 3 more packets lost.
    expect(summarizeAudio(first, at(3000, 16_000, 4))).toEqual({ kbps: 64, lostPackets: 3 });
  });

  it('is null without an audio stream', () => {
    expect(inboundAudioCounters([{ type: 'inbound-rtp', kind: 'video' }])).toBeNull();
  });
});
