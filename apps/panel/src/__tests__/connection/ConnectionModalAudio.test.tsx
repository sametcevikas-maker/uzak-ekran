import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ConnectionModal } from '@/components/ConnectionModal';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));

const COMPUTER = 'node-1';

class FakeMediaStream {
  constructor(readonly tracks: { kind: string; stop: () => void }[]) {}
  getTracks() {
    return this.tracks;
  }
}
(globalThis as any).MediaStream = FakeMediaStream;

class FakePeerConnection {
  private listeners: ((e: { track: unknown }) => void)[] = [];
  addEventListener = (_: string, listener: (e: { track: unknown }) => void) => this.listeners.push(listener);
  removeEventListener = jest.fn();
  getReceivers = () => [];
  getStats = async () => new Map();
  /** The agent's track arrives. */
  track(kind: string) {
    const track = { kind, stop: jest.fn() };
    this.listeners.forEach((l) => l({ track }));
    return track;
  }
}

let audioPlay: jest.Mock;

const flush = () =>
  act(async () => {
    for (let i = 0; i < 5; i++) await Promise.resolve();
  });

const renderConnected = () => {
  const pc = new FakePeerConnection();
  (useWebRTC as jest.Mock).mockReturnValue({
    peerConnections: new Map([[COMPUTER, pc]]),
    dataChannels: new Map(),
    connections: new Map([[COMPUTER, { computerId: COMPUTER, status: 'connected' }]]),
    disconnect: jest.fn(),
    sendInput: jest.fn(),
    requestScreenshot: jest.fn(),
    toggleFullscreen: jest.fn(),
    setQuality: jest.fn(),
  });
  const view = render(<ConnectionModal />);
  return { pc, audio: view.container.querySelector('audio') as HTMLAudioElement };
};

beforeEach(() => {
  useAppStore.setState({
    computers: [{ id: COMPUTER, name: 'pc', hostname: 'pc', os: 'windows', online: true } as Computer],
    selectedComputerId: COMPUTER,
  });
  audioPlay = jest.fn(async () => {});
  jest.spyOn(HTMLMediaElement.prototype, 'play').mockImplementation(function (this: HTMLMediaElement) {
    return this instanceof HTMLAudioElement ? audioPlay() : Promise.resolve();
  });
  jest.spyOn(HTMLMediaElement.prototype, 'pause').mockImplementation(() => {});
});

afterEach(() => jest.restoreAllMocks());

describe('ConnectionModal sound', () => {
  it('plays the agent audio track in its own element', async () => {
    const { pc, audio } = renderConnected();
    let track: unknown;
    act(() => {
      track = pc.track('audio');
    });
    await flush();

    expect((audio as any).srcObject.getTracks()).toEqual([track]);
    expect(audioPlay).toHaveBeenCalledTimes(1);
    expect(screen.queryByText(/sesini açmak için tıklayın/)).not.toBeInTheDocument();
  });

  it('offers a button when the browser blocks autoplay, and plays on click', async () => {
    audioPlay.mockRejectedValueOnce(new DOMException('autoplay', 'NotAllowedError'));
    const { pc } = renderConnected();
    act(() => {
      pc.track('video');
      pc.track('audio');
    });
    await flush();

    const button = screen.getByText(/sesini açmak için tıklayın/);
    expect(screen.getAllByRole('button', { name: 'Sesi aç' })[0]).toBeInTheDocument();

    await act(async () => {
      fireEvent.click(button);
    });
    await flush();
    expect(audioPlay).toHaveBeenCalledTimes(2);
    expect(screen.queryByText(/sesini açmak için tıklayın/)).not.toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'Sesi kapat' })[0]).toBeInTheDocument();
  });

  it('mutes and unmutes with the sound button', async () => {
    const { pc, audio } = renderConnected();
    act(() => {
      pc.track('audio');
    });
    await flush();

    fireEvent.click(screen.getAllByRole('button', { name: 'Sesi kapat' })[0]);
    expect(audio.muted).toBe(true);
    await act(async () => {
      fireEvent.click(screen.getAllByRole('button', { name: 'Sesi aç' })[0]);
    });
    expect(audio.muted).toBe(false);
  });
});
