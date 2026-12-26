import type { ChatMember, ChatRow, MessageRow } from '@/lib/chat';

// What the control plane answers, for the tests of the conversations.

export const ME = 'u1';

export const token = `x.${btoa(JSON.stringify({ exp: Math.floor(Date.now() / 1000) + 3600 }))}.y`;
export const signedIn = (role = 'admin') => ({
  authenticated: true,
  token,
  refreshToken: 'r',
  user: { id: ME, email: 'ali@b.c', name: 'Ali', role, twoFactorEnabled: false, createdAt: '' } as never,
});

export const member = (id: string, name: string, more: Partial<ChatMember> = {}): ChatMember => ({ id, name, email: `${name.toLowerCase()}@b.c`, guest: false, online: false, gone: false, read: 0, ...more });

export const messageRow = (id: number, user: string, text: string, more: Partial<MessageRow> = {}): MessageRow => ({
  id,
  chat_id: 'c1',
  user_id: user,
  name: user === ME ? 'Ali' : 'Ayşe',
  text,
  sent_at: new Date(Date.UTC(2026, 11, 26, 9, 0, id)).toISOString(),
  ...more,
});

export const chatRow = (more: Partial<ChatRow> = {}): ChatRow => ({
  id: 'c1',
  group: false,
  title: '',
  created_by: ME,
  created_at: '2026-12-26T08:00:00Z',
  members: [member(ME, 'Ali'), member('u2', 'Ayşe', { online: true })],
  last: null,
  unread: 0,
  call: null,
  ...more,
});

export const overviewRow = (more: Record<string, unknown> = {}) => ({
  available: true,
  calls: true,
  can_start: true,
  max_file: 1000,
  secure_url: 'https://pc.example',
  people: [
    { id: 'u2', name: 'Ayşe', email: 'ayse@b.c', guest: false, online: true },
    { id: 'u3', name: 'Işık', email: 'isik@b.c', guest: true, online: false },
  ],
  chats: [] as ChatRow[],
  ...more,
});

export const answer = (body: unknown, status = 200) => Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response);
