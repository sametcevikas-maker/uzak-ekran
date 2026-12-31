import './textEncoding';
import { act, render } from '@testing-library/react';
import { io } from 'socket.io-client';
import { WebRTCProvider, useWebRTC } from '@/components/WebRTCProvider';
import { FAST_MOVE_LABEL, MouseMoveSender } from '@/lib/mouseMoves';
import { MAX_CONNECT_ATTEMPTS, PATH_TIMEOUT_MS, normalizeRemoteCandidate, offerActionOnSignalingConnect } from '@/lib/signaling';
import { useAppStore } from '@/store';
import { FakeSocket } from './fakeSocket';

jest.mock('socket.io-client', () => ({ io: jest.fn() }));
jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const ioMock = io as unknown as jest.Mock;
let sockets: FakeSocket[] = [];

class FakeDataChannel {
  binaryType = 'blob';
  readyState = 'open';
  onopen: (() => void) | null = null;
  onmessage: ((e: any) => void) | null = null;
  onclose: (() => void) | null = null;
  onerror: ((e: any) => void) | null = null;
  constructor(readonly label: string) {}
  send = jest.fn();
  close = jest.fn(() => {
    this.readyState = 'closed';
  });
}

let offerCount = 0;

class FakePeerConnection {
  static instances: FakePeerConnection[] = [];
  connectionState: RTCPeerConnectionState = 'new';
  iceConnectionState: RTCIceConnectionState = 'new';
  signalingState: RTCSignalingState = 'stable';
  localDescription: RTCSessionDescriptionInit | null = null;
  remoteDescription: RTCSessionDescriptionInit | null = null;
  onconnectionstatechange: (() => void) | null = null;
  oniceconnectionstatechange: (() => void) | null = null;
  onicecandidate: ((e: any) => void) | null = null;
  ondatachannel: ((e: any) => void) | null = null;
  ontrack: ((e: any) => void) | null = null;

  configuration: RTCConfiguration;

  constructor(configuration: RTCConfiguration) {
    this.configuration = configuration;
    FakePeerConnection.instances.push(this);
  }

  getConfiguration = () => this.configuration;
  setConfiguration = jest.fn((configuration: RTCConfiguration) => {
    // Like Chrome: gathering with other servers needs an ICE restart.
    if (this.localDescription) throw new Error('set too late');
    this.configuration = configuration;
  });

  createOffer = jest.fn(async () => ({ type: 'offer' as const, sdp: `offer-${++offerCount}` }));
  createAnswer = jest.fn(async () => ({ type: 'answer' as const, sdp: 'panel-answer' }));
  setLocalDescription = jest.fn(async (d: RTCSessionDescriptionInit) => {
    this.localDescription = d;
    this.signalingState = d.type === 'offer' ? 'have-local-offer' : 'stable';
  });
  setRemoteDescription = jest.fn(async (d: RTCSessionDescriptionInit) => {
    if (d.type === 'answer' && this.signalingState !== 'have-local-offer') {
      throw new Error('InvalidStateError: no offer to answer');
    }
    this.remoteDescription = d;
    this.signalingState = d.type === 'offer' ? 'have-remote-offer' : 'stable';
  });
  // Like Chrome: a candidate needs the remote description it belongs to.
  addIceCandidate = jest.fn(async (_candidate: RTCIceCandidateInit) => {
    if (!this.remoteDescription) throw new Error('InvalidStateError: The remote description was null');
    if (_candidate.candidate && !_candidate.candidate.startsWith('candidate:')) {
      throw new Error('OperationError: Error processing ICE candidate');
    }
  });
  addTransceiver = jest.fn();
  createDataChannel = jest.fn((label: string) => new FakeDataChannel(label));
  getSenders = () => [];
  getReceivers = () => [];
  addEventListener = jest.fn();
  removeEventListener = jest.fn();
  close = jest.fn(() => {
    this.connectionState = 'closed';
    this.signalingState = 'closed';
  });

  /** The ICE/DTLS layer changes state. */
  setConnectionState(state: RTCPeerConnectionState) {
    this.connectionState = state;
    this.onconnectionstatechange?.();
  }

  /** The agent opens a data channel. */
  remoteChannel(label: string) {
    const channel = new FakeDataChannel(label);
    this.ondatachannel?.({ channel });
    return channel;
  }
}

