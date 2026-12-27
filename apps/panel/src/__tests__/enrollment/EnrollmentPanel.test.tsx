import React from 'react';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { EnrollmentPanel } from '@/components/EnrollmentPanel';
import { InviteModal } from '@/components/InviteModal';
import { copyText } from '@/lib/enrollment';
import { useAppStore } from '@/store';
import { signedIn } from '../chat/rows';

const KEY = 'UZK-7K2QD-0M9XV-R4T8B-HJ3WC-5NPEA';

type Json = Record<string, unknown>;

// A small control plane: enough state for the panel to act on.
let keys: Json[];
let blocked: Json[];
let nodes: Json[];
let mode: string;
let available: boolean;
let old: boolean;
let companies: Json[];
let calls: { url: string; method: string; body: unknown }[];

function answer(body: unknown, status = 200) {
  return Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response);
}

function key(id: string, extra: Json = {}): Json {
  return {
    id, label: id, created_by: 'admin@test', created_at: '2026-12-22T08:00:00Z', expires_at: '2026-12-23T08:00:00Z',
    used_at: null, used_by: '', revoked_at: null, status: 'active', ...extra,
  };
}

beforeEach(() => {
  keys = [];
  blocked = [];
  nodes = [];
  mode = 'one_time';
  available = true;
  old = false;
  companies = [];
  calls = [];
  useAppStore.setState({ auth: signedIn(), companies: null, computers: [] });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input).replace('/api/control-plane', '');
    const method = init?.method ?? 'GET';
    calls.push({ url, method, body: init?.body ? JSON.parse(String(init.body)) : null });
    if (url === '/nodes') return answer({ nodes });
    if (url === '/companies') return answer({ companies });
    if (old) return answer('404 page not found', 404);
    if (url === '/enrollment-keys' && method === 'GET') return answer({ keys, mode, available });
    if (url === '/enrollment-keys') {
      if (!available) return answer({ error: 'x', code: 'storage_required' }, 409);
      const info = key('new');
      keys = [info, ...keys];
      return answer({ key: KEY, info }, 201);
    }
    if (url === '/blocked-nodes') return answer({ nodes: blocked });
    const [, kind, id] = url.split('/');
    if (method !== 'DELETE') return answer({}, 405);
    if (kind === 'enrollment-keys') {
      const k = keys.find((x) => x.id === id);
      if (k?.status !== 'active') return answer({ error: 'x', code: 'key_used' }, 409);
      k.status = 'revoked';
      return answer(k);
    }
    if (kind === 'nodes') {
      nodes = nodes.filter((n) => n.id !== decodeURIComponent(id));
      blocked = [{ id: 'b1', node_id: decodeURIComponent(id), hostname: 'dell', blocked_by: 'admin@test', blocked_at: '2026-12-22T09:00:00Z' }];
      return answer({ status: 'deleted' });
    }
    blocked = blocked.filter((b) => b.id !== id);
    return answer({ status: 'unblocked' });
  }) as unknown as typeof fetch;
});

