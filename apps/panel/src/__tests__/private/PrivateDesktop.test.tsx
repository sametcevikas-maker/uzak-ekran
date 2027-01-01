import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { PrivateDesktop } from '@/components/PrivateDesktop';
import { ComputerGrid } from '@/components/ComputerGrid';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import { signedIn } from '../chat/rows';
import { WRONG_LOGIN } from '@/lib/privateDesktop';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));
jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));
jest.mock('@/lib/privateSession', () => ({
  loadGuacamole: async () => ({}),
  supportedMedia: () => ({ audio: ['audio/L16'], video: [], image: ['image/png'] }),
}));
const mockHandOver = jest.fn(() => false);
const mockVideoWanted = jest.fn();
jest.mock('@/hooks/useSessionVideo', () => ({
  useSessionVideo: (_: unknown, wanted: boolean) => {
    mockVideoWanted(wanted);
    return { video: null, live: false, handOver: mockHandOver };
  },
}));
let screenProps: any;
jest.mock('@/components/PrivateScreen', () => ({
  PRIVATE_BAR_HEIGHT: 48,
  PrivateScreen: (props: unknown) => {
    screenProps = props;
    return <div data-testid="remote" />;
  },
}));

const COMPUTER = 'node-1';
let connect: jest.Mock;
let disconnect: jest.Mock;
let requests: { method: string; path: string; body: any }[];
let answers: Record<string, { status: number; body: unknown }>;

const setComputer = (online: boolean) =>
  useAppStore.setState({
    auth: signedIn(),
    computers: [{ id: COMPUTER, name: 'Ofis', hostname: 'ofis', os: 'windows', online } as Computer],
    privateComputerId: COMPUTER,
    selectedComputerId: null,
    notifications: [],
  });

const useConnections = (status?: string) =>
  (useWebRTC as jest.Mock).mockReturnValue({
    connections: new Map(status ? [[COMPUTER, { computerId: COMPUTER, status }]] : []),
    connect,
    disconnect,
  });

beforeEach(() => {
  localStorage.clear();
  screenProps = null;
  connect = jest.fn(async () => {});
  disconnect = jest.fn(async () => {});
  requests = [];
  answers = {
    'GET desktop': { status: 200, body: { enabled: true, state: 'on', manual: '', addresses: ['100.64.0.10:3389'], reachable: '100.64.0.10:3389' } },
    'POST sessions': { status: 201, body: { ticket: 'bilet' } },
    'POST release': { status: 200, body: {} },
  };
  global.fetch = jest.fn(async (url: string, init: RequestInit) => {
    requests.push({ method: init.method!, path: url, body: init.body && JSON.parse(init.body as string) });
    const answer = answers[`${init.method} ${url.split('/').pop()}`];
    return { ok: answer.status < 400, status: answer.status, json: async () => answer.body };
  }) as unknown as typeof fetch;
  setComputer(true);
  useConnections();
});

const signIn = async (user = 'ornek@outlook.com', password = 'parola') => {
  fireEvent.change(screen.getByLabelText(/Windows kullanıcısı/), { target: { value: user } });
  fireEvent.change(screen.getByLabelText(/Windows parolası/), { target: { value: password } });
  await act(async () => void fireEvent.click(screen.getByRole('button', { name: 'Özel bağlan' })));
};

it('opens from the card, also when the agent is offline (Windows sign-in screen)', () => {
  setComputer(false);
  useAppStore.setState({ privateComputerId: null });
  render(<ComputerGrid />);
  expect(screen.getByRole('button', { name: /Çevrimdışı/ })).toBeDisabled();
  fireEvent.click(screen.getByRole('button', { name: 'Özel bağlan' }));
  expect(useAppStore.getState().privateComputerId).toBe(COMPUTER);
  expect(useAppStore.getState().selectedComputerId).toBeNull();
  expect(connect).not.toHaveBeenCalled();
});

it('signs in with a ticket; the password goes in the body only and is not stored', async () => {
  render(<PrivateDesktop />);
  await screen.findByText(/Uzak masaüstü hazır/);
  await signIn();
  await screen.findByTestId('remote');
  expect(screenProps.ticket).toBe('bilet');
  const session = requests.find((r) => r.path.endsWith('/sessions'))!;
  expect(session.body).toMatchObject({ username: 'ornek@outlook.com', password: 'parola', audio: ['audio/L16'] });
  expect(requests.some((r) => r.path.includes('parola'))).toBe(false);
  expect(JSON.stringify({ ...localStorage })).toContain('ornek@outlook.com');
  expect(JSON.stringify({ ...localStorage })).not.toContain('"parola"');
});

it('ends the normal session on that computer first', async () => {
  useConnections('connected');
  render(<PrivateDesktop />);
  await signIn();
  expect(disconnect).toHaveBeenCalledWith(COMPUTER);
});

