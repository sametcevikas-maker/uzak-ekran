// A remote desktop wants each frame on screen as soon as it is decoded: the mouse moves on
// it. By default the browser holds video in a jitter buffer that grows after every delay
// spike on the network (a weak Wi-Fi: 400 ms spikes were measured) and shrinks only slowly,
// so the picture, and the mouse on it, stays behind for seconds.

/** Receiver fields from newer WebRTC specs; not in every TypeScript DOM library yet. */
type TunableReceiver = RTCRtpReceiver & { jitterBufferTarget?: number | null; playoutDelayHint?: number };

/**
 * Asks the browser to play the video of this receiver without buffering it: the standard
 * jitterBufferTarget (Chrome 114+, Firefox) and Chrome's older playoutDelayHint. Browsers
 * without either keep their default. Returns whether anything was set.
 */
export function playWithoutBuffering(receiver: RTCRtpReceiver): boolean {
  const r = receiver as TunableReceiver;
  let set = false;
  try {
    if ('jitterBufferTarget' in r) {
      r.jitterBufferTarget = 0;
      set = true;
    }
  } catch {
    // Read-only or out of range in this browser.
  }
  try {
    if ('playoutDelayHint' in r) {
      r.playoutDelayHint = 0;
      set = true;
    }
  } catch {
    // As above.
  }
  return set;
}

/** RTP header extension with which the agent asks for each frame to be shown at once. */
const PLAYOUT_DELAY = 'http://www.webrtc.org/experiments/rtp-hdrext/playout-delay';

/**
 * Returns the offer without the playout-delay extension. The agent sets a delay of zero when a
 * browser offers it, which is right for a mouse on a PC: the picture answers it sooner. On a
 * phone's uneven Wi-Fi or mobile path every late packet is then seen as a stutter, and nothing is
 * gained: the pointer a finger moves is drawn by the panel itself. Without the extension the
 * browser holds frames for as long as the path is uneven, and no longer.
 */
export function withSmoothPlayback(sdp: string): string {
  return sdp
    .split('\n')
    .filter((line) => !(line.startsWith('a=extmap:') && line.includes(PLAYOUT_DELAY)))
    .join('\n');
}
