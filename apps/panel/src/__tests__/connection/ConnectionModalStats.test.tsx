import { act, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ConnectionModal } from '@/components/ConnectionModal';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));

const COMPUTER = 'node-1';

const videoStats = (timestamp: number, frames: number) =>
  new Map([
    ['v', {
      type: 'inbound-rtp', kind: 'video', timestamp, packetsReceived: frames * 3, packetsLost: 0,
      bytesReceived: frames * 4000, framesDecoded: frames, keyFramesDecoded: 1, frameWidth: 1920, frameHeight: 1080,
    }],
  ]);

const fakePc = (stats: () => Map<string, unknown>) => ({
  addEventListener: jest.fn(),
  removeEventListener: jest.fn(),
  getReceivers: () => [],
  getStats: async () => stats(),
});

const webrtc = (pc: unknown, status: string) => ({
  peerConnections: new Map([[COMPUTER, pc]]),
  dataChannels: new Map(),
  connections: new Map([[COMPUTER, { computerId: COMPUTER, status }]]),
  disconnect: jest.fn(),
  sendInput: jest.fn(),
  toggleFullscreen: jest.fn(),
});

const tick = () =>
  act(async () => {
    jest.advanceTimersByTime(1000);
    for (let i = 0; i < 5; i++) await Promise.resolve();
  });

beforeEach(() => {
  jest.useFakeTimers();
  useAppStore.setState({
    computers: [{ id: COMPUTER, name: 'pc', hostname: 'pc', os: 'windows', online: true } as Computer],
    selectedComputerId: COMPUTER,
  });
  jest.spyOn(HTMLMediaElement.prototype, 'play').mockImplementation(() => Promise.resolve());
  jest.spyOn(HTMLMediaElement.prototype, 'pause').mockImplementation(() => {});
});

afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});

describe('ConnectionModal receive stats', () => {
  // Regression: after a session dropped, a new attempt stuck in "Bağlanıyor..." still showed
  // the old session's "1920x1080 · 20 fps", which looked like video arriving behind the overlay.
  it('does not show the previous session figures while a new one connects', async () => {
    let frames = 0;
    const first = fakePc(() => videoStats(Date.now(), (frames += 20)));
    (useWebRTC as jest.Mock).mockReturnValue(webrtc(first, 'connected'));
    const view = render(<ConnectionModal />);
    await tick();
    await tick();
    expect(screen.getByText(/1920x1080/)).toBeInTheDocument();

    const second = fakePc(() => new Map());
    (useWebRTC as jest.Mock).mockReturnValue(webrtc(second, 'connecting'));
    view.rerender(<ConnectionModal />);
    await tick();

    expect(screen.getByText('Bağlanıyor...')).toBeInTheDocument();
    expect(screen.queryByText(/1920x1080/)).not.toBeInTheDocument();
  });

  it('says which way the picture takes', async () => {
    let frames = 0;
    const pc = fakePc(() => new Map<string, unknown>([
      ...Array.from(videoStats(Date.now(), (frames += 20)).entries()),
      ['P', { id: 'P', type: 'candidate-pair', nominated: true, state: 'succeeded', remoteCandidateId: 'R' }],
      ['R', { id: 'R', type: 'remote-candidate', candidateType: 'host', address: '100.64.0.1' }],
    ]));
    (useWebRTC as jest.Mock).mockReturnValue(webrtc(pc, 'connected'));
    render(<ConnectionModal />);
    await tick();
    await tick();
    expect(screen.getByText(/yol: mesh/)).toBeInTheDocument();
  });
});
