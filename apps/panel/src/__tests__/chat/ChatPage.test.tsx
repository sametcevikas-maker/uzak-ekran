import React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { ChatPage } from '@/components/chat/ChatPage';
import { DeafCall } from '@/components/chat/DeafCall';
import { IncomingCall } from '@/components/chat/IncomingCall';
import { Sidebar } from '@/components/Sidebar';
import { toChat, type ChatRow, type MessageRow } from '@/lib/chat';
import { useAppStore } from '@/store';
import { useChatStore } from '@/store/chat';
import { answer, chatRow, ME, member, messageRow, overviewRow, signedIn } from './rows';

let requests: string[];
let messages: MessageRow[];
let made: ChatRow;
let refuse: string | null;

const people = overviewRow().people;
const show = (chats: ChatRow[], more = {}) =>
  act(() => useChatStore.getState().setOverview({ available: true, calls: true, canStart: true, maxFile: 1000, secureUrl: 'https://pc.example', pushKey: '', people, chats: chats.map(toChat), ...more }));
const button = (name: string | RegExp) => screen.getByRole('button', { name });

beforeEach(() => {
  requests = [];
  messages = [];
  made = chatRow();
  refuse = null;
  window.confirm = () => true;
  Object.defineProperty(navigator, 'mediaDevices', { value: { getUserMedia: () => undefined }, configurable: true }); // as over https
  useAppStore.setState({ auth: signedIn(), notifications: [], activeView: 'chat', meetingId: null, meetingCall: null, meetingSmall: false });
  useChatStore.getState().reset();
  useChatStore.setState({ live: true });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace('/api/control-plane/chat', '');
    const method = init?.method ?? 'GET';
    requests.push(`${method} ${path} ${init?.body ?? ''}`.trim());
    if (refuse && path.includes(refuse)) return answer({ code: 'call_over' }, 410);
    if (method === 'GET') return answer({ messages, more: false });
    if (path === '/chats') return answer({ chat: made });
    if (path.endsWith('/call') || path.endsWith('/answer')) return answer({ meeting: 'abc-defg-hij' });
    if (path.endsWith('/messages')) return answer({ message: messageRow(50, ME, JSON.parse(String(init?.body)).text) }, 201);
    if (method === 'PUT' && path.startsWith('/messages/')) return answer({ message: messageRow(2, ME, 'yeni hâli', { edited_at: '2026-12-26T09:05:00Z' }) });
    return Promise.resolve({ ok: true, status: 204 } as Response);
  }) as unknown as typeof fetch;
});

test('somebody new is found among the people, and written to', async () => {
  render(<ChatPage />);
  show([]);
  fireEvent.change(screen.getByRole('searchbox'), { target: { value: 'ış' } });
  expect(screen.queryByRole('button', { name: 'Ayşe: yaz' })).toBeNull();
  fireEvent.change(screen.getByRole('searchbox'), { target: { value: '' } });
  fireEvent.click(button('Ayşe: yaz'));
  const field = await screen.findByLabelText('Mesaj yazın');
  fireEvent.change(field, { target: { value: 'Merhaba' } });
  fireEvent.keyDown(field, { key: 'Enter' });
  expect(await within(screen.getByRole('log')).findByText('Merhaba')).toBeInTheDocument();
  expect(field).toHaveValue('');
  expect(requests).toContain('POST /chats {"person":"u2"}');
  expect(requests).toContain('POST /chats/c1/messages {"text":"Merhaba","files":[]}');
});

test('an open conversation is read, and says who has seen what', async () => {
  messages = [messageRow(1, 'u2', 'Bak: https://a.example/x.'), messageRow(2, ME, 'Gördüm')];
  render(<ChatPage />);
  show([chatRow({ unread: 1, last: messages[1], members: [member(ME, 'Ali'), member('u2', 'Ayşe', { read: 2, online: true })] })]);
  fireEvent.click(button(/^Ayşe|Ayşe.*Siz: Gördüm/));
  expect(await screen.findByRole('link', { name: 'https://a.example/x' })).toBeInTheDocument();
  await waitFor(() => expect(requests).toContain('PUT /chats/c1/read {"message":2}'));
  expect(screen.getByText('Görüldü')).toBeInTheDocument();
  expect(screen.getByText('Çevrim içi')).toBeInTheDocument();
});

