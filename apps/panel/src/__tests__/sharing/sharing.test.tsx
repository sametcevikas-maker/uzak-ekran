import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ComputerGrid } from '@/components/ComputerGrid';
import { ConnectById } from '@/components/sharing/ConnectById';
import { IncomingRequest } from '@/components/sharing/IncomingRequest';
import { SharingPage } from '@/components/sharing/SharingPage';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useSharingUpdates } from '@/hooks/useSharing';
import { CONNECT_BY_ID, formatNumber, SHARING_CHANGED, type IncomingRequest as Request, type Permission, type Sharing } from '@/lib/sharing';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';
import { answer, signedIn } from '../chat/rows';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));

const ayse = { kind: 'account' as const, name: 'Ayşe', email: 'ayse@b.c' };
const none: Sharing = { available: true, number: '123456789', can_give: true, incoming: [], sent: [], given: [], received: [] };
const permission = (more: Partial<Permission> = {}): Permission => ({
  id: 'g1',
  to: ayse,
  owner: 'Ali',
  all: false,
  computers: [{ id: 'pc-1', name: 'pc-1' }],
  created_at: '2026-12-27T20:00:00Z',
  may_end: true,
  ...more,
});
const request = (more: Partial<Request> = {}): Request => ({
  id: 'r1',
  from: ayse,
  to: { kind: 'computer', name: 'pc-1', owner: 'Ali' },
  computer: 'pc-1',
  created_at: '2026-12-27T20:00:00Z',
  ...more,
});
const node = (id: string, more: object = {}) => ({ id, name: id, hostname: id, os: 'windows', online: true, company: 'main', number: '987654321', ...more });

// What the control plane has, and what it was asked to do.
let sharing: Sharing;
let nodes: object[];
let calls: { method: string; path: string; body: unknown }[];
let reply: Record<string, () => Promise<Response>>;
const connect = jest.fn(async () => {});

beforeEach(() => {
  sharing = none;
  nodes = [node('pc-1'), node('pc-2')];
  calls = [];
  reply = {};
  connect.mockClear();
  (useWebRTC as jest.Mock).mockReturnValue({ connect, disconnect: jest.fn(), connections: new Map() });
  useAppStore.setState({ auth: signedIn('company_admin'), sharing: null, companies: null, activeView: 'computers', selectedComputerId: null, meetingId: null, notifications: [] });
  useAppStore.getState().setComputers(nodes as Computer[]);
  global.fetch = jest.fn((url: string, init?: RequestInit) => {
    const path = url.replace('/api/control-plane', '');
    if (init?.method) calls.push({ method: init.method, path, body: init.body && JSON.parse(init.body as string) });
    if (reply[path]) return reply[path]();
    if (path === '/sharing') return answer(sharing);
    if (path === '/nodes') return answer({ nodes });
    return answer({ ok: true });
  }) as unknown as typeof fetch;
});

function Page() {
  useSharingUpdates();
  return (
    <>
      <SharingPage />
      <ConnectById />
      <IncomingRequest />
    </>
  );
}
const show = async (page = <Page />) => act(async () => void render(page));
const changed = async (now: Partial<Sharing>) => {
  sharing = { ...sharing, ...now };
  await act(async () => void window.dispatchEvent(new Event(SHARING_CHANGED)));
};
const click = async (name: string | RegExp, within_ = screen as Pick<typeof screen, 'getByRole'>) =>
  act(async () => void fireEvent.click(within_.getByRole('button', { name })));

it('groups the digits of an ID while it is typed', () => {
  expect(['1', '1234', '123-456 789', '1234567890', 'x'].map(formatNumber)).toEqual(['1', '123 4', '123 456 789', '123 456 789', '']);
});

describe('connect by ID', () => {
  const ask = async () => {
    await show();
    await act(async () => void window.dispatchEvent(new Event(CONNECT_BY_ID)));
    const dialog = within(screen.getByRole('dialog'));
    fireEvent.change(dialog.getByLabelText(/Karşı tarafın ID/), { target: { value: '555666777' } });
    await click('İzin iste', dialog);
  };

  it('waits for the permission, then opens the computer', async () => {
    reply['/sharing/requests'] = () => {
      sharing = { ...none, sent: [{ id: 'r9', number: '555666777', refused: false, created_at: '' }] };
      return answer({ allowed: false, id: 'r9' }, 202);
    };
    await ask();
    expect(calls).toEqual([{ method: 'POST', path: '/sharing/requests', body: { number: '555 666 777' } }]);
    expect(screen.getByText('İzin bekleniyor', { selector: '.font-medium' })).toBeInTheDocument();
    expect(connect).not.toHaveBeenCalled();

    nodes = [...nodes, node('far', { company: '', number: undefined, shared: { owner: 'Ayşe' } })];
    await changed({ sent: [], received: [permission({ id: 'g9', owner: 'Ayşe', computers: [{ id: 'far', name: 'far' }] })] });
    await waitFor(() => expect(connect).toHaveBeenCalledWith('far', expect.any(String), expect.any(String)));
    expect(useAppStore.getState().selectedComputerId).toBe('far');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(useAppStore.getState().notifications[0].title).toBe('Bağlanma izni verildi');
  });

  it('says that it was refused', async () => {
    reply['/sharing/requests'] = () => {
      sharing = { ...none, sent: [{ id: 'r9', number: '555666777', refused: false, created_at: '' }] };
      return answer({ allowed: false, id: 'r9' }, 202);
    };
    await ask();
    await changed({ sent: [{ id: 'r9', number: '555666777', refused: true, created_at: '' }] });
    expect(screen.getByRole('alert')).toHaveTextContent('reddedildi');
    expect(connect).not.toHaveBeenCalled();
  });

  it('connects at once where there is permission, and says so when the computer is off', async () => {
    reply['/sharing/requests'] = () => answer({ allowed: true, computers: ['pc-2'] });
    nodes = [node('pc-1'), node('pc-2', { online: false })];
    useAppStore.getState().setComputers(nodes as Computer[]);
    await ask();
    expect(screen.getByRole('alert')).toHaveTextContent('pc-2 şu anda çevrimdışı');
    expect(connect).not.toHaveBeenCalled();
  });

  it('explains an ID that does not exist', async () => {
    reply['/sharing/requests'] = () => answer({ code: 'unknown_id' }, 404);
    await ask();
    expect(screen.getByRole('alert')).toHaveTextContent('Rakamları kontrol edin');
  });
});

