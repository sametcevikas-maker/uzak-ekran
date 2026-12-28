import React from 'react';
import { act, render } from '@testing-library/react';
import { jest } from '@jest/globals';
import { useChatConnection } from '@/hooks/useChatConnection';
import { useAppStore } from '@/store';
import { chatOf, useChatStore } from '@/store/chat';
import { answer, chatRow, ME, messageRow, overviewRow, signedIn } from './rows';

class Socket {
  static all: Socket[] = [];
  static get last() {
    return Socket.all[Socket.all.length - 1];
  }
  sent: string[] = [];
  closed = false;
  onopen?: () => void;
  onclose?: () => void;
  onmessage?: (e: { data: string }) => void;
  constructor(public url: string) {
    Socket.all.push(this);
  }
  send(data: string) {
    this.sent.push(data);
  }
  close() {
    this.closed = true;
  }
  says(message: unknown) {
    this.onmessage?.({ data: JSON.stringify(message) });
  }
}

let overview: ReturnType<typeof overviewRow> | null;
let reads: number;

const Page = () => {
  useChatConnection();
  return null;
};
const pass = (ms: number) => act(() => jest.advanceTimersByTimeAsync(ms));
const ready = async () => {
  await pass(0);
  Socket.last.onopen?.();
  Socket.last.says({ type: 'ready' });
  await pass(0);
};
const chatUpdate = (id: number, user: string, text: string, unread: number, more = {}) => {
  const message = messageRow(id, user, text);
  return { type: 'chat', chat: chatRow({ last: message, unread, ...more }), message };
};
const toasts = () => useAppStore.getState().notifications.map((n) => `${n.title}: ${n.message}`);

beforeEach(() => {
  jest.useFakeTimers();
  Socket.all = [];
  reads = 0;
  overview = overviewRow({ chats: [chatRow({ last: messageRow(1, 'u2', 'bir') })] });
  global.WebSocket = Socket as unknown as typeof WebSocket;
  global.fetch = jest.fn(() => {
    reads++;
    return overview ? answer(overview) : Promise.reject(new Error('down'));
  }) as unknown as typeof fetch;
  document.title = 'UzakEkran Panel';
  useAppStore.setState({ auth: signedIn(), notifications: [], activeView: 'computers', meetingId: null, meetingCall: null });
});
afterEach(() => jest.useRealTimers());

test('the page signs in, reads everything, and hears what changes', async () => {
  render(<Page />);
  await ready();
  expect(Socket.last.url).toBe('ws://localhost:8080/api/v1/chat/live');
  expect(JSON.parse(Socket.last.sent[0])).toHaveProperty('token');
  expect(useChatStore.getState().live).toBe(true);

  expect(JSON.parse(Socket.last.sent[1])).toEqual({ here: true, device: '' }); // this page tells by itself
  act(() => Socket.last.says({ type: 'ping' }));
  expect(Socket.last.sent[2]).toBe('pong');
  act(() => Socket.last.says({ type: 'presence', user_id: 'u3', online: true }));
  expect(useChatStore.getState().overview?.people[1].online).toBe(true);
  act(() => Socket.last.says({ type: 'people', people: [{ id: 'u4', name: 'Yeni', email: 'yeni@b.c', guest: false, online: false }] })); // an account was added
  expect(useChatStore.getState().overview?.people.map((p) => p.name)).toEqual(['Yeni']);

  act(() => Socket.last.says(chatUpdate(2, 'u2', 'iki', 1)));
  expect(toasts()).toEqual(['Ayşe: iki']);
  expect(document.title).toBe('(1) UzakEkran Panel');
  act(() => Socket.last.says(chatUpdate(3, 'u2', 'üç', 2)));
  expect(toasts()).toEqual(['Ayşe: üç']); // one for a conversation
  act(() => Socket.last.says(chatUpdate(3, 'u2', 'düzeltildi', 2)));
  expect(toasts()).toEqual(['Ayşe: üç']); // a change is no news
  act(() => Socket.last.says({ type: 'chat', chat: chatRow({ last: messageRow(3, 'u2', 'üç'), unread: 0 }) })); // read on the phone
  expect(toasts()).toEqual([]);
  expect(document.title).toBe('UzakEkran Panel');

  act(() => Socket.last.says(chatUpdate(4, ME, 'telefondan', 0)));
  expect(toasts()).toEqual([]); // one's own
  act(() => Socket.last.says(chatUpdate(5, 'u2', 'beş', 1)));
  await pass(10_000);
  expect(toasts()).toEqual([]); // the number in the menu stays

  act(() => Socket.last.says({ type: 'gone', chat_id: 'c1' }));
  expect(useChatStore.getState().overview?.chats).toEqual([]);
});

