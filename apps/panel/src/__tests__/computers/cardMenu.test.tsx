import { act, fireEvent, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ComputerGrid } from '@/components/ComputerGrid';
import { EnrollmentPanel } from '@/components/EnrollmentPanel';
import { FileTransferPanel } from '@/components/FileTransferPanel';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import { signedIn } from '../chat/rows';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));
jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const computer = (id: string, online = true) =>
  ({ id, name: id, hostname: id, os: 'linux', online, metadata: {} }) as unknown as Computer;

let connect: jest.Mock;
let disconnect: jest.Mock;
let fetchMock: jest.Mock;

const webrtc = (connections: [string, string, string?][] = []) => {
  connect = jest.fn(async () => {});
  disconnect = jest.fn();
  (useWebRTC as jest.Mock).mockReturnValue({
    connect,
    disconnect,
    connections: new Map(connections.map(([id, status, error]) => [id, { computerId: id, status, error }])),
    listRemoteDirectory: jest.fn(async () => ({ path: '', entries: [] })),
  });
};

const flush = () =>
  act(async () => {
    for (let i = 0; i < 20; i++) await Promise.resolve();
  });

const openMenu = (name: string) => fireEvent.click(screen.getByRole('button', { name: `${name}: seçenekler` }));

beforeEach(() => {
  useAppStore.setState({ auth: signedIn(), companies: null, computers: [computer('pc')], activeView: 'computers', transferTargetId: '', selectedComputerId: null });
  fetchMock = jest.fn(async (_url: string, init?: RequestInit) => ({
    ok: true,
    status: 200,
    json: async () => (init?.method === 'DELETE' ? { status: 'deleted' } : { nodes: [] }),
  }));
  global.fetch = fetchMock as unknown as typeof fetch;
});

afterEach(() => jest.restoreAllMocks());

const deletes = () => fetchMock.mock.calls.filter(([, init]) => init?.method === 'DELETE').map(([url]) => url);

describe('computer card menu', () => {
  it('lists only what works', () => {
    webrtc();
    render(<ComputerGrid />);
    openMenu('pc');
    expect(screen.getByText('Dosya aktarımı')).toBeInTheDocument();
    expect(screen.getByText('Kaldır')).toBeInTheDocument();
    expect(screen.queryByText(/Ekran Görüntüsü/)).not.toBeInTheDocument();
  });

  it('offers no file transfer for a computer that is off', () => {
    useAppStore.setState({ computers: [computer('pc', false)] });
    webrtc();
    render(<ComputerGrid />);
    openMenu('pc');
    expect(screen.queryByText('Dosya aktarımı')).not.toBeInTheDocument();
    expect(screen.getByText('Kaldır')).toBeInTheDocument();
  });

  it('connects for file transfer without opening the remote screen', async () => {
    webrtc();
    render(<ComputerGrid />);
    openMenu('pc');
    fireEvent.click(screen.getByText('Dosya aktarımı'));
    await flush();
    expect(connect).toHaveBeenCalledWith('pc', expect.any(String), 'token');
    expect(useAppStore.getState()).toMatchObject({ activeView: 'transfers', transferTargetId: 'pc', selectedComputerId: null });
  });

  it('uses the session that is already there', async () => {
    webrtc([['pc', 'connected']]);
    render(<ComputerGrid />);
    openMenu('pc');
    fireEvent.click(screen.getByText('Dosya aktarımı'));
    await flush();
    expect(connect).not.toHaveBeenCalled();
    expect(useAppStore.getState().activeView).toBe('transfers');
  });

  it('removes a computer only after the question is answered yes', async () => {
    webrtc([['pc', 'connected']]);
    const ask = jest.spyOn(window, 'confirm').mockReturnValue(false);
    render(<ComputerGrid />);

    openMenu('pc');
    fireEvent.click(screen.getByText('Kaldır'));
    await flush();
    expect(ask).toHaveBeenCalledWith(expect.stringContaining('Engeli kaldır'));
    expect(deletes()).toEqual([]);

    ask.mockReturnValue(true);
    openMenu('pc');
    fireEvent.click(screen.getByText('Kaldır'));
    await flush();
    expect(deletes()).toEqual(['/api/control-plane/nodes/pc']);
    expect(disconnect).toHaveBeenCalledWith('pc');
    expect(useAppStore.getState().computers).toEqual([]);
  });
});

