'use client';

import { useEffect } from 'react';
import { getValidAccessToken } from '@/lib/auth';
import { ChatError, chatName, fetchChats, forgetFileUrls, messagePreview, toChat, toMessage, type Chat, type ChatRow, type Message, type MessageRow } from '@/lib/chat';
import { controlPlaneSocketUrl } from '@/lib/controlPlane';
import { useAppStore } from '@/store';
import { problemOf, unreadCount, useChatStore } from '@/store/chat';

/** The server says something at least every 25 s; after this much silence the connection is dead. */
const SILENCE_MS = 60_000;
/** A page that comes back after this much silence does not wait to find out. */
const DOUBT_MS = 30_000;
const RETRY_MS = 1_000;
const RETRY_MAX_MS = 15_000;
/** How often to look whether the server has learned about conversations. */
const RETRY_UNAVAILABLE_MS = 60_000;
/** How long a new message stands in the corner. */
const TOAST_MS = 10_000;

const TOAST = 'chat-';
const toastKey = (chat: string) => TOAST + chat;

/** Shows a conversation, wherever in the panel somebody is. */
export function openChat(id: string) {
  const app = useAppStore.getState();
  app.setActiveView('chat');
  app.setMeetingSmall(true); // an open meeting goes to the corner
  useChatStore.getState().open(id);
}

/** Takes away what stands in the corner about new messages: all of it, or about one conversation. */
export function dismissToasts(chat = '') {
  const { notifications, removeNotification } = useAppStore.getState();
  notifications.filter((n) => n.key?.startsWith(toastKey(chat))).forEach((n) => removeNotification(n.id));
}

/** The browser's own notification, for a panel that is in the background. */
function notifyOutside(chat: Chat, title: string, body: string) {
  if (!document.hidden || typeof Notification === 'undefined' || Notification.permission !== 'granted') return;
  try {
    const shown = new Notification(title, { body, tag: toastKey(chat.id), icon: '/icon-192.png' });
    shown.onclick = () => {
      window.focus();
      openChat(chat.id);
      shown.close();
    };
  } catch {
    // Chrome on Android only lets service workers do this.
  }
}

/** Says that a message came, unless it is being read anyway. */
export function announce(chat: Chat, message: Message) {
  const app = useAppStore.getState();
  const me = app.auth.user?.id;
  const name = chatName(chat, me);
  if (message.call) {
    // The page itself shows a call and rings (IncomingCall).
    if (chat.call?.rings) notifyOutside(chat, name, `${chat.call.byName} arıyor`);
    return;
  }
  if (message.userId === me || message.event) return;
  const text = `${chat.group ? `${message.name}: ` : ''}${messagePreview(message, me)}`;
  notifyOutside(chat, name, text);
  // The page with the conversations shows it, and so does a call's own window.
  const listShown = app.activeView === 'chat' && (!app.meetingId || app.meetingSmall);
  if (listShown || app.meetingCall?.chatId === chat.id) return;
  app.addNotification({ type: 'info', title: name, message: text.length > 200 ? `${text.slice(0, 200)}…` : text, key: toastKey(chat.id), action: { label: 'Aç', onClick: () => openChat(chat.id) } });
  const shown = useAppStore.getState().notifications[0]?.id;
  setTimeout(() => useAppStore.getState().removeNotification(shown), TOAST_MS);
}

type Update =
  | { type: 'ready' | 'ping' }
  | { type: 'chat'; chat: ChatRow; message?: MessageRow }
  | { type: 'gone'; chat_id: string }
  | { type: 'presence'; user_id: string; online: boolean };

function apply(update: Update) {
  const store = useChatStore.getState();
  if (update.type === 'gone') store.dropChat(update.chat_id);
  else if (update.type === 'presence') store.setOnline(update.user_id, update.online);
  else if (update.type === 'chat') {
    const chat = toChat(update.chat);
    const message = update.message && toMessage(update.message);
    const before = store.overview?.chats.find((c) => c.id === chat.id);
    store.putChat(chat, message);
    if (message && message.id > (before?.last?.id ?? 0) && chat.last?.id === message.id) announce(chat, message);
    if (chat.unread === 0) dismissToasts(chat.id);
  }
}

