// The remote computer's sound arrives as Opus. Chrome sets up its Opus decoder from its
// own (local) description: without "stereo=1" there it decodes mono, whatever the agent
// sends. The offer is the panel's local description, so the flag goes into the offer.

/** Payload types the SDP maps to Opus. */
export function opusPayloadTypes(sdp: string): string[] {
  const types: string[] = [];
  const re = /^a=rtpmap:(\d+) opus\/48000(?:\/\d+)?\s*$/gim;
  let m: RegExpExecArray | null;
  while ((m = re.exec(sdp)) !== null) types.push(m[1]);
  return types;
}

/**
 * Returns the SDP with stereo=1 and sprop-stereo=1 on every Opus payload type, adding
 * an fmtp line where there is none. Lines that already set "stereo" are kept as they are.
 */
export function preferStereoOpus(sdp: string): string {
  const types = opusPayloadTypes(sdp);
  if (types.length === 0) return sdp;

  const newline = sdp.includes('\r\n') ? '\r\n' : '\n';
  const lines = sdp.split(newline);
  const out: string[] = [];
  const withFmtp = new Set(
    lines.map((l) => /^a=fmtp:(\d+) /.exec(l)?.[1]).filter((pt): pt is string => !!pt && types.includes(pt)),
  );

  for (const line of lines) {
    const fmtp = /^a=fmtp:(\d+) (.*)$/.exec(line);
    if (fmtp && types.includes(fmtp[1])) {
      const params = fmtp[2];
      out.push(/(^|;)\s*stereo=/.test(params) ? line : `${line};stereo=1;sprop-stereo=1`);
      continue;
    }
    out.push(line);
    const rtpmap = /^a=rtpmap:(\d+) /.exec(line);
    if (rtpmap && types.includes(rtpmap[1]) && !withFmtp.has(rtpmap[1])) {
      out.push(`a=fmtp:${rtpmap[1]} stereo=1;sprop-stereo=1`);
    }
  }
  return out.join(newline);
}
