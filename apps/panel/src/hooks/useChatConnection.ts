'use client';

import { useEffect, useRef } from 'react';
import { getValidAccessToken } from '@/lib/auth';
import { ChatError, chatName, fetchChats, forgetFileUrls, messagePreview, toChat, toMessage, type Chat, type ChatPerson, type ChatRow, type Message, type MessageRow } from '@/lib/chat';
import { controlPlaneSocketUrl } from '@/lib/controlPlane';
import { inDesktopWindow } from '@/lib/desktop';
import { notifyOutside } from '@/lib/outside';
import { CHAT_PARAM, clearShown, keepUpPush, onPushOpened, pageTells, showBadge } from '@/lib/push';
import { useAppStore } from '@/store';
import { chatOf, problemOf, unreadCount, useChatStore } from '@/store/chat';
import { usePushStore } from '@/store/push';

/** The server says something at least every 25 s; after this much silence the connection is dead. */
const SILENCE_MS = 60_000;
/** A page that comes back after this much silence does not wait to find out. */
const DOUBT_MS = 30_000;
/** How long the server may take to say that it hears a page that came back. */
const ANSWER_MS = 3_000;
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

/** Says that a message came, unless it is being read anyway. */
export function announce(chat: Chat, message: Message) {
  const app = useAppStore.getState();
  const me = app.auth.user?.id;
  const name = chatName(chat, me);
  const outside = (text: string) => notifyOutside(toastKey(chat.id), name, text, () => openChat(chat.id));
  if (message.call) {
    // The page itself shows a call and rings (IncomingCall), and so does the program's window.
    if (chat.call?.rings && !inDesktopWindow()) outside(`${chat.call.byName} arıyor`);
    return;
  }
  if (message.userId === me || message.event) return;
  const text = `${chat.group ? `${message.name}: ` : ''}${messagePreview(message, me)}`;
  outside(text);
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
  | { type: 'presence'; user_id: string; online: boolean }
  | { type: 'people'; people: ChatPerson[] };

function apply(update: Update) {
  const store = useChatStore.getState();
  if (update.type === 'gone') store.dropChat(update.chat_id);
  else if (update.type === 'presence') store.setOnline(update.user_id, update.online);
  else if (update.type === 'people') store.setPeople(update.people);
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
  let current: { heard: number; lost: () => void; send: (message: unknown) => void } | null = null;
  let failures = 0;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let stopped = false;

  const retry = async () => {
    // Something on the way to the server may not let the socket through. Then
    // the page is at least right after every attempt.
    const available = await load();
    if (!stopped) timer = setTimeout(() => void open(), available ? Math.min(RETRY_MAX_MS, RETRY_MS * 2 ** failures++) : RETRY_UNAVAILABLE_MS);
  };

  // Where the page itself tells what comes, the server sends no notification. It answers, if it knows of them.
  const sayWhere = () => current?.send({ here: pageTells(), device: usePushStore.getState().device });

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
      send: (message: unknown) => {
        if (ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(message));
      },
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
      sayWhere();
      forgetFileUrls();
      await load();
      if (current !== me) return;
      void keepUpPush(useChatStore.getState().overview?.pushKey ?? '');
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
    sayWhere();
    if (document.visibilityState !== 'visible') return;
    if (current) {
      const asked = Date.now();
      const doubted = current;
      const renew = () => {
        if (current !== doubted) return;
        failures = 0;
        doubted.lost();
      };
      if (asked - doubted.heard >= DOUBT_MS) renew();
      // Whoever comes back because it rings should not have to wait.
      else if (useChatStore.getState().overview?.pushKey) setTimeout(() => doubted.heard < asked && renew(), ANSWER_MS);
    } else if (failures > 1) {
      failures = 0;
      void open();
    }
  };
  document.addEventListener('visibilitychange', back);
  window.addEventListener('online', back);
  const forgetDevice = usePushStore.subscribe(sayWhere);
  void open();

  return () => {
    stopped = true;
    forgetDevice();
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

  // The browser's tab says how much is unread, and so does the icon on a home screen.
  const unread = useChatStore(unreadCount);
  const known = useChatStore((s) => !!s.overview);
  useEffect(() => {
    const title = document.title.replace(/^\(\d+\) /, '');
    document.title = unread > 0 ? `(${unread}) ${title}` : title;
    if (known) showBadge(unread);
  }, [unread, known]);

  // Notifications about what has been read, or stands on the page, go away.
  const chats = useChatStore((s) => s.overview?.chats);
  useEffect(() => {
    const clear = () => {
      if (!chats || document.hidden) return;
      const news = new Set(chats.filter((c) => c.unread > 0).flatMap((c) => [`chat-${c.id}`, `call-${c.id}`]));
      void clearShown((tag) => /^(chat|call)-/.test(tag) && !news.has(tag));
    };
    clear();
    document.addEventListener('visibilitychange', clear);
    return () => document.removeEventListener('visibilitychange', clear);
  }, [chats]);

  // A tap on one opens its conversation, in this page or with its address.
  const wanted = useRef('');
  useEffect(() => {
    const show = () => {
      const id = wanted.current;
      if (!chatOf(useChatStore.getState(), id)) return;
      wanted.current = ''; // first: opening it changes the store, which asks again
      openChat(id);
    };
    const url = new URL(window.location.href);
    const asked = url.searchParams.get(CHAT_PARAM);
    if (asked) {
      wanted.current = asked;
      url.searchParams.delete(CHAT_PARAM);
      window.history.replaceState(window.history.state, '', url);
    }
    const stopStore = useChatStore.subscribe(show);
    const stopTaps = onPushOpened((chat) => {
      wanted.current = chat;
      show();
    });
    return () => {
      stopStore();
      stopTaps();
    };
  }, []);
}
