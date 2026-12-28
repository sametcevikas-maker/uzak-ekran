/**
 * The panel in the program's own window (docs/adr/015-masaustu-penceresi.md): what it tells
 * the window, what the window may ask, and what it says beside the clock.
 */
import React from 'react';
import { act, render, waitFor } from '@testing-library/react';
import { IncomingCall } from '@/components/chat/IncomingCall';
import { useChatConnection } from '@/hooks/useChatConnection';
import { useDesktop } from '@/hooks/useDesktop';
import { loadMeetings } from '@/hooks/useMeetingList';
import { useAppStore } from '@/store';
import { useChatStore } from '@/store/chat';
import type { ChatRow } from '@/lib/chat';
import { ring } from '@/lib/ringtone';
import { toChat } from '@/lib/chat';
import { answer, chatRow, messageRow, overviewRow, signedIn } from '../chat/rows';

const mockConnections = new Map<string, { status: string }>();
jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: () => ({ connections: mockConnections }) }));
jest.mock('@/lib/ringtone', () => ({ ring: jest.fn(() => () => undefined) }));

let said: Record<string, unknown>[];
const last = () => said[said.length - 1];
let orders: Set<(e: { data: unknown }) => void>;
const order = (data: unknown) => act(async () => orders.forEach((listener) => listener({ data })));
const openInWindow = () => {
  (window as unknown as { chrome: unknown }).chrome = {
    webview: {
      postMessage: (m: Record<string, unknown>) => said.push(m),
      addEventListener: (_: string, l: (e: { data: unknown }) => void) => orders.add(l),
      removeEventListener: (_: string, l: (e: { data: unknown }) => void) => orders.delete(l),
    },
  };
};

const shown: { title: string; body?: string; onclick?: () => void }[] = [];
class FakeNotification {
  static permission = 'granted';
  onclick?: () => void;
  body?: string;
  constructor(public title: string, options: NotificationOptions) {
    this.body = options.body;
    shown.push(this);
  }
  close() {}
}
const seen = ({ hidden = false, focus = true }) => {
  Object.defineProperty(document, 'hidden', { value: hidden, configurable: true });
  document.hasFocus = () => focus;
};

let requests: string[];
let meetings: unknown[];
const ringing = (more: Partial<ChatRow> = {}) => chatRow({ call: { meeting: 'abc-defg-hij', by: 'u2', by_name: 'Ayşe', video: true, state: 'ringing', rings: true }, ...more });
const show = (...chats: ChatRow[]) =>
  act(() => useChatStore.setState({ overview: { available: true, calls: true, canStart: true, maxFile: 1, secureUrl: '', pushKey: '', people: [], chats: chats.map(toChat) } }));

const Page = () => {
  useDesktop();
  return null;
};

beforeEach(() => {
  window.focus = () => undefined;
  said = [];
  orders = new Set();
  requests = [];
  meetings = [];
  shown.length = 0;
  mockConnections.clear();
  seen({});
  delete (window as unknown as { chrome?: unknown }).chrome;
  Object.defineProperty(navigator, 'mediaDevices', { value: { getUserMedia: jest.fn() }, configurable: true });
  (globalThis as unknown as { Notification: unknown }).Notification = FakeNotification;
  global.fetch = jest.fn((url: string, init: RequestInit = {}) => {
    requests.push(`${init.method ?? 'GET'} ${url.replace('/api/control-plane', '')}`);
    if (url.endsWith('/meetings')) return answer({ available: true, media: true, can_create: true, secure_url: '', meetings });
    return answer(url.endsWith('/chat') ? overviewRow() : { meeting: 'abc-defg-hij' });
  }) as unknown as typeof fetch;
  useChatStore.getState().reset();
  useAppStore.setState({ auth: signedIn(), notifications: [], meetingId: null, meetingCall: null, meetingList: null, privateComputerId: null, activeView: 'computers' });
});

const QUIET = { type: 'state', signedIn: true, unread: 0, busy: false, dark: true, call: null };

test('the window hears how things are, once for each change', () => {
  openInWindow();
  const { rerender } = render(<Page />);
  expect(said).toEqual([QUIET]);
  rerender(<Page />);
  expect(said).toHaveLength(1);

  show(chatRow({ unread: 2 }), chatRow({ id: 'c2', unread: 1 }));
  expect(last()).toEqual({ ...QUIET, unread: 3 });
  act(() => useAppStore.setState({ meetingId: 'm' }));
  expect(last()).toMatchObject({ busy: true });
  act(() => useAppStore.setState({ meetingId: null, privateComputerId: 'pc' }));
  expect(last()).toMatchObject({ busy: true });
  act(() => useAppStore.setState({ privateComputerId: null }));
  mockConnections.set('pc', { status: 'connected' });
  rerender(<Page />);
  expect(last()).toMatchObject({ busy: true });
  mockConnections.set('pc', { status: 'failed' });
  rerender(<Page />);
  expect(last()).toMatchObject({ busy: false });
  act(() => useAppStore.getState().logout());
  expect(last()).toMatchObject({ signedIn: false });
});

