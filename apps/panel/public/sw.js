// Shows calls and messages while the panel is closed (docs/adr/020-bildirimler.md).
// It has no part in loading the panel: there is no 'fetch' here, on purpose.

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()));

self.addEventListener('push', (event) => {
  // Safari reads the message itself, and shows it if nothing is shown here.
  const notice = event.notification ?? event.data?.json().notification;
  if (notice) event.waitUntil(show(notice));
});

async function show({ title, body, lang, tag, silent, data }) {
  if (Number.isInteger(data?.unread)) {
    await self.navigator.setAppBadge?.(data.unread).catch(() => undefined);
  }
  // iPhones keep an older one with the same tag beside the new one (bugs.webkit.org/258922).
  const before = await self.registration.getNotifications({ tag }).catch(() => []);
  before.forEach((old) => old.close());
  await self.registration.showNotification(title, {
    body,
    lang,
    tag,
    silent: !!silent,
    renotify: !silent, // a call sounds every time
    data,
    icon: '/icon-192.png',
  });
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
