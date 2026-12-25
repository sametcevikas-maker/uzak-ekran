import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ComputerGrid } from '@/components/ComputerGrid';
import { WAKE_WAIT_MS } from '@/components/WakeButton';
import { useWebRTC } from '@/components/WebRTCProvider';
import { canWake, notWokenText } from '@/lib/wake';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));
jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const WIRED = '[{"mac":"aa:bb:cc:dd:ee:ff","subnet":"192.168.1.0/24","wired":true}]';
const pc = (wake_networks: string) => ({ metadata: { wake_networks } as Record<string, string> });

describe('lib/wake', () => {
  it('can wake a computer whose network is known', () => {
    expect(canWake(pc(WIRED))).toBe(true);
    for (const none of ['', '[]', '{}', 'null', 'broken']) expect(canWake(pc(none))).toBe(false);
    expect(canWake({ metadata: {} })).toBe(false);
  });

  it('guesses why it stayed asleep', () => {
    expect(notWokenText(pc(WIRED))).toContain('tamamen kapalı');
    expect(notWokenText(pc('[{"wired":false}]'))).toContain('kablosuz');
    expect(notWokenText(pc('[{"wired":true,"wake":false}]'))).toContain('ağ kartında uyandırma kapalı');
    expect(notWokenText(pc('[{"wired":true,"wake":false},{"wired":true}]'))).toContain('tamamen kapalı');
  });
});

describe('the card of a computer that is offline', () => {
  let requests: { method: string; url: string }[];
  let answer: { status: number; body: unknown };
  const computer = (id: string, name: string, online: boolean, metadata = {}) =>
    ({ id, name, hostname: name, os: 'windows', online, metadata }) as unknown as Computer;

  beforeEach(() => {
    jest.useFakeTimers();
    localStorage.clear();
    requests = [];
    answer = { status: 200, body: { via: 'node-2' } };
    (useWebRTC as jest.Mock).mockReturnValue({ connections: new Map(), disconnect: jest.fn() });
    global.fetch = jest.fn(async (url: string, init: RequestInit) => {
      requests.push({ method: init.method ?? 'GET', url });
      const reply = init.method === 'POST' ? answer : { status: 200, body: {} };
      return { ok: reply.status < 400, status: reply.status, json: async () => reply.body };
    }) as unknown as typeof fetch;
    useAppStore.setState({
      auth: { ...useAppStore.getState().auth, authenticated: true },
      computers: [computer('node-1', 'Ofis', false, { wake_networks: WIRED }), computer('node-2', 'Ev', true)],
      notifications: [],
    });
  });
  afterEach(() => jest.useRealTimers());

  const wake = async () => {
    render(<ComputerGrid />);
    await act(async () => void fireEvent.click(screen.getByRole('button', { name: 'Uyandır' })));
  };

  it('has it woken by a computer next to it, then waits until it is online', async () => {
    await wake();
    expect(requests.filter((r) => r.method === 'POST')).toEqual([{ method: 'POST', url: '/api/control-plane/nodes/node-1/wake' }]);
    expect(screen.getByRole('status')).toHaveTextContent('Uyandırma sinyalini Ev gönderdi');
    expect(screen.getByRole('button', { name: 'Uyandırılıyor…' })).toBeDisabled();
    // The card's own click, which warns that it is offline, is not run.
    expect(useAppStore.getState().notifications).toEqual([]);

    act(() => useAppStore.setState({ computers: [computer('node-1', 'Ofis', true, { wake_networks: WIRED })] }));
    expect(screen.getByRole('button', { name: 'Bağlan' })).toBeEnabled();
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('gives up after a while, however often the list is read, and can try again', async () => {
    await wake();
    act(() => void jest.advanceTimersByTime(WAKE_WAIT_MS - 1000));
    act(() => useAppStore.setState({ computers: [computer('node-1', 'Ofis', false, { wake_networks: WIRED })] }));
    act(() => void jest.advanceTimersByTime(1000));
    expect(screen.getByRole('status')).toHaveTextContent('Açılmadı');
    expect(screen.getByRole('button', { name: 'Uyandır' })).toBeEnabled();
  });

  it('says why it could not', async () => {
    answer = { status: 409, body: { code: 'no_sender' } };
    await wake();
    expect(screen.getByRole('status')).toHaveTextContent('Aynı ağda açık başka bir bilgisayar yok');
  });

  it('has no button while its network is unknown', () => {
    useAppStore.setState({ computers: [computer('node-1', 'Ofis', false)] });
    render(<ComputerGrid />);
    expect(screen.queryByRole('button', { name: 'Uyandır' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Çevrimdışı' })).toBeDisabled();
  });
});
