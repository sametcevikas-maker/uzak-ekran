import { DEFAULT_ICE_SERVERS, iceServers } from '@/lib/iceServers';
import { useAppStore } from '@/store';

jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const RELAY = [
  { urls: ['stun:panel.example:3478'] },
  { urls: ['turn:panel.example:3478?transport=udp'], username: '1800000000:user-1', credential: 'secret' },
];
const answer = (body: unknown, status = 200) => ({ ok: status < 300, status, json: async () => body });
const fetchMock = jest.fn();
let accounts = 0;

beforeEach(() => {
  jest.spyOn(console, 'warn').mockImplementation(() => {});
  fetchMock.mockReset();
  (globalThis as any).fetch = fetchMock;
  signIn(`user-${++accounts}`);
});

afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});

const signIn = (id: string) =>
  useAppStore.setState({
    auth: { user: { id } as any, token: 'token-1', refreshToken: 'refresh', authenticated: true },
  });

describe('iceServers', () => {
  it('asks the control plane once and keeps the answer until half its time is over', async () => {
    jest.useFakeTimers();
    fetchMock.mockResolvedValue(answer({ iceServers: RELAY, expiresIn: 100 }));
    expect(await iceServers()).toEqual(RELAY);
    expect(fetchMock.mock.calls[0][0]).toBe('/api/control-plane/ice-servers');
    jest.setSystemTime(Date.now() + 49_000);
    await iceServers();
    expect(fetchMock).toHaveBeenCalledTimes(1);
    jest.setSystemTime(Date.now() + 2_000);
    await iceServers();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('does not hand one account the credentials of another', async () => {
    fetchMock.mockResolvedValue(answer({ iceServers: RELAY, expiresIn: 100 }));
    await iceServers();
    signIn('somebody-else');
    await iceServers();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it.each([
    ['an older control plane', () => Promise.resolve(answer({}, 404))],
    ['an answer of another shape', () => Promise.resolve(answer({ servers: [] }))],
    ['no connection', () => Promise.reject(new TypeError('Failed to fetch'))],
  ])('falls back to the default servers on %s, and asks again next time', async (_name, reply) => {
    fetchMock.mockImplementation(reply);
    expect(await iceServers()).toBe(DEFAULT_ICE_SERVERS);
    await iceServers();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('does not keep a session waiting for a server that does not answer', async () => {
    jest.useFakeTimers();
    fetchMock.mockReturnValue(new Promise(() => {}));
    const servers = iceServers();
    await jest.advanceTimersByTimeAsync(3000);
    expect(await servers).toBe(DEFAULT_ICE_SERVERS);
  });
});
