import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ComputerGrid } from '@/components/ComputerGrid';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import { agentUpdate } from '@/lib/agentUpdate';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));
jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const NOW = Date.parse('2026-12-26T02:00:00Z');
const pc = (metadata: Record<string, string>, online = true) => ({ online, os: 'windows', metadata });
const ready = { agent_version: '1.0.9', agent_updatable: 'true' };
const attempt = (state: string, message = '', time = '2026-12-26T01:59:00Z') => ({
  ...ready,
  agent_update_state: state,
  agent_update_target: '1.0.12',
  agent_update_message: message,
  agent_update_time: time,
});

describe('agentUpdate', () => {
  it('offers a newer release to an online computer that can take it', () => {
    expect(agentUpdate(pc(ready), '1.0.12', NOW)).toEqual({ version: '1.0.9', offer: '1.0.12', note: null });
    expect(agentUpdate(pc(ready), '1.0.9', NOW).offer).toBe('');
    expect(agentUpdate(pc(ready), '1.0.10', NOW).offer).toBe('1.0.10');
    expect(agentUpdate(pc(ready), '', NOW).offer).toBe('');
    expect(agentUpdate(pc(ready, false), '1.0.12', NOW).offer).toBe('');
  });

  it('says why a computer cannot be updated', () => {
    const blocked = { agent_version: '1.0.9', agent_update_reason: 'not_elevated' };
    const update = agentUpdate(pc(blocked), '1.0.12', NOW);
    expect(update.offer).toBe('');
    expect(update.note?.text).toContain('yönetici olarak çalışmıyor');
    // Nothing to say while there is nothing newer.
    expect(agentUpdate(pc(blocked), '1.0.9', NOW).note).toBeNull();
    // An agent from before updates reports no version at all.
    expect(agentUpdate(pc({}), '1.0.12', NOW).note?.text).toContain('elle kurulum');
    expect(agentUpdate(pc({}), '', NOW).note).toBeNull();
    expect(agentUpdate(pc({}, false), '1.0.12', NOW).note).toBeNull();
  });

  it('shows a running update, then what became of it', () => {
    for (const state of ['sent', 'started']) {
      const update = agentUpdate(pc(attempt(state)), '1.0.12', NOW);
      expect(update).toMatchObject({ offer: '', note: { tone: 'busy' } });
    }
    // One that never reported back can be tried again.
    const stale = agentUpdate(pc(attempt('sent', '', '2026-12-26T01:00:00Z')), '1.0.12', NOW);
    expect(stale).toMatchObject({ offer: '1.0.12', note: { tone: 'error' } });

    const back = agentUpdate(pc(attempt('rolled_back', 'Sunucuya bağlanamadı')), '1.0.12', NOW);
    expect(back.offer).toBe('1.0.12');
    expect(back.note?.text).toBe('1.0.12 çalışmadı, eski sürüme dönüldü. Sunucuya bağlanamadı');
    expect(agentUpdate(pc(attempt('failed', 'İndirilemedi')), '1.0.12', NOW).note?.text).toContain('İndirilemedi');
    expect(agentUpdate(pc(attempt('refused', 'no_updater')), '1.0.12', NOW).note?.text).toContain('güncelleyici kurulu değil');

    // Once that version runs, there is nothing left to say.
    const done = { ...attempt('done'), agent_version: '1.0.12' };
    expect(agentUpdate(pc(done), '1.0.12', NOW)).toEqual({ version: '1.0.12', offer: '', note: null });
  });
});

describe('the computer card', () => {
  let requests: { method: string; url: string; body?: string }[];
  let answer: { status: number; body: unknown };
  let confirmed: boolean;

  beforeEach(() => {
    localStorage.clear();
    requests = [];
    answer = { status: 202, body: { state: 'sent' } };
    confirmed = true;
    window.confirm = jest.fn(() => confirmed);
    (useWebRTC as jest.Mock).mockReturnValue({ connections: new Map(), disconnect: jest.fn() });
    global.fetch = jest.fn(async (url: string, init: RequestInit) => {
      requests.push({ method: init.method ?? 'GET', url, body: init.body as string | undefined });
      const reply = url.endsWith('/agent-release')
        ? { status: 200, body: { version: '1.0.12' } }
        : url.endsWith('/nodes')
          ? { status: 200, body: { nodes: [] } }
          : answer;
      return { ok: reply.status < 400, status: reply.status, json: async () => reply.body };
    }) as unknown as typeof fetch;
    useAppStore.setState({
      auth: { ...useAppStore.getState().auth, authenticated: true },
      computers: [{ id: 'node-1', name: 'Ofis', hostname: 'ofis', os: 'windows', online: true, metadata: ready } as unknown as Computer],
      notifications: [],
    });
  });

  const update = async () => {
    render(<ComputerGrid />);
    const button = await screen.findByRole('button', { name: 'Güncelle (1.0.12)' });
    await act(async () => void fireEvent.click(button));
  };

  it('asks first, then sends the version that was shown', async () => {
    await update();
    expect(window.confirm).toHaveBeenCalledWith(expect.stringContaining('1.0.9 → 1.0.12'));
    const post = requests.find((r) => r.method === 'POST')!;
    expect(post.url).toBe('/api/control-plane/nodes/node-1/update');
    expect(JSON.parse(post.body!)).toEqual({ version: '1.0.12' });
    // The list is read again at once.
    expect(requests.at(-1)!.url).toBe('/api/control-plane/nodes');
    // The card's own click, which connects, is not run.
    expect(useAppStore.getState().selectedComputerId).toBeNull();
  });

  it('sends nothing when not confirmed', async () => {
    confirmed = false;
    await update();
    expect(requests.some((r) => r.method === 'POST')).toBe(false);
  });

  it('says why the server refused', async () => {
    answer = { status: 409, body: { code: 'agent_offline' } };
    await update();
    expect(useAppStore.getState().notifications[0]).toMatchObject({ type: 'error', message: 'Ofis: Ajan bağlı değil.' });
  });
});
