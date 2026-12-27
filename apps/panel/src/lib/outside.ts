import { inDesktopWindow } from '@/lib/desktop';

/** Nobody is looking at the panel. The program's window can also be behind another one. */
const unseen = () => document.hidden || (inDesktopWindow() && !document.hasFocus());

/** Tells about something beside the clock or on the lock screen, if nobody sees the page. A new one with the same tag replaces the last. */
export function notifyOutside(tag: string, title: string, body: string, open: () => void) {
  if (!unseen() || typeof Notification === 'undefined' || Notification.permission !== 'granted') return;
  try {
    const shown = new Notification(title, { body, tag, icon: '/icon-192.png' });
    shown.onclick = () => {
      window.focus();
      open();
      shown.close();
    };
  } catch {
    // Chrome on Android only lets service workers do this.
  }
}
