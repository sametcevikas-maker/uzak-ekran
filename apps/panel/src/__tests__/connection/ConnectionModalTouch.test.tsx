import '../signaling/textEncoding';
import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ConnectionModal } from '@/components/ConnectionModal';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import { HOLD_MS } from '@/lib/touchGestures';
import type { Computer, ConnectionState } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));

const COMPUTER = 'node-1';
const BOX = { width: 390, height: 600 };

/** What the agent got: "move 960,540", "down 0", "wheel 100", "text a"... */
let sent: string[];

const record = (data: ArrayBuffer) => {
  const v = new DataView(data);
  switch (v.getUint8(0)) {
    case 0x01: return sent.push(`move ${v.getInt32(1, true)},${v.getInt32(5, true)}`);
    case 0x02: return sent.push(`down ${v.getUint8(1)}`);
    case 0x03: return sent.push(`up ${v.getUint8(1)}`);
    case 0x04: return sent.push(`wheel ${v.getInt32(5, true)}`);
    case 0x05: return sent.push(`key ${v.getUint16(1, true)}`);
    case 0x33: return sent.push(`screen ${new TextDecoder().decode(new Uint8Array(data, 1))}`);
    case 0x07: return sent.push(`text ${new TextDecoder().decode(new Uint8Array(data, 1))}`);
  }
};

const setVideoSize = (video: HTMLVideoElement, width: number, height: number) => {
  Object.defineProperties(video, { videoWidth: { value: width, configurable: true }, videoHeight: { value: height, configurable: true } });
  act(() => void video.dispatchEvent(new Event('resize')));
};

const open = (coarse: boolean, state: Partial<ConnectionState> = {}) => {
  window.matchMedia = ((query: string) => ({
    matches: coarse && query === '(pointer: coarse)',
    addEventListener: () => {},
    removeEventListener: () => {},
  })) as unknown as typeof window.matchMedia;
  const input = { readyState: 'open', bufferedAmount: 0, send: record };
  const pc = { addEventListener: jest.fn(), removeEventListener: jest.fn(), getReceivers: () => [], getStats: async () => new Map() };
  (useWebRTC as jest.Mock).mockReturnValue({
    peerConnections: new Map([[COMPUTER, pc]]),
    dataChannels: new Map([[COMPUTER, new Map([['input', input]])]]),
    connections: new Map([[COMPUTER, { computerId: COMPUTER, status: 'connected', ...state }]]),
    disconnect: jest.fn(),
    sendInput: jest.fn(),
    requestScreenshot: jest.fn(),
    toggleFullscreen: jest.fn(),
    setQuality: jest.fn(),
  });
  const view = render(<ConnectionModal />);
  const video = view.container.querySelector('video') as HTMLVideoElement;
  setVideoSize(video, 1920, 1080);
  video.getBoundingClientRect = () => ({ left: 0, top: 48, ...BOX }) as DOMRect;
  Object.defineProperties(video.parentElement, { clientWidth: { value: BOX.width }, clientHeight: { value: BOX.height } });
  return video;
};

const touch = (video: HTMLElement, type: string, ...points: [number, number][]) => {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.assign(event, { touches: points.map(([clientX, clientY], identifier) => ({ identifier, clientX, clientY, target: video })) });
  act(() => void video.dispatchEvent(event));
  return event;
};

const tap = (video: HTMLElement, x: number, y: number) => {
  touch(video, 'touchstart', [x, y]);
  return touch(video, 'touchend');
};

beforeEach(() => {
  jest.useFakeTimers();
  sent = [];
  useAppStore.setState({
    computers: [{ id: COMPUTER, name: 'pc', hostname: 'pc', os: 'windows', online: true } as Computer],
    selectedComputerId: COMPUTER,
    touchMode: 'pointer',
    touchHintSeen: true,
  });
  jest.spyOn(HTMLMediaElement.prototype, 'play').mockImplementation(() => Promise.resolve());
  jest.spyOn(HTMLMediaElement.prototype, 'pause').mockImplementation(() => {});
});

afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});

