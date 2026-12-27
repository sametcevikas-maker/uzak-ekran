import React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { MeetingsPanel } from '@/components/meeting/MeetingsPanel';
import { Sidebar } from '@/components/Sidebar';
import { loadMeetings } from '@/hooks/useMeetingList';
import { useAppStore } from '@/store';

const token = `x.${btoa(JSON.stringify({ exp: Math.floor(Date.now() / 1000) + 3600 }))}.y`;
const user = (role: string) => ({ id: 'u1', email: 'a@b.c', name: 'Ali', role, twoFactorEnabled: false, createdAt: '' });

Element.prototype.scrollIntoView = () => undefined; // jsdom has none

type Row = Record<string, unknown>;
const row = (id: string, more: Row = {}): Row => ({
  id,
  title: `Toplantı ${id.slice(0, 3)}`,
  host_name: 'Ali',
  is_host: true,
  created_at: '2026-12-20T09:00:00Z',
  starts_at: null,
  ended_at: null,
  people: 0,
  ...more,
});

let list: Row;
let calls: { path: string; method: string; body: unknown }[];

const answer = (body: unknown, status = 200) => Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response);

beforeEach(() => {
  calls = [];
  list = { available: true, media: true, can_create: true, secure_url: 'https://pc.example', meetings: [] };
  useAppStore.setState({
    auth: { authenticated: true, token, refreshToken: 'r', user: user('admin') },
    meetingList: null,
    meetingListError: null,
    meetingId: null,
    notifications: [],
  });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace('/api/control-plane/meetings', '');
    const method = init?.method ?? 'GET';
    calls.push({ path, method, body: init?.body ? JSON.parse(String(init.body)) : null });
    if (path === '/people') return answer({ people: [{ id: 'u2', name: 'Ayşe', email: 'ayse@b.c' }] });
    if (path.endsWith('/messages')) return answer({ messages: [{ id: 1, user_id: 'u2', name: 'Ayşe', text: 'Merhaba', sent_at: '2026-12-20T09:01:00Z' }] });
    if (method === 'POST') return answer({ meeting: row('new-meet-ing', { starts_at: (calls[calls.length - 1].body as Row).starts_at ?? null }) }, 201);
    if (method === 'DELETE') return Promise.resolve({ ok: true, status: 204 } as Response);
    return answer(list);
  }) as unknown as typeof fetch;
});

async function open() {
  render(<MeetingsPanel />);
  await act(() => loadMeetings());
}

it('starts a meeting at once and joins one by its link', async () => {
  await open();
  fireEvent.click(screen.getByRole('button', { name: 'Hemen başlat' }));
  await waitFor(() => expect(useAppStore.getState().meetingId).toBe('new-meet-ing'));

  fireEvent.change(screen.getByLabelText('Toplantı kodu ya da linki'), { target: { value: 'yanlış' } });
  fireEvent.click(screen.getByRole('button', { name: 'Katıl' }));
  expect(screen.getByRole('alert')).toHaveTextContent('abc-defg-hij');
  fireEvent.change(screen.getByLabelText('Toplantı kodu ya da linki'), { target: { value: 'https://pc.example/?toplanti=kfm-qzra-xpt' } });
  fireEvent.click(screen.getByRole('button', { name: 'Katıl' }));
  expect(useAppStore.getState().meetingId).toBe('kfm-qzra-xpt');
});

it('plans a meeting with the people who are to see it', async () => {
  await open();
  fireEvent.click(screen.getByRole('button', { name: 'Planla' }));
  const form = screen.getByRole('heading', { name: 'Toplantı planla' }).closest('form')!;
  const time = within(form).getByLabelText('Ne zaman') as HTMLInputElement;
  const offered = new Date(time.value).getTime() - Date.now();
  expect(offered).toBeGreaterThan(0);
  expect(offered).toBeLessThanOrEqual(30 * 60_000);

  fireEvent.click(await within(form).findByLabelText(/Ayşe/));
  fireEvent.change(time, { target: { value: '' } });
  fireEvent.submit(form);
  expect(within(form).getByRole('alert')).toHaveTextContent('gününü ve saatini');

  fireEvent.change(within(form).getByLabelText('Adı'), { target: { value: 'Haftalık' } });
  fireEvent.change(time, { target: { value: '2025-12-26T17:00' } });
  fireEvent.submit(form);
  expect(within(form).getByRole('alert')).toHaveTextContent(/26 Aralık 2025.* geçmişte kaldı/);
  fireEvent.change(time, { target: { value: '2999-01-02T10:30' } });
  fireEvent.submit(form);
  expect(await screen.findByText(/planlandı/)).toHaveTextContent('2 Ocak 2999');
  expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
    title: 'Haftalık',
    invited: ['u2'],
    starts_at: new Date('2999-01-02T10:30').toISOString(),
    minutes: 60,
    zone: 'UTC',
    repeat: '',
    every: 0,
    days: [],
    until: '',
  });
});

it('shows what was written in a past meeting, and deletes it only when asked twice', async () => {
  list.meetings = [row('old-meet-ing', { ended_at: '2026-12-20T10:00:00Z' })];
  await open();
  fireEvent.click(screen.getByRole('button', { name: 'Toplantı old: yazışma' }));
  await screen.findByText('Merhaba');
  fireEvent.click(screen.getByRole('button', { name: 'Toplantı old: Sil' }));
  expect(calls.some((c) => c.method === 'DELETE')).toBe(false);
  fireEvent.click(screen.getByRole('button', { name: 'Evet, yazışmasıyla sil' }));
  await waitFor(() => expect(calls.find((c) => c.method === 'DELETE')?.path).toBe('/old-meet-ing'));
});

it('offers an account for meetings only nothing but joining', async () => {
  list.can_create = false;
  useAppStore.setState({ auth: { authenticated: true, token, refreshToken: 'r', user: user('meeting') } });
  await open();
  expect(screen.queryByRole('button', { name: 'Hemen başlat' })).toBeNull();
  expect(screen.getByRole('button', { name: 'Katıl' })).toBeInTheDocument();

  render(<Sidebar />);
  expect(screen.getByRole('button', { name: 'Toplantılar' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Bilgisayarlar' })).toBeNull();
});

it('says when somebody enters a meeting, and not for the one that is open', async () => {
  list.meetings = [row('aaa-aaaa-aaa'), row('bbb-bbbb-bbb')];
  await open();
  expect(useAppStore.getState().notifications).toHaveLength(0);
  act(() => useAppStore.setState({ meetingId: 'bbb-bbbb-bbb' }));
  list.meetings = [row('aaa-aaaa-aaa', { people: 1 }), row('bbb-bbbb-bbb', { people: 1 })];
  await act(() => loadMeetings());
  const [note, ...others] = useAppStore.getState().notifications;
  expect(others).toHaveLength(0);
  expect(note.message).toContain('Toplantı aaa');
  act(() => note.action?.onClick());
  expect(useAppStore.getState().meetingId).toBe('aaa-aaaa-aaa');
});

it('explains a server without meetings', async () => {
  list = { available: false, meetings: [] };
  await open();
  expect(screen.getByText(/toplantı kurulu değil/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Hemen başlat' })).toBeNull();
});