const g = globalThis as any;
g.RTCPeerConnection = FakePeerConnection;
g.RTCSessionDescription = class {
  constructor(init: RTCSessionDescriptionInit) {
    Object.assign(this, init);
  }
};
g.RTCIceCandidate = class {
  constructor(init: RTCIceCandidateInit) {
    Object.assign(this, init);
  }
};

let ctx: ReturnType<typeof useWebRTC>;
function Capture() {
  ctx = useWebRTC();
  return null;
}

const renderProvider = () =>
  render(
    <WebRTCProvider>
      <Capture />
    </WebRTCProvider>
  );

/** Lets the offer/answer promises settle. */
const flush = () => act(async () => {
  for (let i = 0; i < 20; i++) await Promise.resolve();
});

const COMPUTER = 'node-1';
const offersSent = (socket: FakeSocket) => socket.emitted.filter((e) => e.event === 'offer');
const status = () => ctx.connections.get(COMPUTER)?.status;
const pcs = () => FakePeerConnection.instances;
const liveSockets = () => sockets.filter((s) => !s.closed);

const connect = async () => {
  await act(() => ctx.connect(COMPUTER, 'ws://cp:8080', 'token-1'));
  return { socket: sockets[sockets.length - 1], pc: pcs()[pcs().length - 1] };
};

/** Signaling connects, the offer goes out and the agent answers. */
const negotiate = async (socket: FakeSocket) => {
  act(() => socket.serverUp());
  await flush();
  act(() => socket.fire('answer', { type: 'answer', peerId: COMPUTER, payload: { type: 'answer', sdp: 'agent-answer' } }));
  await flush();
};

beforeEach(() => {
  sockets = [];
  offerCount = 0;
  FakePeerConnection.instances = [];
  ioMock.mockReset();
  ioMock.mockImplementation((url: string, opts: any) => {
    const socket = new FakeSocket(url, opts);
    sockets.push(socket);
    return socket;
  });
  jest.spyOn(console, 'log').mockImplementation(() => {});
  jest.spyOn(console, 'error').mockImplementation(() => {});
  jest.spyOn(console, 'warn').mockImplementation(() => {});
  useAppStore.setState({
    auth: { user: null, token: 'token-1', refreshToken: 'refresh', authenticated: true },
    notifications: [],
  });
});

afterEach(() => {
  jest.restoreAllMocks();
});

describe('offerActionOnSignalingConnect', () => {
  const desc = { type: 'offer', sdp: 'x' } as RTCSessionDescription;
  it.each([
    ['stable', null, 'create'],
    ['have-local-offer', desc, 'resend'],
    ['stable', desc, 'none'],
    ['closed', null, 'none'],
  ] as const)('%s with %p description: %s', (signalingState, localDescription, expected) => {
    expect(offerActionOnSignalingConnect({ signalingState, localDescription })).toBe(expected);
  });
});

