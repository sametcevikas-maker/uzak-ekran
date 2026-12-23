import type { Socket } from 'socket.io-client';

/**
 * Closes a Socket.IO socket for good. Its listeners go first, so a socket that
 * is being replaced cannot touch the state of the one that replaces it, and
 * disconnect() stops its reconnection attempts.
 */
export function closeSocket(socket: Socket) {
  socket.removeAllListeners();
  socket.disconnect();
}

export type OfferAction = 'create' | 'resend' | 'none';

/**
 * What to do with the WebRTC offer when the signaling socket (re)connects.
 *
 * Socket.IO fires "connect" again after every reconnect, for example when the
 * control plane restarts. Each connection gets a new signaling address, so:
 * - no offer yet: make one;
 * - offer sent, no answer yet: the agent's answer went to the old address,
 *   so send the same offer again (a new one would start another session);
 * - answer applied: the media path does not use signaling, keep it as it is.
 */
export function offerActionOnSignalingConnect(pc: Pick<RTCPeerConnection, 'signalingState' | 'localDescription'>): OfferAction {
  if (pc.signalingState === 'closed') return 'none';
  if (!pc.localDescription) return 'create';
  if (pc.signalingState === 'have-local-offer') return 'resend';
  return 'none';
}

/**
 * The agent's WebRTC library (SIPSorcery) writes a trickled candidate without the
 * "candidate:" prefix that the browser requires ("2318853706 1 udp ... typ host"). Chrome
 * refuses such a candidate, so the panel lost every address of the agent and connected only
 * where the agent could reach the browser by itself (the same LAN). An empty candidate
 * (end of candidates) is left as it is.
 */
export function normalizeRemoteCandidate(init: RTCIceCandidateInit): RTCIceCandidateInit {
  const candidate = init.candidate?.trim();
  if (!candidate || candidate.startsWith('candidate:')) return init;
  return { ...init, candidate: `candidate:${candidate}` };
}

/** How many times one click on a computer tries to reach it. */
export const MAX_CONNECT_ATTEMPTS = 3;

/**
 * How long an attempt may look for a path once the agent has answered. A working one is found
 * in well under two seconds; the browser itself gives up only after 15 or more.
 */
export const PATH_TIMEOUT_MS = 5000;

/** The browser has not reached the agent on any of its addresses yet. */
export function hasNoPathYet(pc: Pick<RTCPeerConnection, 'iceConnectionState'>): boolean {
  return pc.iceConnectionState === 'new' || pc.iceConnectionState === 'checking';
}
