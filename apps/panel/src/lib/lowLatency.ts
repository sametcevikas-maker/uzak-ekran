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
