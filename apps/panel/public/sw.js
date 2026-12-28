// Shows calls and messages while the panel is closed (docs/adr/020-bildirimler.md).
// It has no part in loading the panel: there is no 'fetch' here, on purpose.

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()));

self.addEventListener('push', (event) => {
  // Newer Safaris read the message themselves and let this replace what they would show.
  const theirs = event.notification;
  const notice = theirs ?? event.data?.json().notification;
  if (notice) event.waitUntil(show(notice, !!theirs));
});

/**
 * An answer, or `instead` if there is none at once. As long as something here
 * waits, Safari shows nothing, and after two seconds it drops the notification.
 */
const soon = (answer, instead) =>
  Promise.race([answer.catch(() => instead), new Promise((resolve) => setTimeout(resolve, 300, instead))]);

async function show({ title, body, lang, tag, silent, navigate, data }, bySafari) {
  // Not waited for: Safari never answers this one while it hands over a notification.
  if (Number.isInteger(data?.unread)) self.navigator.setAppBadge?.(data.unread).catch(() => undefined);
  // iPhones keep an older one with the same tag beside the new one (bugs.webkit.org/258922).
  const before = await soon(self.registration.getNotifications({ tag }), []);
  before.forEach((old) => old.close());
  await self.registration.showNotification(title, {
    body,
    lang,
    tag,
    silent: !!silent,
    renotify: !silent, // a call sounds every time
    data,
    icon: '/icon-192.png',
    // Safari takes none without it, and opens it by itself on a tap. Elsewhere 'notificationclick' does.
    ...(bySafari && { navigate }),
  });
  if (tag === 'trial') await soon(noteTrial());
}

/** Tells the settings page (src/lib/push.ts) that a trial got here, also if the phone does not show it. */
async function noteTrial() {
  const notes = await self.caches.open('uzek-push');
  await notes.put('/trial', new Response(String(Date.now())));
}

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  event.waitUntil(open(event.notification.data?.path ?? '/'));
});

/** Goes to the panel that is there: loading it anew would cut off a call or a remote computer. */
async function open(path) {
  const pages = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
  const panels = pages.filter((page) => new URL(page.url).pathname === '/');
  const panel = panels.find((page) => page.visibilityState === 'visible') ?? panels[0];
  if (!panel) return self.clients.openWindow(path);
  await panel.focus().catch(() => undefined);
  panel.postMessage({ type: 'open', path });
}