it('asks again after a refused sign-in and says why', async () => {
  render(<PrivateDesktop />);
  await signIn();
  await screen.findByTestId('remote');
  act(() => screenProps.onEnd({ code: WRONG_LOGIN, reason: 'Windows girişi reddetti.' }));
  expect(screen.getByRole('alert')).toHaveTextContent('Windows girişi reddetti.');
  expect(screen.getByLabelText(/Windows kullanıcısı/)).toHaveValue('ornek@outlook.com');
  expect(screen.getByLabelText(/Windows parolası/)).toHaveValue('');
});

it('keeps the password for another try when the connection dropped, and closes when the user ended it', async () => {
  render(<PrivateDesktop />);
  await signIn();
  await screen.findByTestId('remote');
  act(() => screenProps.onEnd({ code: 0x0208, reason: 'Bilgisayarla bağlantı koptu.' }));
  expect(screen.getByLabelText(/Windows parolası/)).toHaveValue('parola');
  await signIn();
  act(() => screenProps.onEnd({ code: 0, reason: null }));
  expect(useAppStore.getState().privateComputerId).toBeNull();
});

it('asks for the address when the computer never told it', async () => {
  answers['GET desktop'].body = { enabled: true, state: '', manual: '', addresses: [], reachable: '' };
  answers['PUT desktop'] = { status: 200, body: { manual: '10.0.0.5' } };
  render(<PrivateDesktop />);
  await screen.findByText(/adresi bilinmiyor/);
  fireEvent.change(screen.getByLabelText('Bilgisayarın adresi'), { target: { value: ' 10.0.0.5 ' } });
  await act(async () => void fireEvent.click(screen.getByRole('button', { name: 'Kaydet' })));
  expect(requests.find((r) => r.method === 'PUT')?.body).toEqual({ address: '10.0.0.5' });
  expect(requests.filter((r) => r.method === 'GET')).toHaveLength(2);
});

it('asks for the address when the server sends null for the list', async () => {
  answers['GET desktop'].body = { enabled: true, state: '', manual: '', addresses: null, reachable: '' };
  render(<PrivateDesktop />);
  await screen.findByText(/adresi bilinmiyor/);
  expect(screen.getByLabelText('Bilgisayarın adresi')).toBeInTheDocument();
});

it('lets nobody but who runs the server set the address', async () => {
  answers['GET desktop'].body = { enabled: true, state: '', manual: '', addresses: [], reachable: '' };
  useAppStore.setState({ auth: signedIn('company_admin') });
  render(<PrivateDesktop />);
  await screen.findByText(/adresi bilinmiyor/);
  expect(screen.queryByLabelText('Bilgisayarın adresi')).not.toBeInTheDocument();
});

describe('going back to the normal mode', () => {
  const start = async () => {
    render(<PrivateDesktop />);
    await signIn();
    await screen.findByTestId('remote');
  };

  it('gives the screen back, then connects as before', async () => {
    await start();
    jest.useFakeTimers();
    await act(async () => screenProps.onSwitchToNormal());
    // Windows ends the private session when its screen goes back.
    act(() => screenProps.onEnd({ code: 0x0209, reason: 'Oturum devralındı' }));
    expect(screen.queryByRole('alert')).toBeNull();
    expect(connect).not.toHaveBeenCalled();
    await act(async () => void (await jest.advanceTimersByTimeAsync(3000)));
    jest.useRealTimers();
    expect(requests.some((r) => r.method === 'POST' && r.path.endsWith('/release'))).toBe(true);
    expect(connect).toHaveBeenCalledWith(COMPUTER, expect.any(String), 'token');
    expect(useAppStore.getState()).toMatchObject({ privateComputerId: null, selectedComputerId: COMPUTER });
  });

  it('goes on with the video that is already coming, without a wait', async () => {
    await start();
    expect(mockVideoWanted).toHaveBeenLastCalledWith(false);
    act(() => screenProps.onConnected());
    expect(mockVideoWanted).toHaveBeenLastCalledWith(true);
    mockHandOver.mockReturnValueOnce(true);
    await act(async () => screenProps.onSwitchToNormal());
    await waitFor(() =>
      expect(useAppStore.getState()).toMatchObject({ privateComputerId: null, selectedComputerId: COMPUTER }),
    );
  });

  it('stays in the private session when the agent cannot do it', async () => {
    answers['POST release'] = { status: 409, body: { code: 'agent_offline' } };
    await start();
    await act(async () => screenProps.onSwitchToNormal());
    await waitFor(() => expect(useAppStore.getState().notifications[0]?.message).toMatch(/ajanı/));
    expect(screen.getByTestId('remote')).toBeInTheDocument();
    expect(connect).not.toHaveBeenCalled();
  });
});