describe('WebRTCProvider signaling', () => {
  it('sends one offer when signaling first connects', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    expect(socket.url).toBe('ws://cp:8080/signaling');

    act(() => socket.serverUp());
    await flush();

    expect(pc.createOffer).toHaveBeenCalledTimes(1);
    expect(offersSent(socket)).toEqual([
      { event: 'offer', data: { target: COMPUTER, payload: { type: 'offer', sdp: 'offer-1' } } },
    ]);
    expect(status()).toBe('connecting');
  });

  it("looks for ways with the control plane's STUN and TURN servers", async () => {
    const iceServers = [{ urls: ['turn:panel.example:3478'], username: 'u', credential: 'c' }];
    let answer: (response: unknown) => void = () => {};
    g.fetch = jest.fn(() => new Promise((resolve) => { answer = resolve; }));
    try {
      renderProvider();
      const { socket, pc } = await connect();
      act(() => socket.serverUp());
      await flush();
      expect(g.fetch).toHaveBeenCalledWith('/api/control-plane/ice-servers', expect.anything());
      expect(pc.createOffer).not.toHaveBeenCalled();

      answer({ ok: true, json: async () => ({ iceServers, expiresIn: 0 }) });
      await flush();
      expect(pc.configuration).toEqual({ iceServers, bundlePolicy: 'max-bundle' });
      expect(offersSent(socket)).toHaveLength(1);

      // Closed while the list was on its way: nothing is offered.
      await act(() => ctx.connect('node-2', 'ws://cp:8080', 'token-1'));
      const second = pcs()[pcs().length - 1];
      act(() => sockets[sockets.length - 1].serverUp());
      act(() => ctx.disconnect('node-2'));
      answer({ ok: true, json: async () => ({ iceServers, expiresIn: 0 }) });
      await flush();
      expect(second.createOffer).not.toHaveBeenCalled();
    } finally {
      delete g.fetch;
    }
  });

  it('stops and says so when the account may not use the computer', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    act(() => socket.serverUp());
    await flush();
    act(() => socket.fire('signal-refused', { target: 'node-2' }));
    expect(status()).toBe('connecting');

    act(() => socket.fire('signal-refused', { target: COMPUTER }));
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ status: 'failed', error: 'Bu bilgisayara bağlanma izniniz yok.' });
    expect(pc.close).toHaveBeenCalled();
    expect(liveSockets()).toHaveLength(0);
    expect(pcs()).toHaveLength(1);
  });

  // Shown at once, the frames of a phone's uneven path stutter; the browser smooths them only if
  // the agent does not ask it for a zero playout delay.
  it.each([
    ['a phone does not offer', true, 'v=0\r\n'],
    ['a PC offers', false, 'v=0\r\na=extmap:5 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay\r\n'],
  ])('%s the zero playout delay', async (_who, touch, sent) => {
    const matchMedia = window.matchMedia;
    window.matchMedia = ((query: string) => ({ matches: touch && query === '(pointer: coarse)' })) as typeof matchMedia;
    try {
      renderProvider();
      const { socket, pc } = await connect();
      pc.createOffer.mockResolvedValue({
        type: 'offer',
        sdp: 'v=0\r\na=extmap:5 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay\r\n',
      });
      act(() => socket.serverUp());
      await flush();
      expect(offersSent(socket)[0].data.payload.sdp).toBe(sent);
    } finally {
      window.matchMedia = matchMedia;
    }
  });

  it('does not offer again, or drop the session, when the control plane restarts', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));
    expect(status()).toBe('connected');

    act(() => socket.serverDown());
    act(() => socket.connectError());
    act(() => socket.connectError());
    expect(status()).toBe('connected');

    act(() => socket.serverUp());
    await flush();

    expect(pc.createOffer).toHaveBeenCalledTimes(1);
    expect(offersSent(socket)).toHaveLength(1);
    expect(status()).toBe('connected');
    expect(sockets).toHaveLength(1);
    expect(pc.close).not.toHaveBeenCalled();
  });

  it('sends the same offer again when signaling reconnects before the answer', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    act(() => socket.serverUp());
    await flush();

    act(() => socket.serverDown());
    expect(status()).toBe('connecting');
    act(() => socket.serverUp());
    await flush();

    expect(pc.createOffer).toHaveBeenCalledTimes(1);
    const offers = offersSent(socket);
    expect(offers).toHaveLength(2);
    expect(offers[1].data).toEqual(offers[0].data);

    // The answer to either copy completes the negotiation; a second is ignored.
    const answer = { type: 'answer', peerId: COMPUTER, payload: { type: 'answer', sdp: 'agent-answer' } };
    act(() => socket.fire('answer', answer));
    await flush();
    act(() => socket.fire('answer', answer));
    await flush();
    expect(pc.setRemoteDescription).toHaveBeenCalledTimes(1);
    expect(pc.signalingState).toBe('stable');
  });

  it('makes one offer when connect fires twice in a row', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    act(() => {
      socket.serverUp();
      socket.serverUp();
    });
    await flush();

    expect(pc.createOffer).toHaveBeenCalledTimes(1);
    expect(offersSent(socket)).toHaveLength(1);
  });

  it('sends the current token when signaling reconnects', async () => {
    renderProvider();
    const { socket } = await connect();
    expect(socket.authToken()).toBe('token-1');

    act(() =>
      useAppStore.setState({ auth: { user: null, token: 'token-2', refreshToken: 'r', authenticated: true } })
    );
    expect(socket.authToken()).toBe('token-2');
  });

  it('closes the signaling socket on disconnect', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));

    act(() => ctx.disconnect(COMPUTER));

    expect(socket.removeAllListeners).toHaveBeenCalled();
    expect(socket.closed).toBe(true);
    expect(pc.close).toHaveBeenCalled();
    expect(status()).toBe('disconnected');
    expect(ctx.peerConnections.has(COMPUTER)).toBe(false);
  });

  it('replaces an unfinished attempt instead of leaving it running', async () => {
    renderProvider();
    const first = await connect();
    act(() => first.socket.serverUp());
    await flush();

    const second = await connect();

    expect(sockets).toHaveLength(2);
    expect(first.socket.closed).toBe(true);
    expect(first.pc.close).toHaveBeenCalled();
    expect(liveSockets()).toEqual([second.socket]);
    expect(ctx.peerConnections.get(COMPUTER)).toBe(second.pc);
  });

  it('shows a new session as connecting, not as the previous one ended', async () => {
    renderProvider();
    const first = await connect();
    await negotiate(first.socket);
    act(() => first.pc.setConnectionState('connected'));
    act(() => ctx.disconnect(COMPUTER));
    expect(status()).toBe('disconnected');

    // The window opens right after this and closes itself on "disconnected".
    await connect();
    expect(status()).toBe('connecting');
  });

  it('does not show the error of the previous attempt again', async () => {
    renderProvider();
    const first = await connect();
    act(() => first.socket.fire('connect_error', new Error('no route')));
    expect(ctx.connections.get(COMPUTER)?.error).toBeTruthy();

    await connect();
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ status: 'connecting', error: undefined });
  });

  it('does not reconnect a session that is already connected', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));

    await connect();
    expect(sockets).toHaveLength(1);
    expect(pcs()).toHaveLength(1);
  });

  it('keeps the session open while the media path drops for a moment', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));

    act(() => pc.setConnectionState('disconnected'));
    expect(status()).toBe('connecting');
    expect(ctx.connections.get(COMPUTER)?.reconnecting).toBe(true);
    expect(pc.close).not.toHaveBeenCalled();
    expect(socket.closed).toBe(false);

    // Clicking the computer again does not throw the recovering session away.
    await connect();
    expect(pcs()).toHaveLength(1);
    expect(sockets).toHaveLength(1);

    act(() => pc.setConnectionState('connected'));
    expect(status()).toBe('connected');
    expect(ctx.connections.get(COMPUTER)?.reconnecting).toBe(false);
  });

  it('closes the signaling socket when the peer connection fails', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));

    act(() => pc.setConnectionState('failed'));

    expect(status()).toBe('disconnected');
    expect(socket.closed).toBe(true);
    expect(liveSockets()).toHaveLength(0);
  });

  it('fails the attempt and closes the socket when signaling never connects', async () => {
    renderProvider();
    const { socket, pc } = await connect();

    act(() => socket.connectError());

    expect(status()).toBe('failed');
    expect(ctx.connections.get(COMPUTER)?.error).toBe('Signaling connection failed');
    expect(socket.closed).toBe(true);
    expect(pc.close).toHaveBeenCalled();
  });

  it('closes the session when the server closes signaling before the media is up', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    act(() => socket.serverUp());
    await flush();

    act(() => socket.serverClose());

    expect(status()).toBe('disconnected');
    expect(socket.closed).toBe(true);
    expect(pc.close).toHaveBeenCalled();
  });

  it('keeps the new session when an old one closes late', async () => {
    renderProvider();
    const first = await connect();
    act(() => first.socket.serverUp());
    await flush();
    const oldInput = first.pc.remoteChannel('input');

    const second = await connect();
    act(() => second.socket.serverUp());
    await flush();
    const newInput = second.pc.remoteChannel('input');

    // The old session's channel reports its close after the new one opened.
    act(() => oldInput.onclose?.());
    expect(ctx.dataChannels.get(COMPUTER)?.get('input')).toBe(newInput);

    // A late state change of the old peer connection does not close the new session.
    act(() => first.pc.setConnectionState('failed'));
    expect(second.socket.closed).toBe(false);
    expect(ctx.peerConnections.get(COMPUTER)).toBe(second.pc);
  });

  it('closes every session when unmounted', async () => {
    const { unmount } = renderProvider();
    const { socket, pc } = await connect();
    act(() => socket.serverUp());
    await flush();

    unmount();
    expect(socket.closed).toBe(true);
    expect(pc.close).toHaveBeenCalled();
  });
});