describe('an account that only uses computers', () => {
  beforeEach(() => useAppStore.setState({ auth: signedIn('member') }));

  it('is not offered what the control plane would refuse', () => {
    useAppStore.setState({ computers: [computer('pc'), computer('kapali', false)] });
    webrtc();
    render(<ComputerGrid />);
    expect(screen.queryByText(/Ekle/)).not.toBeInTheDocument();
    openMenu('pc');
    expect(screen.getByText('Dosya aktarımı')).toBeInTheDocument();
    expect(screen.queryByText('Kaldır')).not.toBeInTheDocument();
    // Nothing would be in it.
    expect(screen.queryByRole('button', { name: 'kapali: seçenekler' })).not.toBeInTheDocument();
  });

  it('learns why it sees no computer', () => {
    useAppStore.setState({ computers: [] });
    webrtc();
    render(<ComputerGrid />);
    expect(screen.getByText('Size henüz bilgisayar verilmedi')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });
});

describe('several companies', () => {
  const companies = [
    { id: 'main', name: 'Ana firma', accounts: 1, computers: 1 },
    { id: 'c_1', name: 'Kuzey Ltd', accounts: 0, computers: 1 },
  ];

  it('tells whose a computer is, shows those of one, and moves one', async () => {
    let nodes = [
      { id: 'pc', name: 'pc', online: true, company: 'main' },
      { id: 'kuzey-pc', name: 'kuzey-pc', online: true, company: 'c_1' },
    ];
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (init?.method === 'PUT') nodes = nodes.map((n) => ({ ...n, company: JSON.parse(String(init.body)).company }));
      return { ok: true, status: 200, json: async () => (url.endsWith('/companies') ? { companies } : { nodes }) };
    });
    useAppStore.setState({ computers: nodes.map((n) => ({ ...computer(n.id), company: n.company })) });
    webrtc();
    render(<ComputerGrid />);
    await flush();
    expect(screen.getByTitle('Ana firma')).toBeInTheDocument();
    expect(screen.getByTitle('Kuzey Ltd')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Firma'), { target: { value: 'main' } });
    expect(screen.queryByRole('button', { name: 'kuzey-pc: seçenekler' })).not.toBeInTheDocument();

    openMenu('pc');
    fireEvent.click(screen.getByText('Firmaya taşı'));
    const dialog = screen.getByRole('dialog', { name: 'pc: firmaya taşı' });
    expect(within(dialog).getAllByRole('option').map((o) => o.textContent)).toEqual(['Kuzey Ltd']);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Taşı' }));
    await flush();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/control-plane/nodes/pc/company',
      expect.objectContaining({ method: 'PUT', body: '{"company":"c_1"}' }),
    );
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByText('Bu firmada bilgisayar yok.')).toBeInTheDocument();
  });

  it('tells who is signed in on a computer, and finds it by them', () => {
    useAppStore.setState({
      computers: [
        { ...computer('ofis'), signedIn: { email: 'ayse@firma.com', name: 'Ayşe Kaya' } },
        { ...computer('ev'), signedIn: { email: 'veli@firma.com', name: '' } },
        computer('depo'),
      ],
    });
    render(<ComputerGrid />);
    const card = (name: string) => screen.getByRole('heading', { name }).closest('.computer-card');
    expect(card('ofis')).toHaveTextContent('Açık hesap: Ayşe Kaya · ayse@firma.com');
    expect(card('ev')).toHaveTextContent('Açık hesap: veli@firma.com');
    expect(card('depo')).not.toHaveTextContent('Açık hesap');
    fireEvent.change(screen.getByPlaceholderText('Ara...'), { target: { value: 'ayşe' } });
    expect(screen.getAllByRole('heading', { level: 3 }).map((h) => h.textContent)).toEqual(['ofis']);
  });

  it('shows no company where there is only one', async () => {
    fetchMock.mockImplementation(async () => ({ ok: true, status: 200, json: async () => ({ companies: companies.slice(0, 1) }) }));
    useAppStore.setState({ computers: [{ ...computer('pc'), company: 'main' }] });
    webrtc();
    render(<ComputerGrid />);
    await flush();
    expect(screen.queryByText('Ana firma')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Firma')).not.toBeInTheDocument();
    openMenu('pc');
    expect(screen.queryByText('Firmaya taşı')).not.toBeInTheDocument();
  });
});

describe('a phone in the mesh', () => {
  it('is not among the computers one can connect to', () => {
    const phone = { ...computer('iPhone'), os: 'telefon' };
    useAppStore.setState({ computers: [computer('pc'), phone] });
    webrtc();
    render(<ComputerGrid />);
    expect(screen.getByText('1 çevrimiçi / 1 toplam')).toBeInTheDocument();
    expect(screen.queryByText('iPhone')).not.toBeInTheDocument();
  });

  it('can still be removed on the enrollment page', async () => {
    const node = { id: 'iPhone', name: 'iPhone', hostname: 'iPhone', os: 'telefon', online: true };
    fetchMock.mockImplementation(async (url: string) => ({
      ok: true,
      status: 200,
      json: async () => (url.endsWith('/enrollment-keys') ? { keys: [], mode: 'one_time', available: true } : { nodes: url.endsWith('/nodes') ? [node] : [] }),
    }));
    useAppStore.setState({ computers: [{ ...computer('iPhone'), os: 'telefon' }] });
    render(<EnrollmentPanel />);
    await flush();
    const row = screen.getByText('iPhone').closest('li')!;
    expect(row).toHaveTextContent('telefon');
    expect(row).not.toHaveTextContent('çevrimiçi');
    expect(within(row).getByRole('button', { name: /Sil/ })).toBeInTheDocument();
  });
});

describe('file transfer page', () => {
  it('works on the computer that was asked for, among several', async () => {
    useAppStore.setState({ computers: [computer('pc'), computer('laptop')], transferTargetId: 'laptop' });
    webrtc([['pc', 'connected'], ['laptop', 'connected']]);
    render(<FileTransferPanel />);
    await flush();
    expect(screen.getByRole('combobox')).toHaveValue('laptop');

    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'pc' } });
    await flush();
    expect(useAppStore.getState().transferTargetId).toBe('pc');
  });

  it('says that the computer asked for is still connecting, or why it failed', () => {
    useAppStore.setState({ transferTargetId: 'pc' });
    webrtc([['pc', 'connecting']]);
    const view = render(<FileTransferPanel />);
    expect(screen.getByRole('status')).toHaveTextContent('pc: bağlanılıyor...');

    webrtc([['pc', 'failed', 'Ajan yanıt vermedi']]);
    view.rerender(<FileTransferPanel />);
    expect(screen.getByRole('status')).toHaveTextContent('pc: Ajan yanıt vermedi');
  });
});
