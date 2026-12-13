import { act, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { MeshView } from '@/components/MeshView';
import { getValidAccessToken } from '@/lib/auth';

jest.mock('@/lib/auth', () => ({ getValidAccessToken: jest.fn() }));

const tokenMock = getValidAccessToken as jest.Mock;

function answer(status: number, body: unknown) {
  return Promise.resolve({ ok: status >= 200 && status < 300, status, json: () => Promise.resolve(body) } as Response);
}

const fetchMock = jest.fn();

beforeEach(() => {
  jest.useFakeTimers();
  tokenMock.mockResolvedValue('user-token');
  fetchMock.mockReset();
  global.fetch = fetchMock as unknown as typeof fetch;
});

afterEach(() => {
  jest.useRealTimers();
});

const flush = async () => {
  await act(async () => {
    await Promise.resolve();
    await Promise.resolve();
    await Promise.resolve();
  });
};

describe('MeshView', () => {
  it('shows each pair with its path and polls again', async () => {
    const now = new Date().toISOString();
    fetchMock.mockImplementation(() =>
      answer(200, {
        nodes: [
          {
            node_id: 'n1', name: 'ofis-pc', addresses: ['100.64.0.1'], online: true, reported_at: now, stale: false,
            derp: [{ url: 'wss://derp.example.com/derp', home: true, connected: true }],
            peers: [
              { node_id: 'n2', name: 'ev-pc', path: 'direct', addr: '203.0.113.7:41641', latency_ms: 12.4, last_handshake: now },
              { node_id: 'n3', name: 'sunucu', path: 'derp', derp: 'wss://derp.example.com/derp' },
            ],
          },
          { node_id: 'n2', name: 'ev-pc', addresses: ['100.64.0.2'], online: true, reported_at: now, stale: false, derp: [], peers: [] },
          { node_id: 'n3', name: 'sunucu', addresses: ['100.64.0.3'], online: true, reported_at: now, stale: false, derp: [], peers: [] },
        ],
      })
    );
    render(<MeshView />);
    await flush();

    expect(fetchMock).toHaveBeenCalledWith(
      '/api/control-plane/mesh/paths',
      expect.objectContaining({ headers: { Authorization: 'Bearer user-token' } })
    );
    expect(screen.getAllByText('Doğrudan').length).toBeGreaterThan(0);
    expect(screen.getAllByText('DERP').length).toBeGreaterThan(0);
    expect(screen.getByText('12 ms')).toBeInTheDocument();
    expect(screen.getByText(/doğrudan 203\.0\.113\.7:41641/)).toBeInTheDocument();
    expect(screen.getByText(/DERP \(derp\.example\.com\)/)).toBeInTheDocument();
    expect(screen.getByText('derp.example.com bağlı')).toBeInTheDocument();

    await act(async () => {
      jest.advanceTimersByTime(5_000);
    });
    await flush();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('explains an older control plane', async () => {
    fetchMock.mockImplementation(() => answer(404, {}));
    render(<MeshView />);
    await flush();
    expect(screen.getByText(/bu sürümde mesh yol bilgisi vermiyor/)).toBeInTheDocument();
  });

  it('says when the mesh is off and when nobody reported yet', async () => {
    fetchMock.mockImplementationOnce(() => answer(200, { disabled: 'set an enrollment key', nodes: [] }));
    const { unmount } = render(<MeshView />);
    await flush();
    expect(screen.getByText(/kapalı: set an enrollment key/)).toBeInTheDocument();
    unmount();

    fetchMock.mockImplementationOnce(() =>
      answer(200, { nodes: [{ node_id: 'n1', name: 'pc1', online: true, stale: false, derp: [], peers: [] }] })
    );
    render(<MeshView />);
    await flush();
    expect(screen.getByText(/henüz yol bilgisi göndermedi/)).toBeInTheDocument();
  });

  it('does not ask without a session', async () => {
    tokenMock.mockResolvedValue(null);
    render(<MeshView />);
    await flush();
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