test('nothing is read under a meeting that covers the page', async () => {
  messages = [messageRow(1, 'u2', 'bir')];
  useAppStore.setState({ meetingId: 'm', meetingSmall: false });
  render(<ChatPage />);
  show([chatRow({ unread: 1, last: messages[0] })]);
  act(() => useChatStore.getState().open('c1'));
  await within(screen.getByRole('log')).findByText('bir');
  expect(requests.some((r) => r.includes('/read'))).toBe(false);
  act(() => useAppStore.getState().setMeetingSmall(true));
  await waitFor(() => expect(requests).toContain('PUT /chats/c1/read {"message":1}'));
});

test('one changes and deletes only what one wrote', async () => {
  messages = [messageRow(1, 'u2', 'onun'), messageRow(2, ME, 'benim')];
  render(<ChatPage />);
  show([chatRow({ last: messages[1] })]);
  act(() => useChatStore.getState().open('c1'));
  await within(screen.getByRole('log')).findByText('benim');
  fireEvent.click(button('Mesajı düzenle')); // there is only one
  const field = screen.getByLabelText('Mesajın yeni hâli');
  expect(field).toHaveValue('benim');
  fireEvent.change(field, { target: { value: 'yeni hâli' } });
  fireEvent.keyDown(field, { key: 'Enter' });
  expect(await within(screen.getByRole('log')).findByText('yeni hâli')).toBeInTheDocument();
  expect(screen.getByText(/düzenlendi/)).toBeInTheDocument();
  fireEvent.click(button('Mesajı sil'));
  expect(await within(screen.getByRole('log')).findByText('Mesaj silindi')).toBeInTheDocument();
  expect(requests.slice(-2)).toEqual(['PUT /messages/2 {"text":"yeni hâli"}', 'DELETE /messages/2']);
});

