import { act, renderHook } from '@testing-library/react';
import { useSessionVideo } from '@/hooks/useSessionVideo';
import { useWebRTC } from '@/components/WebRTCProvider';
import type { Computer, ConnectionState } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));
jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const COMPUTER = { id: 'node-1', name: 'Ofis', online: true } as Computer;
const pc = { getReceivers: () => [{ track: { kind: 'audio' } }, { track: { kind: 'video' } }] };
let connect: jest.Mock;
let disconnect: jest.Mock;
let connection: Partial<ConnectionState> | undefined;

const mockWebRTC = () =>
  (useWebRTC as jest.Mock).mockImplementation(() => ({
    connections: new Map(connection ? [[COMPUTER.id, { computerId: COMPUTER.id, ...connection }]] : []),
    peerConnections: new Map(connection ? [[COMPUTER.id, pc]] : []),
    connect,
    disconnect,
  }));

beforeEach(() => {
  jest.useFakeTimers();
  (global as any).MediaStream = class {
    constructor(public tracks: unknown[]) {}
  };
  Object.defineProperty(HTMLMediaElement.prototype, 'srcObject', { configurable: true, writable: true, value: null });
  connection = undefined;
  connect = jest.fn(async () => {});
  disconnect = jest.fn();
  mockWebRTC();
});
afterEach(() => jest.useRealTimers());

const open = async (computer = COMPUTER) => {
  const hook = renderHook(({ c, wanted }) => useSessionVideo(c, wanted), { initialProps: { c: computer, wanted: true } });
  const update = async (next: Partial<ConnectionState> | undefined, props: { c?: Computer; wanted?: boolean } = {}) => {
    connection = next;
    await act(async () => hook.rerender({ c: computer, wanted: true, ...props }));
  };
  const wait = (ms: number) => act(async () => void (await jest.advanceTimersByTimeAsync(ms)));
  await wait(0);
  return { ...hook, update, wait };
};
const HERE = { status: 'connected', screenAvailable: true, inRemoteDesktop: true } as const;

it('shows the video once it is of this desktop, and hides it as soon as it is not', async () => {
  const { result, update, wait } = await open();
  expect(connect).toHaveBeenCalledWith(COMPUTER.id, expect.any(String), 'token');
  await update({ status: 'connecting' });
  const video = result.current.video!;
  expect(video.muted).toBe(true);
  expect((video.srcObject as any).tracks).toEqual([{ kind: 'video' }]);

  // The computer's own screen, before Windows handed the session over.
  await update({ status: 'connected', screenAvailable: true, inRemoteDesktop: false });
  act(() => void video.dispatchEvent(new Event('loadeddata')));
  await wait(1000);
  expect(result.current.live).toBe(false);

  await update(HERE);
  expect(result.current.live).toBe(false); // the last pictures from before are still coming
  await wait(400);
  expect(result.current.live).toBe(true);

  await update({ ...HERE, screenAvailable: false }); // a permission prompt
  expect(result.current.live).toBe(false);
  await update(HERE);
  expect(result.current.live).toBe(false);
  await wait(400);
  expect(result.current.live).toBe(true);
  await update({ ...HERE, status: 'connecting', reconnecting: true });
  expect(result.current.live).toBe(false);
});

it('waits for the agent on a computer at its sign-in screen, and tries again later after a failure', async () => {
  const { update, wait } = await open({ ...COMPUTER, online: false });
  expect(connect).not.toHaveBeenCalled();
  await update(undefined, { c: COMPUTER });
  await wait(0);
  expect(connect).toHaveBeenCalledTimes(1);
  await update({ status: 'connecting' }, { c: COMPUTER });
  await update({ status: 'disconnected' }, { c: COMPUTER });
  await wait(14_000);
  expect(connect).toHaveBeenCalledTimes(1);
  await wait(1000);
  expect(connect).toHaveBeenCalledTimes(2);
});

it('closes the connection with the private session, unless the normal mode takes it over', async () => {
  const first = await open();
  await first.update(HERE);
  first.unmount();
  expect(disconnect).toHaveBeenCalledWith(COMPUTER.id);

  disconnect.mockClear();
  connection = undefined;
  const second = await open();
  expect(second.result.current.handOver()).toBe(false);
  await second.update(HERE);
  expect(second.result.current.handOver()).toBe(true);
  second.unmount();
  expect(disconnect).not.toHaveBeenCalled();
});

it('does not keep an agent capturing that sees another desktop', async () => {
  const { result, update, wait } = await open();
  await update({ status: 'connected', screenAvailable: true });
  await wait(19_000);
  expect(disconnect).not.toHaveBeenCalled();
  await wait(1000);
  expect(disconnect).toHaveBeenCalledTimes(1);
  await update({ status: 'disconnected' });
  await wait(60_000);
  expect(connect).toHaveBeenCalledTimes(1);
  expect(result.current.video).toBeNull();
});
