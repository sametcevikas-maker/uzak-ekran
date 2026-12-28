import React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { PushSettings } from '@/components/PushSettings';
import { useChatConnection } from '@/hooks/useChatConnection';
import { keepUpPush, leavePush, pageTells } from '@/lib/push';
import { useAppStore } from '@/store';
import { useChatStore } from '@/store/chat';
import { usePushStore } from '@/store/push';
import { answer, chatRow, ME, messageRow, overviewRow, signedIn } from '../chat/rows';
import { browser, CHROME, IPHONE, permission, shown, subscription, trialCame, worker } from './fakes';
import { toChat } from '@/lib/chat';

const KEY = 'BPub'; // three bytes
let asked: string[];
let reply: (path: string) => ReturnType<typeof answer>;
const kept = new Map<string, string>();

beforeEach(() => {
  asked = [];
  reply = () => answer({ id: 'd1' });
  kept.clear();
  Object.defineProperty(global, 'localStorage', {
    configurable: true,
    value: { getItem: (k: string) => kept.get(k) ?? null, setItem: (k: string, v: string) => void kept.set(k, v), removeItem: (k: string) => void kept.delete(k) },
  });
  global.fetch = jest.fn((url: string, init: RequestInit) => {
    asked.push(`${init.method} ${url.replace('/api/control-plane', '')} ${init.body ?? ''}`.trim());
    return reply(url);
  }) as unknown as typeof fetch;
  useAppStore.setState({ auth: signedIn() });
  useChatStore.setState({ overview: { available: true, calls: true, canStart: true, maxFile: 0, secureUrl: 'https://pc.example', pushKey: KEY, people: [], chats: [] } });
  usePushStore.setState({ device: '', text: false });
});

const tap = (name: string) => act(async () => void fireEvent.click(screen.getByRole('button', { name })));
const SUBSCRIBED = (n: number, text: boolean) => `PUT /push/device {"subscription":{"endpoint":"https://web.push.apple.com/${n}","keys":{"p256dh":"p","auth":"a"}},"text":${text}}`;

test('an iPhone turns notifications on, tries them, shows the text, and turns them off', async () => {
  browser(IPHONE, { standalone: true });
  render(<PushSettings />);
  await tap('Bu cihazda aç');
  expect(asked).toEqual([SUBSCRIBED(1, false)]);
  expect(usePushStore.getState()).toEqual({ device: 'd1', text: false });

  reply = () => {
    trialCame(Date.now());
    return answer(null, 204);
  };
  await tap('Deneme gönder');
  expect(asked[1]).toBe('POST /push/devices/d1/try');
  expect(screen.getByRole('status')).toHaveTextContent('Bildirim bu cihaza ulaştı');
  reply = () => answer({ code: 'push_refused', error: 'web.push.apple.com answered 403 BadJwtToken' }, 502);
  await tap('Deneme gönder');
  expect(screen.getByRole('alert')).toHaveTextContent('403 BadJwtToken');

  reply = () => answer({ id: 'd1' });
  await act(async () => void fireEvent.click(screen.getByRole('checkbox')));
  expect(asked[3]).toBe(SUBSCRIBED(1, true)); // the same subscription
  expect(screen.getByRole('checkbox')).toBeChecked();

  await tap('Bu cihazda kapat');
  expect(asked[4]).toBe('DELETE /push/devices/d1');
  expect(subscription).toBeNull();
  expect(kept.size).toBe(0);
  expect(screen.getByRole('button', { name: 'Bu cihazda aç' })).toBeInTheDocument();
});

test('a trial tells whether it got here', async () => {
  browser(IPHONE, { standalone: true });
  usePushStore.setState({ device: 'd1' });
  render(<PushSettings />);
  jest.useFakeTimers();
  const wait = (ms: number) => act(async () => void (await jest.advanceTimersByTimeAsync(ms)));

  trialCame(Date.now() - 60_000); // an earlier one
  reply = () => answer(null, 204);
  await tap('Deneme gönder');
  await wait(14_000);
  expect(screen.getByRole('status')).toHaveTextContent('5 saniye sonra gelecek');
  await wait(1_000);
  expect(screen.getByRole('alert')).toHaveTextContent('bu cihaza ulaşmadı');

  reply = () => Promise.reject(new Error('the phone was locked'));
  await tap('Deneme gönder');
  await wait(3_000);
  trialCame(Date.now());
  await wait(1_000);
  expect(screen.getByRole('status')).toHaveTextContent('Bildirim bu cihaza ulaştı');

  await wait(1);
  await tap('Deneme gönder');
  await wait(15_000);
  expect(screen.getByRole('alert')).toHaveTextContent('Sunucuya ulaşılamadı');
  jest.useRealTimers();
});

