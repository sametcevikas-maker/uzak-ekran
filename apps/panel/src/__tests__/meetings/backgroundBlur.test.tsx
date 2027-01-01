/**
 * @jest-environment jsdom
 */
import { act, renderHook } from '@testing-library/react';
import type { LocalVideoTrack, Room } from 'livekit-client';
import { useRoomCamera } from '@/hooks/useRoomCamera';
import { blurSupported, isBlurred, setBlur, STARTS_WITHIN_MS } from '@/lib/backgroundBlur';
import { useAppStore } from '@/store';

const mockCamera = jest.fn();
jest.mock('livekit-client', () => ({
  createLocalVideoTrack: (options: unknown) => mockCamera(options),
  Track: { Source: { Camera: 'camera' } },
  VideoPresets: { h720: { resolution: {} } },
}));

type Processor = { name: string; onFrameProcessed: (stats: { filterTimeMs: number }) => void };
let mockMade: Processor[] = [];
jest.mock('@livekit/track-processors', () => ({
  BackgroundProcessor: (options: Omit<Processor, 'name'>, name: string) => {
    const processor = { ...options, name };
    mockMade.push(processor);
    return processor;
  },
}));

beforeAll(() => {
  // What jsdom lacks, for the question whether this browser can blur.
  Object.assign(globalThis, {
    VideoFrame: class {},
    createImageBitmap: () => undefined,
    OffscreenCanvas: class {
      getContext() {
        return { getExtension: () => null };
      }
    },
  });
  Object.defineProperty(HTMLCanvasElement.prototype, 'captureStream', { value: () => undefined, configurable: true });
});

beforeEach(() => {
  mockMade = [];
  mockCamera.mockReset();
  useAppStore.setState({ meetingPrefs: { microphone: true, camera: true }, notifications: [] });
});

function camera({ broken = false, processor }: { broken?: boolean; processor?: { name: string } } = {}) {
  let set: { name: string } | undefined = processor;
  return {
    getProcessor: () => set,
    setProcessor: jest.fn(async (next: { name: string }) => {
      if (broken) throw new Error('no model');
      set = next;
    }),
    stopProcessor: jest.fn(async () => {
      set = undefined;
    }),
    stop: jest.fn(),
  };
}
const asTrack = (track: ReturnType<typeof camera>) => track as unknown as LocalVideoTrack;
const settle = () => act(async () => void (await new Promise((resolve) => setTimeout(resolve))));
const picture = (processor = mockMade[mockMade.length - 1]) => act(async () => processor.onFrameProcessed({ filterTimeMs: 5 }));

test('a browser with the pieces can blur', () => {
  expect(blurSupported()).toBe(true);
});

test('is on only once a blurred picture has come', async () => {
  const track = camera();
  const done = jest.fn();
  void setBlur(asTrack(track), true).then(done);
  await settle();
  expect(isBlurred(asTrack(track))).toBe(true);
  expect(done).not.toHaveBeenCalled();
  await picture();
  await settle();
  expect(done).toHaveBeenCalled();
});

test('asking twice makes one processor, and off takes it away again', async () => {
  const track = camera();
  const first = setBlur(asTrack(track), true);
  const second = setBlur(asTrack(track), true);
  expect(second).toBe(first);
  await settle();
  await picture();
  await first;
  expect(mockMade).toHaveLength(1);
  await setBlur(asTrack(track), false);
  expect(isBlurred(asTrack(track))).toBe(false);
});

test('a processor that does not start is an error, and can be tried again', async () => {
  const track = camera({ broken: true });
  await expect(setBlur(asTrack(track), true)).rejects.toThrow('no model');
  await expect(setBlur(asTrack(track), true)).rejects.toThrow('no model');
  expect(track.setProcessor).toHaveBeenCalledTimes(2);
});

test('gives up when no blurred picture ever comes', async () => {
  jest.useFakeTimers();
  try {
    const track = camera();
    const failed = jest.fn();
    void setBlur(asTrack(track), true).catch(failed);
    await jest.advanceTimersByTimeAsync(STARTS_WITHIN_MS);
    expect(failed).toHaveBeenCalled();
    expect(track.stopProcessor).toHaveBeenCalled();
  } finally {
    jest.useRealTimers();
  }
});

/** A room whose camera was switched on before (`published`) or never. */
function room(published?: ReturnType<typeof camera>) {
  const me = {
    isCameraEnabled: false,
    getTrackPublication: () => published && { videoTrack: published },
    setCameraEnabled: jest.fn(async () => undefined),
    publishTrack: jest.fn(async () => undefined),
    unpublishTrack: jest.fn(async () => undefined),
  };
  return { me, room: { localParticipant: me, state: 'connected', getActiveDevice: () => undefined } as unknown as Room };
}
const want = (blur: boolean) => useAppStore.setState({ meetingPrefs: { microphone: true, camera: true, blur } });

test('a camera switched on in the room is blurred before anybody gets it', async () => {
  want(true);
  const fresh = camera();
  mockCamera.mockResolvedValue(fresh);
  const { me, room: r } = room();
  const { result } = renderHook(() => useRoomCamera(r));
  act(() => void result.current.turn(true));
  await settle();
  expect(me.publishTrack).not.toHaveBeenCalled();
  await picture();
  await settle();
  expect(me.publishTrack).toHaveBeenCalledWith(fresh);
  expect(me.setCameraEnabled).not.toHaveBeenCalled();
});

test('when it cannot be blurred the camera stays off', async () => {
  want(true);
  const fresh = camera({ broken: true });
  mockCamera.mockResolvedValue(fresh);
  const { me, room: r } = room();
  const { result } = renderHook(() => useRoomCamera(r));
  await act(() => result.current.turn(true));
  expect(me.publishTrack).not.toHaveBeenCalled();
  expect(fresh.stop).toHaveBeenCalled();
  expect(useAppStore.getState().meetingPrefs.blur).toBe(false);
  expect(useAppStore.getState().notifications[0].title).toBe('Arka plan bulanıklaştırılamadı');
});

test('a camera that was sent unblurred is replaced, not woken, when blur is wanted', async () => {
  want(true);
  const old = camera();
  const fresh = camera();
  mockCamera.mockResolvedValue(fresh);
  const { me, room: r } = room(old);
  const { result } = renderHook(() => useRoomCamera(r));
  act(() => void result.current.turn(true));
  await settle();
  await picture();
  await settle();
  expect(me.unpublishTrack).toHaveBeenCalledWith(old);
  expect(me.publishTrack).toHaveBeenCalledWith(fresh);
  expect(me.setCameraEnabled).not.toHaveBeenCalled();
});

test('a camera that already is as wanted is woken', async () => {
  want(true);
  const { me, room: r } = room(camera({ processor: { name: 'uzek-blur-1' } }));
  const { result } = renderHook(() => useRoomCamera(r));
  await act(() => result.current.turn(true));
  expect(me.setCameraEnabled).toHaveBeenCalledWith(true);
  expect(mockCamera).not.toHaveBeenCalled();
});

test('chosen while the camera is off, the blur waits for the camera', async () => {
  const track = camera();
  const { room: r } = room(track);
  const { result } = renderHook(() => useRoomCamera(r));
  await act(() => result.current.chooseBlur(true));
  expect(useAppStore.getState().meetingPrefs.blur).toBe(true);
  expect(track.setProcessor).not.toHaveBeenCalled();
});
