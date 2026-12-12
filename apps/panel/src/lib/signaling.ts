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
