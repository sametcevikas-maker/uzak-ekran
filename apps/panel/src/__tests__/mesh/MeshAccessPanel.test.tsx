import React from 'react';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { MeshAccessPanel } from '@/components/MeshAccessPanel';
import { Sidebar } from '@/components/Sidebar';
import { shownView, useAppStore } from '@/store';
import { signedIn } from '../chat/rows';
import { describeRule, pendingMeshNodes, toMeshNode } from '@/lib/meshAccess';

type ApiNode = Record<string, unknown>;

function node(id: string, extra: ApiNode = {}): ApiNode {
  return {
    node_id: id,
    name: id,
    hostname: `${id}-host`,
    os: 'windows',
    addresses: ['100.64.0.1/32', 'fd7a:7a6b:6d73::6440:1/128'],
    online: true,
    last_seen: '2026-12-12T20:00:00Z',
    approved: false,
    ...extra,
  };
}

let nodes: ApiNode[];
let requireApproval: boolean;
let rules: unknown[];
let calls: { url: string; method: string }[];

function jsonResponse(body: unknown, status = 200) {
  return Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response);
}

beforeEach(() => {
  nodes = [];
  requireApproval = true;
  rules = [{ action: 'accept', src: ['*'], dst: ['*'], ports: ['*'], protocol: '*' }];
  calls = [];
  useAppStore.setState({
    auth: signedIn(),
    meshAccess: null,
    meshAccessError: null,
  });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = init?.method ?? 'GET';
    calls.push({ url, method });
    if (url.endsWith('/mesh/nodes')) return jsonResponse({ nodes, require_approval: requireApproval });
    if (url.endsWith('/policy')) return jsonResponse({ rules });
    const m = url.match(/\/mesh\/nodes\/([^/]+)\/(approve|revoke)$/);
    if (m && method === 'POST') {
      const n = nodes.find((x) => x.node_id === decodeURIComponent(m[1]));
      if (!n) return jsonResponse({ error: 'not found', code: 'not_in_mesh' }, 404);
      n.approved = m[2] === 'approve';
      n.approved_by = n.approved ? 'admin@test' : '';
      n.approved_at = n.approved ? '2026-12-12T21:00:00Z' : null;
      return jsonResponse(n);
    }
    return jsonResponse({ error: 'unexpected' }, 500);
  }) as typeof fetch;
});

describe('MeshAccessPanel', () => {
  it('lists pending nodes and approves one', async () => {
    nodes = [node('yeni-pc'), node('eski-pc', { approved: true, approved_by: 'admin@test', approved_at: '2026-12-01T10:00:00Z' })];
    render(<MeshAccessPanel />);

    const pendingSection = (await screen.findByText('Onay bekleyenler (1)')).closest('section')!;
    expect(within(pendingSection).getByText('yeni-pc')).toBeInTheDocument();
    expect(screen.getByText('Onaylı bilgisayarlar (1)')).toBeInTheDocument();

    fireEvent.click(within(pendingSection).getByRole('button', { name: 'Onayla' }));
    await waitFor(() => expect(screen.getByText('Onaylı bilgisayarlar (2)')).toBeInTheDocument());
    expect(screen.getByText('Onay bekleyenler (0)')).toBeInTheDocument();
    expect(calls).toContainEqual({ url: '/api/control-plane/mesh/nodes/yeni-pc/approve', method: 'POST' });
  });

  it('asks before revoking an approval', async () => {
    nodes = [node('pc-1', { approved: true, approved_by: 'admin@test' })];
    render(<MeshAccessPanel />);

    fireEvent.click(await screen.findByRole('button', { name: 'pc-1 onayını kaldır' }));
    expect(calls.some((c) => c.method === 'POST')).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: 'Vazgeç' }));
    fireEvent.click(screen.getByRole('button', { name: 'pc-1 onayını kaldır' }));
    fireEvent.click(screen.getByRole('button', { name: 'Evet, kaldır' }));

    await waitFor(() => expect(screen.getByText('Onay bekleyenler (1)')).toBeInTheDocument());
    expect(calls).toContainEqual({ url: '/api/control-plane/mesh/nodes/pc-1/revoke', method: 'POST' });
  });

  it('warns about a node that enrolled again with another key', async () => {
    nodes = [node('pc-1', { identity_changed: true })];
    render(<MeshAccessPanel />);
    expect(await screen.findByText(/başka bir anahtarla yeniden kaydoldu/)).toBeInTheDocument();
  });

  it('shows an empty ACL as "nothing allowed" and auto approval as a warning', async () => {
    rules = [];
    requireApproval = false;
    nodes = [node('pc-1', { approved: true, approved_by: 'auto' })];
    render(<MeshAccessPanel />);

    expect(await screen.findByText('Kural yok: hiçbir bilgisayar diğerine erişemez.')).toBeInTheDocument();
    expect(await screen.findByText(/Otomatik onay açık/)).toBeInTheDocument();
    expect(screen.getByText(/otomatik,/)).toBeInTheDocument();
  });

  it('shows an error when the control plane cannot be reached', async () => {
    global.fetch = jest.fn(() => Promise.reject(new Error('down'))) as typeof fetch;
    render(<MeshAccessPanel />);
    expect(await screen.findByText(/Mesh durumu alınamadı: Sunucuya ulaşılamadı/)).toBeInTheDocument();
  });
});