// The first session after an agent restart got its answer but no path to the agent.
describe('WebRTCProvider retry', () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());

  const waitForPath = async () => {
    act(() => {
      jest.advanceTimersByTime(PATH_TIMEOUT_MS);
    });
    await flush();
  };
  const latest = () => ({ socket: sockets[sockets.length - 1], pc: pcs()[pcs().length - 1] });

  it('starts over by itself when no path is found in time', async () => {
    renderProvider();
    const first = await connect();
    await negotiate(first.socket);
    first.pc.iceConnectionState = 'checking';

    await waitForPath();

    expect(pcs()).toHaveLength(2);
    expect(first.pc.close).toHaveBeenCalled();
    expect(liveSockets()).toEqual([latest().socket]);
    expect(ctx.peerConnections.get(COMPUTER)).toBe(latest().pc);
    expect(status()).toBe('connecting');

    await negotiate(latest().socket);
    expect(offersSent(latest().socket)).toHaveLength(1);
    act(() => latest().pc.setConnectionState('connected'));
    expect(status()).toBe('connected');
  });

  it('starts over at once when the browser gives up before the first connection', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);

    act(() => pc.setConnectionState('failed'));

    expect(pcs()).toHaveLength(2);
    expect(status()).toBe('connecting');
  });

  it('leaves an attempt that has found a path alone', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    pc.iceConnectionState = 'connected'; // DTLS is still under way

    await waitForPath();

    expect(pcs()).toHaveLength(1);
    expect(pc.close).not.toHaveBeenCalled();
  });

  it('gives up after a few attempts, and lets the last one run its course', async () => {
    renderProvider();
    await connect();
    for (let i = 1; i <= MAX_CONNECT_ATTEMPTS; i++) {
      await negotiate(latest().socket);
      await waitForPath();
    }
    expect(pcs()).toHaveLength(MAX_CONNECT_ATTEMPTS);
    expect(status()).toBe('connecting');

    act(() => latest().pc.setConnectionState('failed'));
    expect(pcs()).toHaveLength(MAX_CONNECT_ATTEMPTS);
    expect(status()).toBe('disconnected');
    expect(liveSockets()).toHaveLength(0);
  });

  it('does not come back after the user closed the session', async () => {
    renderProvider();
    const { socket } = await connect();
    await negotiate(socket);
    act(() => ctx.disconnect(COMPUTER));

    await waitForPath();

    expect(pcs()).toHaveLength(1);
    expect(status()).toBe('disconnected');
  });
});

