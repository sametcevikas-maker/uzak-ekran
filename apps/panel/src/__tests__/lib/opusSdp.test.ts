import { opusPayloadTypes, preferStereoOpus } from '@/lib/opusSdp';

// The audio part of a Chrome offer.
const CHROME_AUDIO = [
  'm=audio 9 UDP/TLS/RTP/SAVPF 111 63 9 0 8 13 110 126',
  'a=mid:1',
  'a=recvonly',
  'a=rtpmap:111 opus/48000/2',
  'a=rtcp-fb:111 transport-cc',
  'a=fmtp:111 minptime=10;useinbandfec=1',
  'a=rtpmap:63 red/48000/2',
  'a=fmtp:63 111/111',
  'a=rtpmap:9 G722/8000',
  'a=rtpmap:0 PCMU/8000',
  '',
].join('\r\n');

describe('preferStereoOpus', () => {
  it('finds the Opus payload type', () => {
    expect(opusPayloadTypes(CHROME_AUDIO)).toEqual(['111']);
  });

  it('adds stereo to the Opus fmtp line only', () => {
    const out = preferStereoOpus(CHROME_AUDIO);
    expect(out).toContain('a=fmtp:111 minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1\r\n');
    expect(out).toContain('a=fmtp:63 111/111\r\n');
    expect(out.split('\r\n')).toHaveLength(CHROME_AUDIO.split('\r\n').length);
  });

  it('adds an fmtp line when Opus has none', () => {
    const sdp = 'm=audio 9 UDP/TLS/RTP/SAVPF 111\na=rtpmap:111 opus/48000/2\na=recvonly\n';
    expect(preferStereoOpus(sdp)).toBe(
      'm=audio 9 UDP/TLS/RTP/SAVPF 111\na=rtpmap:111 opus/48000/2\na=fmtp:111 stereo=1;sprop-stereo=1\na=recvonly\n',
    );
  });

  it('keeps an explicit stereo setting and SDPs without Opus', () => {
    const mono = CHROME_AUDIO.replace('useinbandfec=1', 'useinbandfec=1;stereo=0');
    expect(preferStereoOpus(mono)).toBe(mono);
    const video = 'm=video 9 UDP/TLS/RTP/SAVPF 96\r\na=rtpmap:96 VP8/90000\r\n';
    expect(preferStereoOpus(video)).toBe(video);
  });
});
