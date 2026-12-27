import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ConnectionModal } from '@/components/ConnectionModal';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));

const COMPUTER = 'node-1';

const connected = (pc: unknown, screenAvailable?: boolean) => {
  const context = {
    peerConnections: new Map([[COMPUTER, pc]]),
    dataChannels: new Map(),
    connections: new Map([[COMPUTER, { computerId: COMPUTER, status: 'connected', screenAvailable }]]),
    closeWindow: jest.fn(),
  };
  (useWebRTC as jest.Mock).mockReturnValue(context);
  return context;
};

class FakeMediaStream {
  constructor(readonly tracks: MediaStreamTrack[]) {}
  getTracks() {
    return this.tracks;
  }
}
(globalThis as any).MediaStream = FakeMediaStream;

beforeEach(() => {
  useAppStore.setState({
    computers: [{ id: COMPUTER, name: 'pc', hostname: 'pc', os: 'windows', online: true } as Computer],
    selectedComputerId: COMPUTER,
    privateComputerId: null,
  });
  jest.spyOn(HTMLMediaElement.prototype, 'play').mockResolvedValue();
  jest.spyOn(HTMLMediaElement.prototype, 'pause').mockImplementation(() => {});
});

afterEach(() => jest.restoreAllMocks());

it('shows the picture again when the window of a running session is closed and opened', () => {
  const video = { kind: 'video', stop: jest.fn() };
  const audio = { kind: 'audio', stop: jest.fn() };
  const pc = {
    addEventListener: jest.fn(),
    removeEventListener: jest.fn(),
    getReceivers: () => [{ track: video }, { track: audio }],
    getStats: async () => new Map(),
  };
  connected(pc);
  const { container } = render(<ConnectionModal />);
  expect(container.querySelector('video')).toBeInTheDocument();

  act(() => useAppStore.setState({ selectedComputerId: null }));
  expect(container.querySelector('video')).not.toBeInTheDocument();
  // A stopped track of a peer connection never shows another frame.
  expect(video.stop).not.toHaveBeenCalled();
  expect(audio.stop).not.toHaveBeenCalled();

  act(() => useAppStore.setState({ selectedComputerId: COMPUTER }));
  expect((container.querySelector('video') as any).srcObject.getTracks()).toEqual([video]);
});

it('says that the computer is locked instead of showing the stand-in picture', () => {
  jest.useFakeTimers();
  const pc = { addEventListener: jest.fn(), removeEventListener: jest.fn(), getReceivers: () => [], getStats: async () => new Map() };
  const context = connected(pc, false);
  render(<ConnectionModal />);
  // Right after a private session the screen comes back within seconds.
  expect(screen.getByRole('status')).toHaveTextContent('ekranı bekleniyor');

  act(() => void jest.advanceTimersByTime(5000));
  expect(screen.getByRole('status')).toHaveTextContent('ekranı kilitli');
  fireEvent.click(screen.getByRole('button', { name: 'Özel bağlan' }));
  expect(context.closeWindow).toHaveBeenCalledWith(COMPUTER);
  expect(useAppStore.getState()).toMatchObject({ selectedComputerId: null, privateComputerId: COMPUTER });
  jest.useRealTimers();
});
