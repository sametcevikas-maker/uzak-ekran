import { act, render } from '@testing-library/react';
import { useEffect } from 'react';
import { io } from 'socket.io-client';
import { SocketProvider, useSocket } from '@/components/SocketProvider';
import { useAppStore } from '@/store';
import { FakeSocket } from './fakeSocket';

jest.mock('socket.io-client', () => ({ io: jest.fn() }));

const ioMock = io as unknown as jest.Mock;
let sockets: FakeSocket[] = [];

const signIn = (token = 'token-1') =>
  useAppStore.setState({
    auth: { user: null, token, refreshToken: 'refresh', authenticated: true },
  });

/**
 * Behaves like the dashboard before the fix: calls connect() from an effect
 * that depends on connect and re-renders on every store change.
 */
function EagerConsumer() {
  const { connect } = useSocket();
  const auth = useAppStore((s) => s.auth);
  useAppStore(); // re-render on any store change
  useEffect(() => {
    if (auth.authenticated && auth.token) connect('http://localhost:8080', auth.token);
  });
  return null;
}

let ctx: ReturnType<typeof useSocket>;
function Capture() {
  ctx = useSocket();
  return null;
}

const renderProvider = () =>
  render(
    <SocketProvider>
      <EagerConsumer />
      <Capture />
    </SocketProvider>
  );

const liveSockets = () => sockets.filter((s) => !s.closed);
const errorNotifications = () =>
  useAppStore.getState().notifications.filter((n) => n.title === 'Bağlantı Hatası');

beforeEach(() => {
  sockets = [];
  ioMock.mockReset();
  ioMock.mockImplementation((url: string, opts: any) => {
    const socket = new FakeSocket(url, opts);
    sockets.push(socket);
    return socket;
  });
  jest.spyOn(console, 'log').mockImplementation(() => {});
  jest.spyOn(console, 'error').mockImplementation(() => {});
  useAppStore.setState({ notifications: [], computers: [] });
  signIn();
});

afterEach(() => {
  jest.restoreAllMocks();
});

describe('SocketProvider', () => {
  it('opens one socket to the signaling namespace with the token', () => {
    renderProvider();

    expect(sockets).toHaveLength(1);
    expect(sockets[0].url).toBe('http://localhost:8080/signaling');
    expect(sockets[0].authToken()).toBe('token-1');
  });

  it('keeps one socket while the control plane is down and comes back', () => {
    renderProvider();
    const socket = sockets[0];
    act(() => socket.serverUp());
    expect(ctx.connected).toBe(true);

    // Control plane restarts: every failed attempt used to add a notification,
    // re-render the dashboard and open yet another socket.
    act(() => socket.serverDown());
    for (let i = 0; i < 20; i++) {
      act(() => socket.connectError());
    }
    expect(ctx.connected).toBe(false);
    expect(sockets).toHaveLength(1);
    expect(errorNotifications()).toHaveLength(1);

    act(() => socket.serverUp());
    expect(ctx.connected).toBe(true);
    expect(sockets).toHaveLength(1);
    expect(liveSockets()).toEqual([socket]);
  });

  it('shows the connection error again after the next outage', () => {
    renderProvider();
    const socket = sockets[0];
    act(() => socket.connectError());
    act(() => socket.connectError());
    expect(errorNotifications()).toHaveLength(1);
    act(() => socket.serverUp());
    expect(errorNotifications()).toHaveLength(0); // it says "trying again", which is over
    act(() => socket.serverDown());
    act(() => socket.connectError());

    expect(errorNotifications()).toHaveLength(1);
  });

  it('keeps retrying instead of giving up after a few attempts', () => {
    renderProvider();
    expect(sockets[0].opts.reconnection).toBe(true);
    expect(sockets[0].opts.reconnectionAttempts).toBe(Infinity);
  });

  it('sends the refreshed token on reconnect without opening a new socket', () => {
    renderProvider();
    const socket = sockets[0];
    act(() => socket.serverUp());

    act(() => signIn('token-2'));
    expect(sockets).toHaveLength(1);
    expect(socket.closed).toBe(false);
    expect(socket.authToken()).toBe('token-2');
  });

  it('replaces a socket the server closed, and closes the old one', () => {
    renderProvider();
    const first = sockets[0];
    act(() => first.serverUp());
    act(() => first.serverClose());

    act(() => signIn('token-2'));
    expect(sockets).toHaveLength(2);
    expect(first.removeAllListeners).toHaveBeenCalled();
    expect(liveSockets()).toEqual([sockets[1]]);
    expect(sockets[1].authToken()).toBe('token-2');
  });

  it('closes the socket on sign-out', () => {
    renderProvider();
    const socket = sockets[0];
    act(() => socket.serverUp());

    act(() => useAppStore.getState().logout());
    expect(socket.removeAllListeners).toHaveBeenCalled();
    expect(socket.closed).toBe(true);
    expect(ctx.connected).toBe(false);
  });

  it('closes the socket when unmounted', () => {
    const { unmount } = renderProvider();
    const socket = sockets[0];
    unmount();
    expect(socket.closed).toBe(true);
    expect(liveSockets()).toHaveLength(0);
  });

  it('keeps connect stable across renders', () => {
    renderProvider();
    const { connect, disconnect } = ctx;
    act(() => useAppStore.getState().addNotification({ type: 'info', title: 'x', message: 'y' }));
    expect(ctx.connect).toBe(connect);
    expect(ctx.disconnect).toBe(disconnect);
  });

  it('updates the computer list from socket events', () => {
    renderProvider();
    const computer = { id: 'node-1', name: 'PC', hostname: 'pc', online: false } as any;
    act(() => sockets[0].fire('computers:list', [computer]));
    act(() => sockets[0].fire('computer:status', { id: 'node-1', online: true }));
    expect(useAppStore.getState().computers).toEqual([{ ...computer, online: true, stats: undefined }]);
  });
});
