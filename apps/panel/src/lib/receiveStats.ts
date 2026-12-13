// What the browser sees of the incoming video (inbound-rtp), to tell where a freeze
// comes from: no packets arriving, packets lost and a keyframe awaited, or frames that
// arrive but are not decoded.

/** The inbound-rtp video counters the summary uses. */
export interface InboundVideoCounters {
  timestamp: number; // ms
  packetsReceived: number;
  packetsLost: number;
  bytesReceived: number;
  framesDecoded: number;
  keyFramesDecoded: number;
  framesDropped: number;
  freezeCount: number;
  totalFreezesDuration: number; // s
  pliCount: number;
  firCount: number;
  nackCount: number;
  frameWidth: number;
  frameHeight: number;
}

/** Rates over the last interval and totals since the connection started. */
export interface ReceiveSummary {
  fps: number;
  kbps: number;
  lostPackets: number; // in the interval
  lostPercent: number; // of the interval's packets
  pli: number; // total keyframe requests (PLI + FIR)
  freezes: number; // total
  freezeSeconds: number; // total
  keyFrames: number; // total decoded
  width: number;
  height: number;
}

const num = (v: unknown): number => (typeof v === 'number' && Number.isFinite(v) ? v : 0);

/** The inbound video counters from an RTCStatsReport-like list, or null if none yet. */
export function inboundVideoCounters(stats: ReadonlyArray<Record<string, unknown>>): InboundVideoCounters | null {
  for (const s of stats) {
    if (s.type === 'inbound-rtp' && (s.kind === 'video' || s.mediaType === 'video')) {
      return {
        timestamp: num(s.timestamp),
        packetsReceived: num(s.packetsReceived),
        packetsLost: num(s.packetsLost),
        bytesReceived: num(s.bytesReceived),
        framesDecoded: num(s.framesDecoded),
        keyFramesDecoded: num(s.keyFramesDecoded),
        framesDropped: num(s.framesDropped),
        freezeCount: num(s.freezeCount),
        totalFreezesDuration: num(s.totalFreezesDuration),
        pliCount: num(s.pliCount),
        firCount: num(s.firCount),
        nackCount: num(s.nackCount),
        frameWidth: num(s.frameWidth),
        frameHeight: num(s.frameHeight),
      };
    }
  }
  return null;
}

/** Summary of the interval between two samples (prev null: totals only). */
export function summarizeReceive(prev: InboundVideoCounters | null, cur: InboundVideoCounters): ReceiveSummary {
  const seconds = prev ? (cur.timestamp - prev.timestamp) / 1000 : 0;
  const delta = (k: keyof InboundVideoCounters) => (prev ? Math.max(0, cur[k] - prev[k]) : 0);
  const lost = delta('packetsLost');
  const received = delta('packetsReceived');
  return {
    fps: seconds > 0 ? Math.round((delta('framesDecoded') / seconds) * 10) / 10 : 0,
    kbps: seconds > 0 ? Math.round((delta('bytesReceived') * 8) / 1000 / seconds) : 0,
    lostPackets: lost,
    lostPercent: lost + received > 0 ? Math.round((lost / (lost + received)) * 1000) / 10 : 0,
    pli: cur.pliCount + cur.firCount,
    freezes: cur.freezeCount,
    freezeSeconds: Math.round(cur.totalFreezesDuration * 10) / 10,
    keyFrames: cur.keyFramesDecoded,
    width: cur.frameWidth,
    height: cur.frameHeight,
  };
}

/** The inbound-rtp audio counters (the remote computer's sound). */
export interface InboundAudioCounters {
  timestamp: number; // ms
  packetsReceived: number;
  packetsLost: number;
  bytesReceived: number;
}

/** Sound over the last interval. The agent sends nothing while the computer is silent. */
export interface AudioReceiveSummary {
  kbps: number;
  lostPackets: number; // in the interval
}

/** The inbound audio counters, or null when the connection has no audio stream. */
export function inboundAudioCounters(stats: ReadonlyArray<Record<string, unknown>>): InboundAudioCounters | null {
  for (const s of stats) {
    if (s.type === 'inbound-rtp' && (s.kind === 'audio' || s.mediaType === 'audio')) {
      return {
        timestamp: num(s.timestamp),
        packetsReceived: num(s.packetsReceived),
        packetsLost: num(s.packetsLost),
        bytesReceived: num(s.bytesReceived),
      };
    }
  }
  return null;
}

/** Summary of the interval between two audio samples; null for the first one. */
export function summarizeAudio(prev: InboundAudioCounters | null, cur: InboundAudioCounters): AudioReceiveSummary | null {
  if (!prev) return null;
  const seconds = (cur.timestamp - prev.timestamp) / 1000;
  if (seconds <= 0) return null;
  return {
    kbps: Math.round((Math.max(0, cur.bytesReceived - prev.bytesReceived) * 8) / 1000 / seconds),
    lostPackets: Math.max(0, cur.packetsLost - prev.packetsLost),
  };
}