/** Reads everything; false if the server has no conversations. */
async function load(): Promise<boolean> {
  const user = useAppStore.getState().auth.user?.id;
  const stillThere = () => useAppStore.getState().auth.user?.id === user;
  try {
    const overview = await fetchChats();
    if (!stillThere()) return false;
    const store = useChatStore.getState();
    store.setOverview(overview);
    if (store.openId && overview.chats.some((c) => c.id === store.openId)) await store.load(store.openId);
    return overview.available;
  } catch (error) {
    if (stillThere()) useChatStore.setState({ error: problemOf(error) });
    return !(error instanceof ChatError && error.code === 'unsupported');
  }
}

/** Keeps the chat store in step with the server until it is told to stop. */
function connect(): () => void {
  let current: { heard: number; lost: () => void } | null = null;
  let failures = 0;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let stopped = false;

  const retry = async () => {
    // Something on the way to the server may not let the socket through. Then
    // the page is at least right after every attempt.
    const available = await load();
    if (!stopped) timer = setTimeout(() => void open(), available ? Math.min(RETRY_MAX_MS, RETRY_MS * 2 ** failures++) : RETRY_UNAVAILABLE_MS);
  };

  const open = async () => {
    clearTimeout(timer);
    const token = await getValidAccessToken();
    if (stopped || current) return;
    if (!token) return void retry();

    const ws = new WebSocket(`${controlPlaneSocketUrl()}/api/v1/chat/live`);
    // What changes while everything is being read comes after it.
    let waiting: Update[] | null = [];
    const me = {
      heard: Date.now(),
      lost: () => {
        if (current !== me) return;
        current = null;
        clearInterval(watch);
        ws.close();
        useChatStore.setState({ live: false });
        if (!stopped) void retry();
      },
    };
    const watch = setInterval(() => {
      if (Date.now() - me.heard > SILENCE_MS) me.lost();
    }, 5_000);
    current = me;

    const ready = async () => {
      forgetFileUrls();
      await load();
      if (current !== me) return;
      failures = 0;
      useChatStore.setState({ live: true });
      waiting?.forEach(apply);
      waiting = null;
    };
    ws.onopen = () => ws.send(JSON.stringify({ token }));
    ws.onclose = me.lost;
    ws.onmessage = (e) => {
      if (current !== me) return;
      me.heard = Date.now();
      const update = JSON.parse(String(e.data)) as Update;
      if (update.type === 'ping') ws.send('pong');
      else if (update.type === 'ready') void ready();
      else if (waiting) waiting.push(update);
      else apply(update);
    };
  };

  // A phone that wakes up finds a connection that only looks alive.
  const back = () => {
    if (document.visibilityState !== 'visible') return;
    if (current) {
      if (Date.now() - current.heard < DOUBT_MS) return;
      failures = 0;
      current.lost();
    } else if (failures > 1) {
      failures = 0;
      void open();
    }
  };
  document.addEventListener('visibilitychange', back);
  window.addEventListener('online', back);
  void open();

  return () => {
    stopped = true;
    clearTimeout(timer);
    document.removeEventListener('visibilitychange', back);
    window.removeEventListener('online', back);
    current?.lost();
  };
}

/** Keeps the conversations up to date while signed in, and tells about new messages. */
export function useChatConnection() {
  const user = useAppStore((s) => (s.auth.authenticated ? s.auth.user?.id : undefined));

  useEffect(() => {
    if (!user) return;
    const stop = connect();
    return () => {
      stop();
      useChatStore.getState().reset();
    };
  }, [user]);

  // The browser's tab says how much is unread.
  const unread = useChatStore(unreadCount);
  useEffect(() => {
    const title = document.title.replace(/^\(\d+\) /, '');
    document.title = unread > 0 ? `(${unread}) ${title}` : title;
  }, [unread]);
}