describe('WebRTCProvider audio', () => {
  const OPUS_OFFER = 'v=0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=rtpmap:111 opus/48000/2\r\na=fmtp:111 minptime=10;useinbandfec=1\r\n';

  it('asks for the remote sound, in stereo', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    pc.createOffer.mockImplementationOnce(async () => ({ type: 'offer' as const, sdp: OPUS_OFFER }));

    act(() => socket.serverUp());
    await flush();

    expect(pc.addTransceiver).toHaveBeenCalledWith('video', { direction: 'recvonly' });
    expect(pc.addTransceiver).toHaveBeenCalledWith('audio', { direction: 'recvonly' });
    const sent = offersSent(socket)[0].data.payload.sdp as string;
    expect(sent).toContain('a=fmtp:111 minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1');
  });

  it('falls back to the plain offer when the browser refuses the stereo one', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    pc.createOffer.mockImplementationOnce(async () => ({ type: 'offer' as const, sdp: OPUS_OFFER }));
    pc.setLocalDescription.mockImplementationOnce(async () => {
      throw new Error('InvalidModificationError');
    });

    act(() => socket.serverUp());
    await flush();

    expect(offersSent(socket)).toHaveLength(1);
    expect(offersSent(socket)[0].data.payload.sdp).toBe(OPUS_OFFER);
  });
});