describe('an incoming request', () => {
  it('appears over the page and is allowed for an hour', async () => {
    await show(<IncomingRequest />);
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    act(() => useAppStore.setState({ sharing: { ...none, incoming: [request({ from: { ...ayse, unverified: true } })] } }));
    const box = screen.getByRole('alertdialog');
    expect(box).toHaveTextContent('ayse@b.c · e-postası doğrulanmadı');
    expect(box).toHaveTextContent('pc-1 bilgisayarına bağlanmak istiyor');
    await click('1 saat');
    expect(calls).toEqual([{ method: 'POST', path: '/sharing/requests/r1/accept', body: { all: false, computers: ['pc-1'], hours: 1 } }]);
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument(); // the list was read again
  });

  it('to the account needs a choice of computers first', async () => {
    useAppStore.setState({ sharing: { ...none, incoming: [request({ to: { kind: 'account', name: 'Ali' }, computer: undefined })] } });
    await show(<IncomingRequest />);
    expect(screen.getByRole('button', { name: 'Süresiz' })).toBeDisabled();
    fireEvent.click(screen.getByLabelText('pc-2'));
    await click('Süresiz');
    expect(calls[0].body).toEqual({ all: false, computers: ['pc-2'], hours: 0 });
  });

  it('can be refused, or left for later', async () => {
    useAppStore.setState({ sharing: { ...none, incoming: [request(), request({ id: 'r2' })] } });
    await show(<IncomingRequest />);
    await click('Sonra');
    expect(calls).toHaveLength(0);
    await click('Reddet');
    expect(calls[0].path).toBe('/sharing/requests/r2/refuse');
  });
});

describe('the sharing page', () => {
  it('shows who may connect, and takes it back', async () => {
    sharing = { ...none, given: [permission()], received: [permission({ id: 'g2', owner: 'Örnek A.Ş.', computers: [], all: true })] };
    await show();
    expect(screen.getByText('123 456 789')).toBeInTheDocument();
    expect(screen.getByText('pc-1 · süresiz')).toBeInTheDocument();
    await click('Ayşe: İzni kaldır');
    await click('Evet, kaldır');
    expect(calls).toEqual([{ method: 'DELETE', path: '/sharing/grants/g1', body: undefined }]);
  });

  it('shows whose ID it is before anything is allowed', async () => {
    reply['/sharing/lookup'] = () => answer({ party: { kind: 'account', name: 'Can', email: 'ca***@x.com' } });
    await show();
    fireEvent.change(screen.getByLabelText(/Karşı tarafın ID/), { target: { value: '111222333' } });
    await click('Kim olduğunu göster');
    expect(screen.getByText('ca***@x.com')).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('pc-1'));
    await click('1 gün');
    expect(calls[1]).toEqual({ method: 'POST', path: '/sharing/grants', body: { number: '111 222 333', all: false, computers: ['pc-1'], hours: 24 } });
    expect(screen.getByText('Can artık bağlanabilir.')).toBeInTheDocument();
  });

  it('gives a member nothing to allow', async () => {
    sharing = { ...none, can_give: false };
    await show();
    expect(screen.queryByText('ID ile izin ver')).not.toBeInTheDocument();
    expect(screen.getByText(/izni yöneticiniz verir/)).toBeInTheDocument();
  });
});

describe('the computer list', () => {
  it('offers only connecting for a computer of somebody else', async () => {
    useAppStore.setState({ sharing: none });
    useAppStore.getState().setComputers([{ ...node('mine'), metadata: {} }, { ...node('far', { company: '', number: undefined, shared: { owner: 'Ayşe' } }), metadata: {} }] as unknown as Computer[]);
    await show(<ComputerGrid />);
    expect(screen.getByRole('button', { name: "mine: ID'yi kopyala" })).toHaveTextContent('987 654 321');
    expect(screen.getByText(/Ayşe · süresiz/)).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'Bağlan' })).toHaveLength(2);
    expect(screen.getAllByRole('button', { name: 'Özel bağlan' })).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'far: seçenekler' }));
    expect(screen.getByText('Dosya aktarımı')).toBeInTheDocument();
    expect(screen.queryByText('Kaldır')).not.toBeInTheDocument();
  });

  it('has no IDs on an older control plane', async () => {
    useAppStore.getState().setComputers([{ ...node('mine', { number: undefined }), metadata: {} }] as unknown as Computer[]);
    await show(<ComputerGrid />);
    expect(screen.queryByRole('button', { name: 'ID ile bağlan' })).not.toBeInTheDocument();
  });
});
