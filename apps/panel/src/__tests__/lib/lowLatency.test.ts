import { playWithoutBuffering, withSmoothPlayback } from '@/lib/lowLatency';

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

describe('withSmoothPlayback', () => {
  const offer = [
    'v=0',
    'm=audio 9 UDP/TLS/RTP/SAVPF 111',
    'a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level',
    'm=video 9 UDP/TLS/RTP/SAVPF 96',
    'a=extmap:2 http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time',
    'a=extmap:5 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay',
    'a=rtpmap:96 VP8/90000',
    '',
  ];

  it('takes out the playout-delay extension and nothing else', () => {
    const expected = offer.filter((line) => !line.includes('playout-delay')).join('\r\n');
    expect(withSmoothPlayback(offer.join('\r\n'))).toBe(expected);
  });

  it('leaves an offer without it as it is', () => {
    expect(withSmoothPlayback('v=0\r\nm=video 9 UDP 96\r\n')).toBe('v=0\r\nm=video 9 UDP 96\r\n');
  });
});