test('it says why there are none', async () => {
  const says = (text: RegExp) => {
    const { unmount } = render(<PushSettings />);
    expect(screen.getByText(text)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Bu cihazda aç' })).not.toBeInTheDocument();
    unmount();
  };
  browser(IPHONE, { push: false });
  says(/yalnız ana ekrana eklenen sayfaya/);
  browser(CHROME, { push: false });
  says(/sayfa kapalıyken bildirim gösteremiyor/);
  browser(CHROME, { secure: false });
  says(/yalnız güvenli \(https\) adreste/);
  browser(CHROME);
  useChatStore.setState((s) => ({ overview: { ...s.overview!, pushKey: '' } }));
  says(/sunucuda bildirimler açık değil/);
});

test('somebody who says no to the browser is told where to change it', async () => {
  browser(CHROME);
  permission.answer = 'denied';
  render(<PushSettings />);
  await tap('Bu cihazda aç');
  expect(screen.getByRole('alert')).toHaveTextContent('izin vermedi');
  expect(screen.getByText(/adresin yanındaki simgeden izin verin/)).toBeInTheDocument();
  expect(asked).toEqual([]);
});

test('what was turned on stays on: every time the panel connects', async () => {
  browser(IPHONE, { standalone: true });
  await keepUpPush(KEY);
  expect(asked).toEqual([]); // nobody asked for it

  permission.now = 'granted';
  kept.set('uzek-push', JSON.stringify({ user: ME, device: 'd1', text: true }));
  await keepUpPush(KEY);
  expect(asked).toEqual([SUBSCRIBED(1, true)]); // the phone had let it lapse
  expect(usePushStore.getState().device).toBe('d1');
  await keepUpPush(KEY);
  expect(worker.subscribed).toBe(1);
  await keepUpPush('BNeu'); // the server lost its key
  expect(worker.subscribed).toBe(2);

  reply = () => Promise.reject(new Error('down'));
  const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  await keepUpPush(KEY);
  expect(usePushStore.getState().device).toBe('d1'); // it may still work
  warn.mockRestore();

  permission.now = 'denied';
  await keepUpPush(KEY);
  expect(usePushStore.getState().device).toBe('');
  expect(kept.size).toBe(0);
});

test('whoever signs in next, or out, gets none of the other one', async () => {
  browser(CHROME);
  permission.now = 'granted';
  kept.set('uzek-push', JSON.stringify({ user: ME, device: 'd1', text: true }));
  await keepUpPush(KEY);
  expect(subscription).not.toBeNull();
  useAppStore.setState({ auth: { ...signedIn(), user: { id: 'u9' } as never } });
  await keepUpPush(KEY);
  expect(subscription).toBeNull();
  expect(kept.size).toBe(0);

  kept.set('uzek-push', JSON.stringify({ user: 'u9', device: 'd2', text: false }));
  await keepUpPush(KEY);
  reply = () => new Promise(() => undefined); // a server that does not answer keeps nobody
  jest.useFakeTimers();
  const left = leavePush();
  await jest.advanceTimersByTimeAsync(2000);
  await left;
  jest.useRealTimers();
  expect(subscription).toBeNull();
});

test('a page says whether it tells by itself', () => {
  const hidden = jest.spyOn(document, 'hidden', 'get');
  hidden.mockReturnValue(false);
  browser(IPHONE, { standalone: true });
  expect(pageTells()).toBe(true);
  hidden.mockReturnValue(true);
  permission.now = 'granted';
  expect(pageTells()).toBe(false); // a phone's page sleeps
  browser(CHROME);
  expect(pageTells()).toBe(false);
  permission.now = 'granted';
  expect(pageTells()).toBe(true);
  hidden.mockRestore();
});

test('a tap opens the conversation, and what has been read goes away', async () => {
  browser(IPHONE, { standalone: true });
  const badge = jest.fn(async () => undefined);
  Object.assign(navigator, { setAppBadge: badge, clearAppBadge: badge });
  global.WebSocket = class {
    close() {}
  } as unknown as typeof WebSocket;
  const body = overviewRow({ push_key: KEY, chats: [chatRow({ last: messageRow(1, 'u2', 'bir'), unread: 1 }), chatRow({ id: 'c2' })] });
  reply = () => answer(body);
  window.history.replaceState(null, '', '/?sohbet=c2&toplanti=x');
  const Page = () => {
    useChatConnection();
    return null;
  };
  const closed: string[] = [];
  for (const tag of ['chat-c1', 'call-c1', 'chat-c2', 'call-c2', 'chat-c9', 'trial']) shown.push({ tag, close: () => void closed.push(tag) });

  useChatStore.setState({ overview: null, openId: null });
  render(<Page />);
  expect(window.location.search).toBe('?toplanti=x');
  await act(async () => useChatStore.getState().setOverview({ ...(await Promise.resolve(body)), canStart: true, maxFile: 0, secureUrl: '', pushKey: KEY, chats: body.chats.map(toChat) }));
  expect(useChatStore.getState().openId).toBe('c2');
  expect(useAppStore.getState().activeView).toBe('chat');
  await waitFor(() => expect(closed).toEqual(['chat-c2', 'call-c2', 'chat-c9']));
  expect(badge).toHaveBeenLastCalledWith(1);

  act(() => worker.listeners.forEach((l) => l({ data: { type: 'open', path: '/?sohbet=c1' } })));
  expect(useChatStore.getState().openId).toBe('c1');
  act(() => worker.listeners.forEach((l) => l({ data: { type: 'open', path: '/' } })));
  expect(useChatStore.getState().openId).toBe('c1');
});