describe('EnrollmentPanel', () => {
  it('lists waiting keys, keeps finished ones in the history, and revokes', async () => {
    keys = [key('ofis'), key('eski', { status: 'used', used_by: 'PC-1', used_at: '2026-12-22T08:30:00Z' })];
    render(<EnrollmentPanel />);
    expect(await screen.findByText('ofis')).toBeInTheDocument();
    expect(screen.getByText('Geçmiş (1)')).toBeInTheDocument();
    expect(screen.getByText(/PC-1 kullandı/)).toBeInTheDocument();
    // Only a waiting key can be revoked.
    expect(screen.queryByRole('button', { name: 'eski: İptal et' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'ofis: İptal et' }));
    expect(calls.some((c) => c.method === 'DELETE')).toBe(false); // asks first
    fireEvent.click(screen.getByRole('button', { name: 'Evet, iptal et' }));
    expect(await screen.findByText('Geçmiş (2)')).toBeInTheDocument();
    expect(calls).toContainEqual({ url: '/enrollment-keys/ofis', method: 'DELETE', body: null });
  });

  it('says why a revoke failed', async () => {
    keys = [key('ofis')];
    render(<EnrollmentPanel />);
    fireEvent.click(await screen.findByRole('button', { name: 'ofis: İptal et' }));
    keys[0].status = 'used'; // used in the meantime
    fireEvent.click(screen.getByRole('button', { name: 'Evet, iptal et' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('ofis: Anahtar bu arada kullanılmış');
  });

  it('deletes a computer, shows it as blocked and lets it back in', async () => {
    nodes = [{ id: 'PC/1', name: 'dell', hostname: 'dell', online: true }];
    useAppStore.setState({ computers: [{ id: 'PC/1', name: 'dell', hostname: 'dell', online: true } as never] });
    render(<EnrollmentPanel />);
    fireEvent.click(await screen.findByRole('button', { name: 'dell: Sil' }));
    fireEvent.click(screen.getByRole('button', { name: 'Evet, sil ve engelle' }));

    const section = (await screen.findByText('Engellenen bilgisayarlar (1)')).closest('section') as HTMLElement;
    expect(calls).toContainEqual({ url: '/nodes/PC%2F1', method: 'DELETE', body: null });
    expect(within(section).getByText('PC/1')).toBeInTheDocument();
    expect(await screen.findByText('Kayıtlı cihazlar (0)')).toBeInTheDocument();

    await waitFor(() => expect(within(section).getByRole('button')).toBeEnabled());
    fireEvent.click(within(section).getByRole('button', { name: 'PC/1: engeli kaldır' }));
    await waitFor(() => expect(screen.queryByText(/Engellenen bilgisayarlar/)).not.toBeInTheDocument());
  });

  it('says nothing of the shared key to a company admin', async () => {
    mode = 'key';
    useAppStore.setState({ auth: signedIn('company_admin') });
    render(<EnrollmentPanel />);
    expect(await screen.findByText('Bekleyen anahtar yok.')).toBeInTheDocument();
    expect(screen.queryByText(/Ortak anahtar/)).not.toBeInTheDocument();
  });

  it('explains the shared key, missing storage and an old control plane', async () => {
    mode = 'key';
    const first = render(<EnrollmentPanel />);
    expect(await screen.findByText(/Ortak anahtar da açık/)).toBeInTheDocument();
    first.unmount();

    available = false;
    const second = render(<EnrollmentPanel />);
    expect(await screen.findByText(/kalıcı depolama yok/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Yeni anahtar' })).toBeDisabled();
    second.unmount();

    old = true;
    render(<EnrollmentPanel />);
    expect(await screen.findByRole('alert')).toHaveTextContent('bu sürümde tek kullanımlık anahtarı desteklemiyor');
  });
});

describe('InviteModal', () => {
  const open = () => fireEvent(window, new CustomEvent('open-invite-modal'));

  it('creates a key for the chosen time and shows it once', async () => {
    render(
      <>
        <EnrollmentPanel />
        <InviteModal />
      </>
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Yeni anahtar' }).then(async (b) => {
      await waitFor(() => expect(b).toBeEnabled());
      return b;
    }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(/^\.\\kur\.cmd -ControlPlaneUrl http:\/\/localhost:8080 -Eposta \S+@\S+$/)).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText(/Hangi bilgisayar/), { target: { value: '  ofis ' } });
    fireEvent.change(within(dialog).getByLabelText('Geçerlilik süresi'), { target: { value: '3600' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Anahtar oluştur' }));

    expect(await within(dialog).findByText(KEY)).toBeInTheDocument();
    expect(calls).toContainEqual({ url: '/enrollment-keys', method: 'POST', body: { label: 'ofis', expires_in: 3600 } });
    expect(within(dialog).getByText(`.\\kur.cmd -ControlPlaneUrl http://localhost:8080 -KayitAnahtari ${KEY}`)).toBeInTheDocument();
    expect(within(dialog).getByText(new RegExp(`register --enrollment-key ${KEY} --save`))).toBeInTheDocument();
    expect(await screen.findByText('new')).toBeInTheDocument(); // the list behind reloaded

    fireEvent.click(within(dialog).getByRole('button', { name: 'Anahtarı aldım, kapat' }));
    open();
    expect(screen.queryByText(KEY)).not.toBeInTheDocument();
  });

  it('asks which company the computer joins, where there are several', async () => {
    companies = [
      { id: 'main', name: 'Ana firma', accounts: 1, computers: 0 },
      { id: 'c_1', name: 'Kuzey Ltd', accounts: 0, computers: 0 },
    ];
    render(<InviteModal />);
    open();
    fireEvent.change(await screen.findByLabelText('Hangi firmanın?'), { target: { value: 'c_1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar oluştur' }));
    expect(await screen.findByText('Kayıt anahtarı (Kuzey Ltd)')).toBeInTheDocument();
    expect(calls).toContainEqual({ url: '/enrollment-keys', method: 'POST', body: { label: '', expires_in: 86400, company: 'c_1' } });
  });

  it('shows why no key could be made', async () => {
    available = false;
    render(<InviteModal />);
    open();
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar oluştur' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('kalıcı depolama açık olmalı');
  });
});

describe('copyText', () => {
  it('works without navigator.clipboard, as on http://<server>:3001', async () => {
    expect(navigator.clipboard).toBeUndefined();
    let copied = '';
    document.execCommand = jest.fn(() => {
      copied = (document.activeElement as HTMLTextAreaElement).value;
      return true;
    }) as unknown as typeof document.execCommand;
    expect(await copyText(KEY)).toBe(true);
    expect(copied).toBe(KEY);
    expect(document.querySelector('textarea')).toBeNull();
  });
});