describe('WebRTCProvider ICE candidates', () => {
  const candidate = (address: string) => ({
    type: 'ice-candidate',
    peerId: COMPUTER,
    payload: { candidate: `candidate:1 1 udp 2113937663 ${address} 50000 typ host`, sdpMid: '0', sdpMLineIndex: 0 },
  });
  const added = (pc: FakePeerConnection) =>
    pc.addIceCandidate.mock.calls.map(([c]) => (c as RTCIceCandidateInit).candidate?.split(' ')[4]);

  // Regression: the agent sends its candidates a few milliseconds before its answer. The
  // panel dropped them, the agent's Tailscale address among them, and a panel outside the
  // home network never connected.
  it('keeps the candidates that arrive before the answer and adds them after it', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    act(() => socket.serverUp());
    await flush();

    act(() => {
      socket.fire('ice-candidate', candidate('192.168.1.160'));
      socket.fire('ice-candidate', candidate('100.79.207.62'));
    });
    await flush();
    expect(pc.addIceCandidate).not.toHaveBeenCalled();

    act(() => socket.fire('answer', { type: 'answer', peerId: COMPUTER, payload: { type: 'answer', sdp: 'agent-answer' } }));
    await flush();
    expect(added(pc)).toEqual(['192.168.1.160', '100.79.207.62']);

    act(() => socket.fire('ice-candidate', candidate('172.20.0.5')));
    await flush();
    expect(added(pc)).toEqual(['192.168.1.160', '100.79.207.62', '172.20.0.5']);
  });

  // Regression: SIPSorcery writes "2318853706 1 udp ... typ host" without "candidate:",
  // Chrome refused it and the panel lost all of the agent's addresses.
  it('adds the candidate: prefix the agent leaves out', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);

    act(() =>
      socket.fire('ice-candidate', {
        type: 'ice-candidate',
        peerId: COMPUTER,
        payload: { candidate: '2318853706 1 udp 2113937663 100.79.207.62 54208 typ host generation 0', sdpMid: '0', sdpMLineIndex: 0 },
      }));
    await flush();

    expect(pc.addIceCandidate).toHaveBeenCalledWith(expect.objectContaining({
      candidate: 'candidate:2318853706 1 udp 2113937663 100.79.207.62 54208 typ host generation 0',
    }));
    expect(added(pc)).toEqual(['100.79.207.62']);
  });
});

describe('WebRTCProvider that may use only the mesh', () => {
  const candidate = (address: string) => `1560480682 1 udp 2113937663 ${address} 53306 typ host generation 0`;
  const answer = (...addresses: string[]) => ['v=0', ...addresses.map((a) => `a=candidate:${candidate(a)}`), ''].join('\r\n');

  beforeEach(() => window.history.replaceState(null, '', '/?yol=mesh'));
  afterEach(() => window.history.replaceState(null, '', '/'));

  const open = async () => {
    renderProvider();
    const { socket, pc } = await connect();
    act(() => socket.serverUp());
    await flush();
    return { socket, pc };
  };

  it("uses the computer's mesh addresses and tells it none of its own", async () => {
    const { socket, pc } = await open();
    act(() => pc.onicecandidate?.({ candidate: { candidate: `candidate:${candidate('192.168.1.40')}`, sdpMid: '0' } }));
    expect(socket.emitted.filter((e) => e.event === 'ice-candidate')).toHaveLength(0);

    act(() => socket.fire('ice-candidate', { type: 'ice-candidate', peerId: COMPUTER, payload: { candidate: candidate('192.168.1.27'), sdpMid: '0', sdpMLineIndex: 0 } }));
    act(() => socket.fire('answer', { type: 'answer', payload: { type: 'answer', sdp: answer('192.168.1.27', '100.64.0.1') } }));
    await flush();
    act(() => socket.fire('ice-candidate', { type: 'ice-candidate', peerId: COMPUTER, payload: { candidate: candidate('100.64.0.1'), sdpMid: '0', sdpMLineIndex: 0 } }));
    act(() => socket.fire('ice-candidate', { type: 'ice-candidate', peerId: COMPUTER, payload: { candidate: candidate('100.79.207.62'), sdpMid: '0', sdpMLineIndex: 0 } }));
    await flush();

    expect(pc.remoteDescription?.sdp).toBe(answer('100.64.0.1'));
    expect(pc.addIceCandidate.mock.calls.map(([c]) => c.candidate)).toEqual([`candidate:${candidate('100.64.0.1')}`]);
  });

  it('says so when the computer is not in the mesh', async () => {
    const { socket, pc } = await open();
    act(() => socket.fire('answer', { type: 'answer', payload: { type: 'answer', sdp: answer('192.168.1.27', '100.79.207.62') } }));
    await flush();

    expect(status()).toBe('failed');
    expect(ctx.connections.get(COMPUTER)?.error).toMatch(/mesh adresi yok/);
    expect(pcs()).toHaveLength(1);
  });
});