test('nothing stands in the corner about what is on the page anyway', async () => {
  render(<Page />);
  await ready();
  useAppStore.setState({ activeView: 'chat' });
  act(() => Socket.last.says(chatUpdate(2, 'u2', 'iki', 1)));
  expect(toasts()).toEqual([]);
  // A meeting over the whole page hides the list.
  useAppStore.setState({ meetingId: 'm', meetingSmall: false });
  act(() => Socket.last.says(chatUpdate(3, 'u2', 'üç', 2)));
  expect(toasts()).toEqual(['Ayşe: üç']);
  // But the window of a call shows its own conversation.
  useAppStore.setState({ notifications: [], meetingCall: { chatId: 'c1', video: false } });
  act(() => Socket.last.says(chatUpdate(4, 'u2', 'dört', 3)));
  expect(toasts()).toEqual([]);
});

test('what changes while everything is read is not lost', async () => {
  render(<Page />);
  await pass(0);
  Socket.last.onopen?.();
  Socket.last.says({ type: 'ready' });
  Socket.last.says(chatUpdate(2, 'u2', 'iki', 1));
  await pass(0);
  expect(chatOf(useChatStore.getState(), 'c1')?.last?.text).toBe('iki');
});

test('it connects again after the server was away, and after silence', async () => {
  const { unmount } = render(<Page />);
  await ready();
  overview = null;
  act(() => Socket.last.onclose?.());
  expect(useChatStore.getState().live).toBe(false);
  await pass(1000);
  expect(Socket.all).toHaveLength(2);
  act(() => Socket.last.onclose?.());
  await pass(1000);
  expect(Socket.all).toHaveLength(2); // it takes longer each time
  overview = overviewRow({ chats: [chatRow({ last: messageRow(9, 'u2', 'dokuz') })] });
  await pass(1000);
  await ready();
  expect(Socket.all).toHaveLength(3);
  expect(chatOf(useChatStore.getState(), 'c1')?.last?.text).toBe('dokuz');

  await pass(66_000); // not even a ping
  expect(Socket.all[2].closed).toBe(true);
  expect(Socket.all.length).toBeGreaterThan(3);

  await ready();
  unmount();
  expect(Socket.last.closed).toBe(true);
  expect(useChatStore.getState().overview).toBeNull();
  const before = reads;
  await pass(120_000);
  expect(reads).toBe(before);
});

test('a phone that wakes up does not wait for the silence to end', async () => {
  render(<Page />);
  await ready();
  await pass(20_000);
  act(() => void document.dispatchEvent(new Event('visibilitychange')));
  await pass(1000);
  expect(Socket.all).toHaveLength(1); // heard from recently
  await pass(20_000);
  act(() => void document.dispatchEvent(new Event('visibilitychange')));
  await pass(1000);
  expect(Socket.all).toHaveLength(2);
});

test('a phone that comes back while it rings finds out at once that it is not connected', async () => {
  overview = overviewRow({ push_key: 'BPub' });
  render(<Page />);
  await ready();
  act(() => void document.dispatchEvent(new Event('visibilitychange')));
  act(() => Socket.last.says({ type: 'ping' })); // the server heard it
  await pass(4000);
  expect(Socket.all).toHaveLength(1);
  act(() => void document.dispatchEvent(new Event('visibilitychange')));
  await pass(4000);
  expect(Socket.all).toHaveLength(2);
});

test('a control plane without conversations is asked only now and then', async () => {
  global.fetch = jest.fn(() => {
    reads++;
    return Promise.resolve({ ok: false, status: 404, json: () => Promise.reject(new Error('no json')) } as unknown as Response);
  }) as unknown as typeof fetch;
  render(<Page />);
  await pass(0);
  act(() => Socket.last.onclose?.());
  await pass(50_000);
  expect(reads).toBe(1);
  expect(useChatStore.getState().error).toBe('Control plane bu sürümde sohbeti desteklemiyor.');
  await pass(11_000);
  expect(Socket.all).toHaveLength(2);
});