describe('ConnectionModal on a phone', () => {
  it('clicks where the pointer is, not where the finger is', () => {
    const video = open(true);
    const end = tap(video, 20, 100);
    expect(sent).toEqual(['move 960,540', 'down 0', 'up 0']);
    // Otherwise the browser clicks once more, as a mouse.
    expect(end.defaultPrevented).toBe(true);
  });

  it('right-clicks when the finger rests', () => {
    const video = open(true);
    touch(video, 'touchstart', [20, 100]);
    act(() => void jest.advanceTimersByTime(HOLD_MS));
    expect(sent).toEqual([]);
    touch(video, 'touchend');
    expect(sent).toEqual(['move 960,540', 'down 1', 'up 1']);
  });

  it('double-clicks one spot in touch mode, even if the taps are a little apart', () => {
    useAppStore.setState({ touchMode: 'touch' });
    const video = open(true);
    tap(video, 195, 348);
    tap(video, 201, 352);
    expect(sent).toEqual(['move 960,540', 'down 0', 'up 0', 'move 960,540', 'down 0', 'up 0']);
  });

  it('sends nothing while only watching', () => {
    useAppStore.setState({ touchMode: 'view' });
    const video = open(true);
    tap(video, 195, 348);
    touch(video, 'touchstart', [195, 348]);
    act(() => void jest.advanceTimersByTime(HOLD_MS));
    touch(video, 'touchmove', [195, 300]);
    touch(video, 'touchmove', [195, 250]);
    touch(video, 'touchend');
    expect(sent).toEqual([]);
    expect(screen.queryByRole('button', { name: 'Klavyeyi aç' })).not.toBeInTheDocument();
  });

  it('types with the on-screen keyboard and its extra keys', () => {
    open(true);
    fireEvent.click(screen.getByRole('button', { name: 'Klavyeyi aç' }));
    const field = screen.getByLabelText('Uzak bilgisayara yaz') as HTMLTextAreaElement;
    expect(field).toHaveFocus();
    fireEvent.input(field, { target: { value: `${field.value}ş` } });
    fireEvent.input(field, { target: { value: field.value.slice(0, -1) } });
    fireEvent.click(screen.getByRole('button', { name: 'Ctrl' }));
    fireEvent.input(field, { target: { value: `${field.value}v` } });
    fireEvent.click(screen.getByRole('button', { name: 'Esc' }));
    expect(sent).toEqual(['text ş', 'key 8', 'key 17', 'key 86', 'key 27']);
  });
});

describe('ConnectionModal on a laptop with a touchscreen', () => {
  it('clicks where the finger is, whatever was chosen on a phone', () => {
    const video = open(false);
    tap(video, 195, 348);
    expect(sent).toEqual(['move 960,540', 'down 0', 'up 0']);
    expect(screen.queryByRole('button', { name: 'Klavyeyi aç' })).not.toBeInTheDocument();
    expect(screen.getByLabelText('Video kalitesi')).toBeInTheDocument();
  });
});

describe('ConnectionModal with two remote screens', () => {
  const screens: Partial<ConnectionState> = {
    shownDisplay: 'one',
    displays: [
      { id: 'one', name: 'DELL', x: 0, y: 0, width: 1920, height: 1080, primary: true, builtIn: false },
      { id: 'two', name: 'LG', x: 1920, y: 0, width: 1920, height: 1080, primary: false, builtIn: false },
    ],
  };
  const chooseSecond = () => {
    fireEvent.click(screen.getByRole('button', { name: 'Ekran seç: 1, DELL' }));
    fireEvent.click(screen.getByRole('radio', { name: /LG/ }));
  };

  it('shows the other one on a phone, also while only watching', () => {
    useAppStore.setState({ touchMode: 'view' });
    open(true, screens);
    chooseSecond();
    expect(sent).toEqual(['screen two']);
  });

  it('keeps the pointer at the same place of the picture when the other one is upright', () => {
    const video = open(true, screens);
    tap(video, 20, 100);
    chooseSecond();
    setVideoSize(video, 1080, 1920);
    act(() => void jest.advanceTimersByTime(1000)); // not a double tap
    sent = [];
    tap(video, 20, 100);
    expect(sent).toEqual(['move 540,960', 'down 0', 'up 0']);
  });

  it('lets go of a held button first on a computer, and gives the keyboard back to the picture', () => {
    const video = open(false, screens);
    fireEvent.mouseDown(video, { button: 0, clientX: 195, clientY: 348 });
    chooseSecond();
    expect(sent).toEqual(['move 960,540', 'down 0', 'up 0', 'screen two']);
    expect(video).toHaveFocus();
  });

  it('offers no choice when the agent lists none', () => {
    open(true);
    expect(screen.queryByRole('button', { name: /Ekran seç/ })).not.toBeInTheDocument();
  });
});