describe('WebRTCProvider mouse moves', () => {
  // Regression: only channels the agent opened were registered, so the panel's own
  // "input-move" was never found and every move took the reliable channel.
  it('uses the fast channel once the agent greets on it', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    const opened = pc.createDataChannel.mock.results.map((r) => r.value as FakeDataChannel);
    const fast = opened.find((c) => c.label === FAST_MOVE_LABEL)!;
    const reliable = pc.remoteChannel('input');

    const channels = ctx.dataChannels.get(COMPUTER)!;
    const sender = new MouseMoveSender(
      () => ({ reliable: channels.get('input'), fast: channels.get(FAST_MOVE_LABEL) }),
      (send) => send(),
    );
    sender.move(1, 2);
    expect(reliable.send).toHaveBeenCalledTimes(1);
    expect(fast.send).not.toHaveBeenCalled();

    fast.onmessage?.({ data: new ArrayBuffer(1) });
    sender.move(3, 4);
    expect(fast.send).toHaveBeenCalledTimes(1);
    expect(reliable.send).toHaveBeenCalledTimes(1);
  });
});

describe('WebRTCProvider screen state', () => {
  it('knows when Windows does not show the agent the screen, and forgets it with the session', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));
    const input = pc.remoteChannel('input');
    expect(ctx.connections.get(COMPUTER)?.screenAvailable).toBeUndefined(); // an older agent says nothing

    act(() => input.onmessage?.({ data: new Uint8Array([0x31, 0]).buffer }));
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ status: 'connected', screenAvailable: false });
    act(() => input.onmessage?.({ data: new Uint8Array([0x31, 1]).buffer }));
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ screenAvailable: true, inRemoteDesktop: false });
    act(() => input.onmessage?.({ data: new Uint8Array([0x31, 1, 1]).buffer }));
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ screenAvailable: true, inRemoteDesktop: true });

    act(() => ctx.disconnect(COMPUTER));
    await connect();
    expect(ctx.connections.get(COMPUTER)?.screenAvailable).toBeUndefined();
    expect(ctx.connections.get(COMPUTER)?.inRemoteDesktop).toBeUndefined();
  });
});

describe('WebRTCProvider with a computer that a meeting shows', () => {
  const session = async () => {
    renderProvider();
    const { pc } = await connect();
    act(() => pc.setConnectionState('connected'));
    act(() => ctx.setInMeeting(COMPUTER, true));
    return pc;
  };
  afterEach(() => useAppStore.setState({ selectedComputerId: null }));

  it('goes on when its window closes, and ends with the meeting', async () => {
    const pc = await session();
    act(() => ctx.closeWindow(COMPUTER));
    expect(pc.close).not.toHaveBeenCalled();
    act(() => ctx.setInMeeting(COMPUTER, false));
    expect(pc.close).toHaveBeenCalled();
  });

  it('goes on after the meeting while its window is open', async () => {
    const pc = await session();
    useAppStore.setState({ selectedComputerId: COMPUTER });
    act(() => ctx.setInMeeting(COMPUTER, false));
    expect(pc.close).not.toHaveBeenCalled();
    act(() => ctx.closeWindow(COMPUTER));
    expect(pc.close).toHaveBeenCalled();
  });
});