describe('Sidebar mesh badge', () => {
  it('shows how many nodes wait for approval', () => {
    useAppStore.setState({
      sidebarOpen: true,
      meshAccess: { requireApproval: true, nodes: [toMeshNode(node('a') as never), toMeshNode(node('b') as never)] },
    });
    render(<Sidebar />);
    expect(screen.getByText('Mesh Ağı')).toBeInTheDocument();
    expect(screen.getByTitle('2 bilgisayar onay bekliyor')).toHaveTextContent('2');
  });
});

describe('Sidebar pages', () => {
  const managing = ['Mesh Ağı', 'Cihaz Kaydı'];

  it.each([
    ['admin', managing, []],
    ['company_admin', managing, []],
    ['member', ['Bilgisayarlar', 'Ayarlar'], managing],
    ['meeting', ['Sohbet', 'Toplantılar', 'Kayıtlar'], ['Bilgisayarlar', 'Ayarlar', ...managing]],
  ])('of a %s account', (role, shown, hidden) => {
    useAppStore.setState({ auth: signedIn(role), sidebarOpen: true, activeView: 'mesh' });
    render(<Sidebar />);
    for (const label of shown) expect(screen.getByText(label)).toBeInTheDocument();
    for (const label of hidden) expect(screen.queryByText(label)).not.toBeInTheDocument();
    expect(shownView(useAppStore.getState())).toBe({ member: 'computers', meeting: 'meetings' }[role] ?? 'mesh');
  });
});

describe('meshAccess helpers', () => {
  it('counts no pending nodes when approval is off', () => {
    const access = { requireApproval: false, nodes: [toMeshNode(node('a') as never)] };
    expect(pendingMeshNodes(access)).toHaveLength(0);
    expect(pendingMeshNodes({ ...access, requireApproval: true })).toHaveLength(1);
  });

  it('describes rules in Turkish', () => {
    expect(describeRule({ action: 'accept', src: ['*'], dst: ['*'], ports: ['*'], protocol: '*' })).toBe(
      'İzin: tüm onaylı bilgisayarlar → tüm onaylı bilgisayarlar (tüm portlar)'
    );
    expect(describeRule({ action: 'deny', src: ['tag:ops'], dst: ['node:srv'], ports: ['22'], protocol: 'tcp' })).toBe(
      'Engel: "ops" etiketliler → srv bilgisayarı (TCP port 22)'
    );
  });
});
