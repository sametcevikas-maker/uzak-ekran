import React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { GuestAccessOf } from '@/components/meeting/GuestAccess';
import { guestInvitation, guestLink, waitAtDoor } from '@/lib/guests';
import { enterAsGuest, fetchMessages, toMeeting } from '@/lib/meetings';
import { useAppStore } from '@/store';

const token = `x.${btoa(JSON.stringify({ exp: Math.floor(Date.now() / 1000) + 3600 }))}.y`;
type Call = { path: string; method: string; body: unknown; as: string };
let calls: Call[];
/** Answers in order; the last one stays. */
let answers: Record<string, [number, unknown][]>;

const row = { id: 'abc-defg-hij', title: 'Teklif', host_name: 'Ali', is_host: true, created_at: '2026-12-20T09:00:00Z', starts_at: null, ended_at: null, people: 0 };

beforeEach(() => {
  jest.useFakeTimers();
  calls = [];
  answers = {};
  sessionStorage.clear();
  enterAsGuest(null);
  useAppStore.setState({ auth: { authenticated: true, token, refreshToken: 'r', user: { id: 'u1', email: 'a@b.c', name: 'Ali', role: 'admin', twoFactorEnabled: false, createdAt: '' } } });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace('/api/control-plane', '');
    const method = init?.method ?? 'GET';
    calls.push({ path, method, body: init?.body ? JSON.parse(String(init.body)) : null, as: new Headers(init?.headers).get('Authorization')?.replace('Bearer ', '') ?? '' });
    const queue = answers[`${method} ${path}`] ?? [[204, null]];
    const [status, body] = queue.length > 1 ? queue.shift()! : queue[0];
    return Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response);
  }) as unknown as typeof fetch;
});
afterEach(() => jest.useRealTimers());

const asked = (what: string) => calls.filter((c) => `${c.method} ${c.path}` === what);
const next = () => act(() => jest.advanceTimersByTimeAsync(3000));

it('puts the secret where browsers keep it from servers', () => {
  expect(guestLink('s3cret', 'https://pc.example/')).toBe('https://pc.example/misafir#s3cret');
  expect(new URL(guestLink('s3cret', 'https://pc.example')).pathname).toBe('/misafir');
  const planned = toMeeting({ ...row, starts_at: '2027-01-04T07:00:00Z' });
  expect(guestInvitation('Teklif', 'https://pc.example/misafir#s', planned).split('\n')).toHaveLength(4);
});

it('waits until the host lets them in, and is that guest from then on', async () => {
  answers['POST /guests/knock'] = [[201, { pass: 'guest_1.s', id: 'guest_1', meeting_id: row.id }]];
  answers['GET /guests/me'] = [
    [200, { waiting: true, started: false }],
    [200, { waiting: true, started: true }],
    [200, { waiting: false, started: true }],
  ];
  answers[`GET /guests/meetings/${row.id}/messages`] = [[200, { messages: [] }]];
  const heard: boolean[] = [];
  const pass = waitAtDoor('link', 'Ayşe', new AbortController().signal, (started) => heard.push(started));
  await next();
  await next();
  await expect(pass).resolves.toMatchObject({ id: 'guest_1', meeting: row.id });
  expect(heard).toEqual([false, true]);
  await fetchMessages(row.id);
  // Although somebody is signed in to the panel in this browser.
  expect(calls[calls.length - 1]).toMatchObject({ path: `/guests/meetings/${row.id}/messages`, as: 'guest_1.s' });

  // After a reload under the same name nobody is asked again; under another one, they are.
  await waitAtDoor('link', 'Ayşe', new AbortController().signal, () => undefined);
  expect(asked('POST /guests/knock')).toHaveLength(1);
  await waitAtDoor('link', 'Fatma', new AbortController().signal, () => undefined);
  expect(asked('POST /guests/knock')).toHaveLength(2);
});

it('knocks again when the server has forgotten them, and rides out a server that does not answer', async () => {
  answers['POST /guests/knock'] = [
    [201, { pass: 'guest_1.s', id: 'guest_1', meeting_id: row.id }],
    [201, { pass: 'guest_2.s', id: 'guest_2', meeting_id: row.id }],
  ];
  answers['GET /guests/me'] = [
    [502, null],
    [401, { code: 'no_guest' }],
    [200, { waiting: false, started: true }],
  ];
  const pass = waitAtDoor('link', 'Ayşe', new AbortController().signal, () => undefined);
  await next();
  await next();
  await expect(pass).resolves.toMatchObject({ id: 'guest_2' });
});

it('hears that the host said no', async () => {
  answers['POST /guests/knock'] = [[201, { pass: 'guest_1.s', id: 'guest_1', meeting_id: row.id }]];
  answers['GET /guests/me'] = [[403, { code: 'refused' }]];
  await expect(waitAtDoor('link', 'Ayşe', new AbortController().signal, () => undefined)).rejects.toThrow('sizi içeri almadı');
});

it('tells the server when they give up', async () => {
  answers['POST /guests/knock'] = [[201, { pass: 'guest_1.s', id: 'guest_1', meeting_id: row.id }]];
  answers['GET /guests/me'] = [[200, { waiting: true, started: true }]];
  const giveUp = new AbortController();
  const pass = waitAtDoor('link', 'Ayşe', giveUp.signal, () => undefined);
  const over = expect(pass).rejects.toMatchObject({ code: 'cancelled' });
  await next();
  giveUp.abort();
  await over;
  expect(asked('DELETE /guests/me')).toEqual([expect.objectContaining({ as: 'guest_1.s' })]);
});

it('opens the link, asks who lets guests in, and closes it', async () => {
  jest.useRealTimers();
  const path = `/meetings/${row.id}/guests`;
  answers[`GET ${path}`] = [[200, { link: '', waits: false, waiting: [] }]];
  answers[`PUT ${path}`] = [
    [200, { link: 's3cret', waits: true, waiting: [] }],
    [200, { link: 's3cret', waits: false, waiting: [] }],
    [200, { link: '', waits: false, waiting: [] }],
  ];
  render(<GuestAccessOf meeting={toMeeting(row)} secureUrl="https://pc.example" />);
  fireEvent.click(await screen.findByRole('button', { name: 'Misafir linkini aç' }));
  expect(await screen.findByText('https://pc.example/misafir#s3cret')).toBeInTheDocument();
  const alone = screen.getByRole('checkbox', { name: /Misafirleri ben içeri alayım/ });
  expect(alone).toBeChecked();
  fireEvent.click(alone);
  expect(await screen.findByText(/herkes doğrudan girer/)).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: /Linki kapat/ }));
  fireEvent.click(await screen.findByRole('button', { name: /bir daha açılmasın/ }));
  await waitFor(() => expect(screen.getByRole('button', { name: 'Misafir linkini aç' })).toBeInTheDocument());
  expect(asked(`PUT ${path}`).map((c) => c.body)).toEqual([
    { on: true, waits: true },
    { on: true, waits: false },
    { on: false, waits: true },
  ]);
});