test('a call rings in the window and is answered there', async () => {
  openInWindow();
  render(<Page />);
  show(ringing());
  expect(last()).toMatchObject({ call: { id: 'abc-defg-hij', name: 'Ayşe', detail: 'görüntülü arıyor…', listen: false } });

  await order({ type: 'answer', call: 'another', video: true });
  await order({ type: 'nonsense', call: 'abc-defg-hij' });
  await order(null);
  expect(requests).toEqual([]);
  await order({ type: 'answer', call: 'abc-defg-hij', video: true });
  await waitFor(() => expect(useAppStore.getState()).toMatchObject({ meetingId: 'abc-defg-hij', meetingCall: { chatId: 'c1', video: true } }));
  expect(requests).toEqual(['POST /chat/chats/c1/call/answer']);
  expect(last()).toMatchObject({ busy: true, call: null }); // whoever is talking is not rung again
});

test('a call is declined in the window', async () => {
  openInWindow();
  render(<Page />);
  show(ringing({ group: true, title: 'Proje' }));
  expect(last()).toMatchObject({ call: { name: 'Proje', detail: 'Ayşe, görüntülü arıyor…' } });
  await order({ type: 'refuse', call: 'abc-defg-hij' });
  expect(requests).toEqual(['POST /chat/chats/c1/call/decline']);
  expect(useAppStore.getState().meetingId).toBeNull();
});

test('the server hears who signs in and out on this computer', async () => {
  openInWindow();
  render(<Page />);
  const proof = { type: 'computer', id: 'ofis pc', at: 1_800_000_000, signature: 'aW16YQ==' };
  await order({ ...proof, type: 'nonsense' });
  await order(proof);
  await waitFor(() => expect(requests).toEqual(['PUT /nodes/ofis%20pc/account']));
  const [, put] = (global.fetch as jest.Mock).mock.calls[0];
  expect(JSON.parse(put.body)).toEqual({ at: proof.at, signature: proof.signature });

  const { token } = useAppStore.getState().auth;
  act(() => useAppStore.getState().logout());
  expect(requests).toEqual(['PUT /nodes/ofis%20pc/account', 'DELETE /nodes/ofis%20pc/account']);
  const [, del] = (global.fetch as jest.Mock).mock.calls[1];
  expect(del.headers.Authorization).toBe(`Bearer ${token}`);
  act(() => useAppStore.getState().logout());
  expect(requests).toHaveLength(2);
});

test('without https the window offers only to listen', async () => {
  Object.defineProperty(navigator, 'mediaDevices', { value: undefined, configurable: true });
  openInWindow();
  render(<Page />);
  show(ringing());
  expect(last()).toMatchObject({ call: { listen: true } });
});

test('the page rings in a browser, the program in its window', () => {
  const { unmount } = render(<IncomingCall />);
  show(ringing());
  expect(ring).toHaveBeenCalledTimes(1);
  unmount();
  openInWindow();
  render(<IncomingCall />);
  expect(ring).toHaveBeenCalledTimes(1);
});

test('nothing happens in a browser', () => {
  render(<Page />);
  show(ringing());
  expect(said).toEqual([]);
});

describe('beside the clock', () => {
  class Socket {
    static last: Socket;
    onopen?: () => void;
    onmessage?: (e: { data: string }) => void;
    constructor() {
      Socket.last = this;
    }
    send() {}
    close() {}
  }
  const Chats = () => {
    useChatConnection();
    return null;
  };
  let id = 1;
  const writes = (more: Partial<ChatRow> = {}, call = false) => {
    const message = messageRow(++id, 'u2', 'Merhaba', call ? { call: { meeting: 'm', video: false, state: 'ringing', answered: null, ended: null } as never } : {});
    act(() => Socket.last.onmessage?.({ data: JSON.stringify({ type: 'chat', chat: chatRow({ last: message, unread: 1, ...more }), message }) }));
  };
  const start = async () => {
    global.WebSocket = Socket as unknown as typeof WebSocket;
    render(<Chats />);
    await waitFor(() => expect(Socket.last).toBeDefined());
    await act(async () => {
      Socket.last.onopen?.();
      Socket.last.onmessage?.({ data: '{"type":"ready"}' });
    });
    await waitFor(() => expect(useChatStore.getState().live).toBe(true));
  };

  test('a message is told only while nobody sees the page', async () => {
    await start();
    writes();
    expect(shown).toEqual([]);
    seen({ focus: false });
    writes(); // a browser's window behind another may well be read
    expect(shown).toEqual([]);
    seen({ hidden: true, focus: false });
    writes();
    expect(shown).toMatchObject([{ title: 'Ayşe', body: 'Merhaba' }]);
    act(() => shown[0].onclick?.());
    expect(useAppStore.getState().activeView).toBe('chat');
  });

  test('the program tells it whenever its window is not the one in use, but shows calls itself', async () => {
    openInWindow();
    await start();
    writes();
    expect(shown).toEqual([]);
    seen({ focus: false });
    writes();
    expect(shown).toHaveLength(1);
    writes({ call: ringing().call }, true);
    expect(shown).toHaveLength(1);
  });

  test('a meeting that starts is told, and opens with a click', async () => {
    seen({ hidden: true });
    const row = { id: 'kfm', title: 'Plan', host_id: 'u2', host_name: 'Ayşe', created_at: '2026-12-26T08:00:00Z', starts_at: null, ended_at: null, people: 0 };
    meetings = [row];
    await loadMeetings();
    meetings = [{ ...row, people: 1 }];
    await loadMeetings();
    expect(shown).toMatchObject([{ title: 'Toplantı başladı', body: 'Plan (Ayşe)' }]);
    act(() => shown[0].onclick?.());
    expect(useAppStore.getState().meetingId).toBe('kfm');
  });
});