test('a group is founded, and its founder may take people out', async () => {
  made = chatRow({ id: 'g1', group: true, title: 'Proje', members: [member(ME, 'Ali'), member('u2', 'Ayşe'), member('u3', 'Işık', { guest: true })] });
  render(<ChatPage />);
  show([]);
  fireEvent.click(button('Yeni grup'));
  const dialog = screen.getByRole('dialog', { name: 'Yeni grup' });
  expect(within(dialog).getByRole('button', { name: 'Grubu kur' })).toBeDisabled();
  fireEvent.change(within(dialog).getByLabelText('Grubun adı'), { target: { value: 'Proje' } });
  fireEvent.click(within(dialog).getByRole('checkbox', { name: /Ayşe/ }));
  fireEvent.click(within(dialog).getByRole('checkbox', { name: /Işık/ }));
  fireEvent.click(within(dialog).getByRole('button', { name: 'Grubu kur' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Grup bilgileri' }));
  fireEvent.click(button('Ayşe: gruptan çıkar'));
  await waitFor(() => expect(requests).toContain('DELETE /chats/g1/people/u2'));
  expect(requests).toContain('POST /chats {"title":"Proje","people":["u2","u3"]}');
});

test('an account for meetings only answers: no people, no groups', async () => {
  useAppStore.setState({ auth: signedIn('meeting') });
  render(<ChatPage />);
  render(<Sidebar />);
  const group = chatRow({ group: true, title: 'Proje', created_by: 'u2', unread: 3, last: messageRow(3, 'u2', 'Selam') });
  show([group], { canStart: false, people: [] });
  expect(screen.queryByRole('tab')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Yeni grup' })).toBeNull();
  expect(within(screen.getByRole('navigation')).getAllByRole('button').map((b) => b.textContent)).toEqual(['Sohbet3', 'Toplantılar', 'Kayıtlar']);
  act(() => useChatStore.getState().open('c1'));
  fireEvent.click(await screen.findByRole('button', { name: 'Grup bilgileri' }));
  const dialog = screen.getByRole('dialog', { name: 'Grup bilgileri' });
  expect(within(dialog).queryByLabelText('Grubun adı')).toBeNull();
  expect(within(dialog).queryByRole('button', { name: /çıkar$/ })).toBeNull();
  expect(within(dialog).queryByRole('button', { name: 'Kişi ekle' })).toBeNull();
  expect(within(dialog).getByRole('button', { name: 'Gruptan ayrıl' })).toBeInTheDocument();
});

test('a deleted account can be read but not written to or called', async () => {
  messages = [messageRow(1, 'u2', 'Hoşça kal')];
  render(<ChatPage />);
  show([chatRow({ last: messages[0], members: [member(ME, 'Ali'), member('u2', 'Ayşe', { gone: true })] })]);
  act(() => useChatStore.getState().open('c1'));
  expect(await screen.findByText('Bu kişinin hesabı silinmiş; artık yazılamaz.')).toBeInTheDocument();
  expect(screen.queryByLabelText('Mesaj yazın')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Sesli ara' })).toBeNull();
});

test('calling opens the meeting it is in', async () => {
  render(<ChatPage />);
  show([chatRow({ last: messageRow(1, 'u2', 'x') })]);
  act(() => useChatStore.getState().open('c1'));
  fireEvent.click(button('Görüntülü ara'));
  await waitFor(() => expect(useAppStore.getState()).toMatchObject({ meetingId: 'abc-defg-hij', meetingCall: { chatId: 'c1', video: true } }));
  expect(requests).toContain('POST /chats/c1/call {"video":true}');
});

describe('a call that comes in', () => {
  const ringing = (rings = true) => chatRow({ call: { meeting: 'abc-defg-hij', by: 'u2', by_name: 'Ayşe', video: true, state: 'ringing', rings } });
  test('is answered with or without the camera', async () => {
    render(<IncomingCall />);
    show([ringing(false)]);
    expect(screen.queryByRole('alertdialog')).toBeNull(); // on another device
    show([ringing()]);
    expect(screen.getByRole('alertdialog', { name: 'Ayşe arıyor' })).toHaveTextContent('görüntülü arıyor');
    fireEvent.click(button('Sesli yanıtla'));
    await waitFor(() => expect(useAppStore.getState().meetingCall).toEqual({ chatId: 'c1', video: false }));
  });

  test('is declined', async () => {
    render(<IncomingCall />);
    show([ringing()]);
    fireEvent.click(button('Reddet'));
    await waitFor(() => expect(requests).toEqual(['POST /chats/c1/call/decline']));
    expect(useAppStore.getState().meetingId).toBeNull();
  });

  test('may be over by the time somebody answers', async () => {
    refuse = '/answer';
    render(<IncomingCall />);
    show([ringing()]);
    fireEvent.click(button('Görüntülü'));
    await waitFor(() => expect(useAppStore.getState().notifications[0]?.message).toBe('Arama bitmiş.'));
    expect(useAppStore.getState().meetingId).toBeNull();
  });

  test('without https says that one will not be heard', () => {
    Object.defineProperty(navigator, 'mediaDevices', { value: undefined, configurable: true });
    render(<IncomingCall />);
    show([ringing()]);
    expect(screen.getByRole('alertdialog')).toHaveTextContent('sizi duymazlar');
    expect(screen.queryByRole('button', { name: 'Görüntülü' })).toBeNull();
    expect(button('Dinle')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Güvenli adresi aç' })).toHaveAttribute('href', 'https://pc.example');
  });

  test('without https a call starts only when listening is enough', async () => {
    Object.defineProperty(navigator, 'mediaDevices', { value: undefined, configurable: true });
    render(
      <>
        <ChatPage />
        <DeafCall />
      </>,
    );
    show([chatRow()]);
    act(() => useChatStore.getState().open('c1'));
    fireEvent.click(button('Sesli ara'));
    const ask = within(screen.getByRole('dialog', { name: 'Bu adreste sizi duyamazlar' }));
    expect(ask.getByRole('link', { name: 'Güvenli adresi aç' })).toHaveAttribute('href', 'https://pc.example');
    expect(requests.filter((r) => r.includes('/call'))).toEqual([]);
    fireEvent.click(ask.getByRole('button', { name: 'Yalnız dinle' }));
    await waitFor(() => expect(useAppStore.getState().meetingId).toBe('abc-defg-hij'));
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});