describe('WebRTCProvider recording', () => {
  const START = [0x34, 1];
  const STOP = [0x34, 0];
  const sent = (channel: FakeDataChannel) => channel.send.mock.calls.map(([data]) => Array.from(new Uint8Array(data)));
  const say = (channel: FakeDataChannel, state: object) => {
    const json = new TextEncoder().encode(JSON.stringify({ number: 1, on: false, running: false, elapsedMs: 0, end: null, saved: null, ...state }));
    act(() => channel.onmessage?.({ data: new Uint8Array([0x35, ...Array.from(json)]).buffer }));
  };
  const session = async () => {
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));
    return { pc, input: pc.remoteChannel('input') };
  };
  const notices = () => useAppStore.getState().notifications;

  beforeEach(() => useAppStore.setState({ selectedComputerId: COMPUTER, privateComputerId: null }));
  afterEach(() => jest.useRealTimers());

  it('starts and stops it, and tells when it is saved', async () => {
    renderProvider();
    const { input } = await session();
    expect(ctx.connections.get(COMPUTER)?.recording).toBeUndefined();
    say(input, { number: 0 });
    expect(ctx.connections.get(COMPUTER)?.recording).toMatchObject({ on: false });
    expect(input.send).not.toHaveBeenCalled(); // never by itself

    act(() => ctx.setRecording(COMPUTER, true));
    say(input, { on: true });
    say(input, { on: true, running: true, elapsedMs: 100 });
    act(() => ctx.setRecording(COMPUTER, false));
    expect(sent(input)).toEqual([START, STOP]);
    expect(notices()).toEqual([]);
    say(input, { end: 'stopped', saved: '20261225-100000', elapsedMs: 5000 });
    expect(notices()).toMatchObject([{ title: 'Kayıt bitti', message: expect.stringContaining('0:05') }]);
    expect(notices()[0].action).toBeUndefined(); // the remote screen covers the page
  });

  it('ends it with the window, and waits for the agent to hear that', async () => {
    renderProvider();
    const { pc, input } = await session();
    say(input, { on: true, running: true });
    jest.useFakeTimers();
    act(() => {
      ctx.disconnect(COMPUTER);
      useAppStore.setState({ selectedComputerId: null });
    });
    expect(sent(input)).toEqual([STOP]);
    expect(status()).toBe('disconnected');
    expect(ctx.peerConnections.has(COMPUTER)).toBe(false);
    expect(pc.close).not.toHaveBeenCalled();

    say(input, { end: 'stopped', saved: '20261225-100000', elapsedMs: 5000 });
    expect(notices()).toHaveLength(1);
    act(() => notices()[0].action?.onClick());
    expect(useAppStore.getState().activeView).toBe('recordings');
    act(() => void jest.advanceTimersByTime(1000));
    expect(pc.close).toHaveBeenCalledTimes(1);
  });

  it('tells about one that ended while the connection was gone', async () => {
    renderProvider();
    const first = await session();
    say(first.input, { on: true, running: true });
    act(() => first.pc.setConnectionState('failed'));

    const second = await session();
    say(second.input, { end: 'no_viewer', saved: '20261225-100000', elapsedMs: 5000 });
    expect(notices()).toMatchObject([{ type: 'warning', message: expect.stringContaining('kimse bağlı olmadığı') }]);

    // The next session hears the same, which is no news.
    act(() => second.pc.setConnectionState('failed'));
    const third = await session();
    say(third.input, { end: 'no_viewer', saved: '20261225-100000', elapsedMs: 5000 });
    expect(notices()).toHaveLength(1);
  });
});

describe('WebRTCProvider screens', () => {
  it('knows the screens the agent lists, and forgets them with the session', async () => {
    renderProvider();
    const { socket, pc } = await connect();
    await negotiate(socket);
    act(() => pc.setConnectionState('connected'));
    const input = pc.remoteChannel('input');
    const receive = (text: string) =>
      act(() => input.onmessage?.({ data: Uint8Array.from(new TextEncoder().encode(`\x32${text}`)).buffer }));
    const displays = [
      { id: 'one', name: 'DELL', x: 0, y: 0, width: 1920, height: 1080, primary: true, builtIn: false },
      { id: 'two', name: '', x: 1920, y: 0, width: 1920, height: 1080, primary: false, builtIn: false },
    ];

    receive(JSON.stringify({ shown: 'one', displays }));
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ shownDisplay: 'one', displays });
    receive('broken');
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ shownDisplay: 'one', displays });
    receive(JSON.stringify({ shown: 'two', displays }));
    expect(ctx.connections.get(COMPUTER)).toMatchObject({ status: 'connected', shownDisplay: 'two' });

    act(() => ctx.disconnect(COMPUTER));
    await connect();
    expect(ctx.connections.get(COMPUTER)?.displays).toBeUndefined();
    expect(ctx.connections.get(COMPUTER)?.shownDisplay).toBeUndefined();
  });
});

describe('normalizeRemoteCandidate', () => {
  it('keeps a browser candidate and the end-of-candidates marker as they are', () => {
    const browser = { candidate: 'candidate:1 1 udp 1 1.2.3.4 5 typ host', sdpMid: '0' };
    expect(normalizeRemoteCandidate(browser)).toBe(browser);
    const end = { candidate: '', sdpMid: '0' };
    expect(normalizeRemoteCandidate(end)).toBe(end);
  });
});
