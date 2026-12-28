/** @jest-environment node */
import { readFileSync } from 'fs';
import path from 'path';
import vm from 'vm';

// public/sw.js as the browser runs it.

type Event = Record<string, unknown> & { waitUntil: (p: Promise<unknown>) => void };
interface Shown {
  title: string;
  options: Record<string, unknown>;
  closed: boolean;
  close: () => void;
}

function start(pages: { url: string; visibilityState: string }[] = []) {
  const listeners: Record<string, (e: Event) => void> = {};
  const shown: Shown[] = [];
  const done: string[] = [];
  const notes: Record<string, string> = {};
  const clients = pages.map((p) => ({ ...p, focus: async () => void done.push(`focus ${p.url}`), postMessage: (m: unknown) => void done.push(`tell ${p.url} ${JSON.stringify(m)}`) }));
  const self = {
    caches: { open: async () => ({ put: async (key: string, note: { text: string }) => void (notes[key] = note.text) }) },
    addEventListener: (type: string, listener: (e: Event) => void) => void (listeners[type] = listener),
    navigator: { setAppBadge: async (n: number) => void done.push(`badge ${n}`) } as { setAppBadge?: unknown },
    clients: { matchAll: async () => clients, openWindow: async (to: string) => void done.push(`open ${to}`) },
    registration: {
      getNotifications: async ({ tag }: { tag: string }) => shown.filter((n) => n.options.tag === tag && !n.closed),
      showNotification: async (title: string, options: Record<string, unknown>) => {
        const n: Shown = { title, options, closed: false, close: () => void (n.closed = true) };
        shown.push(n);
      },
    },
  };
  class Response {
    constructor(public text: string) {}
  }
  vm.runInNewContext(readFileSync(path.join(__dirname, '../../../public/sw.js'), 'utf8'), { self, URL, setTimeout, Response });
  const fire = async (type: string, event: Record<string, unknown>) => {
    const waits: Promise<unknown>[] = [];
    listeners[type]({ ...event, waitUntil: (p) => void waits.push(p) });
    await Promise.all(waits);
    return waits.length;
  };
  return { listeners, shown, done, notes, fire, self };
}

/**
 * A push as Safari 18.4 and later hand it over (WebKit's ServiceWorkerThread,
 * ServiceWorkerRegistration and WorkerNavigator.cpp): what is shown replaces what
 * Safari would show. Returns the body that the phone shows, null for nothing.
 */
async function safari({ self, shown, done, fire }: ReturnType<typeof start>, proposed: ReturnType<typeof notice>) {
  const { showNotification } = self.registration;
  self.registration.showNotification = async (title, options) => {
    if (!options.navigate) throw new TypeError('did not include NotificationOptions that specify a valid defaultAction url');
    await showNotification(title, options);
  };
  self.navigator.setAppBadge = (n: number) => {
    done.push(`badge ${n}`);
    return new Promise(() => undefined); // it never answers
  };
  const before = shown.length;
  let stop: NodeJS.Timeout | undefined;
  const inTime = await Promise.race([
    fire('push', { notification: proposed, data: null }).then(
      () => true,
      () => true,
    ),
    new Promise<false>((resolve) => (stop = setTimeout(resolve, 2_000, false))),
  ]);
  clearTimeout(stop);
  self.registration.showNotification = showNotification;
  if (!inTime) return null; // the worker is stopped, and the notification with it
  return shown.length > before ? shown[shown.length - 1].options.body : `Safari: ${proposed.body}`;
}

const notice = (body: string, more = {}) => ({ title: 'Ayşe', body, lang: 'tr', tag: 'call-1', silent: false, navigate: 'https://panel/?sohbet=1', data: { path: '/?sohbet=1', unread: 2 }, ...more });
const chrome = (n: object) => ({ notification: undefined, data: { json: () => ({ web_push: 8030, mutable: true, notification: n }) } });

test('every message shows a notification, one for each tag', async () => {
  const { shown, done, fire, self } = start();
  await fire('push', chrome(notice('Sesli arıyor')));
  await fire('push', chrome(notice('Sesli arıyor')));
  await fire('push', chrome(notice('Cevapsız sesli arama', { silent: true })));
  expect(shown.map((n) => [n.options.body, n.closed])).toEqual([
    ['Sesli arıyor', true],
    ['Sesli arıyor', true],
    ['Cevapsız sesli arama', false],
  ]);
  expect(shown[1].options).toMatchObject({ tag: 'call-1', silent: false, renotify: true, data: { path: '/?sohbet=1' } });
  expect(shown[2].options).toMatchObject({ silent: true, renotify: false });
  expect(done).toEqual(['badge 2', 'badge 2', 'badge 2']);

  delete self.navigator.setAppBadge;
  self.registration.getNotifications = async () => Promise.reject(new Error('no'));
  await fire('push', chrome(notice('yine')));
  expect(shown).toHaveLength(4);
  expect(shown[3].options).not.toHaveProperty('navigate'); // a tap is ours
});

test('an iPhone shows it, whatever Safari leaves unanswered', async () => {
  const phone = start();
  expect(await safari(phone, notice('Sesli arıyor'))).toBe('Sesli arıyor');
  expect(phone.shown[0].options).toMatchObject({ navigate: 'https://panel/?sohbet=1', tag: 'call-1' });
  expect(await safari(phone, notice('Cevapsız sesli arama'))).toBe('Cevapsız sesli arama');
  expect(phone.shown.map((n) => n.closed)).toEqual([true, false]);
  expect(phone.done).toEqual(['badge 2', 'badge 2']);

  phone.self.registration.getNotifications = () => new Promise(() => undefined);
  phone.self.caches.open = () => new Promise(() => undefined);
  expect(await safari(phone, notice('Deneme', { tag: 'trial' }))).toBe('Deneme');
});

test('a trial leaves a note that it came', async () => {
  const { fire, notes } = start();
  await fire('push', chrome(notice('Sesli arıyor')));
  expect(notes).toEqual({});
  await fire('push', chrome(notice('Deneme', { tag: 'trial' })));
  expect(Date.now() - Number(notes['/trial'])).toBeLessThan(1_000);
});

test('a tap goes to the panel that is open and does not load it anew', async () => {
  const notification = { close: () => undefined, data: { path: '/?sohbet=1' } };
  const none = start([{ url: 'https://panel/misafir?t=x', visibilityState: 'visible' }]);
  await none.fire('notificationclick', { notification });
  expect(none.done).toEqual(['open /?sohbet=1']);

  const two = start([
    { url: 'https://panel/', visibilityState: 'hidden' },
    { url: 'https://panel/?toplanti=abc', visibilityState: 'visible' },
  ]);
  await two.fire('notificationclick', { notification });
  expect(two.done).toEqual(['focus https://panel/?toplanti=abc', 'tell https://panel/?toplanti=abc {"type":"open","path":"/?sohbet=1"}']);
});

test('it keeps out of loading the panel', () => {
  expect(Object.keys(start().listeners).sort()).toEqual(['activate', 'install', 'notificationclick', 'push']);
});
