// Notifications while the panel is closed (docs/adr/020-bildirimler.md): the
// browser subscribes with whoever makes it, the control plane sends there, and
// public/sw.js shows what comes.

import { getValidAccessToken } from '@/lib/auth';
import { inDesktopWindow } from '@/lib/desktop';
import { useAppStore } from '@/store';
import { usePushStore } from '@/store/push';

const API_BASE = '/api/control-plane';

/** The query parameter that opens a conversation: <panel>/?sohbet=<id> */
export const CHAT_PARAM = 'sohbet';

/** How many seconds a trial may take from the server to this device. */
const TRIAL_WAIT = 15;

/** What somebody wants on this device, kept in the browser. */
const WISH = 'uzek-push';
interface Wish {
  user: string;
  device: string;
  text: boolean;
}

const userAgent = () => (typeof navigator === 'undefined' ? '' : navigator.userAgent);
/** An iPhone or iPad; the latter calls itself a Mac. */
const isApplePhone = () => /iPhone|iPad|iPod/.test(userAgent()) || (/Macintosh/.test(userAgent()) && navigator.maxTouchPoints > 1);
const isPhone = () => isApplePhone() || /Android|Mobile/.test(userAgent());

/**
 * Whether this browser can get notifications: 'yes', or why not. 'program': the
 * program's window tells by itself. 'install': iPhones give them only to a page
 * that was put on the home screen.
 */
export type PushPlace = 'yes' | 'program' | 'insecure' | 'install' | 'unsupported';

export function pushPlace(): PushPlace {
  if (inDesktopWindow()) return 'program';
  if (!window.isSecureContext) return 'insecure';
  if (isApplePhone() && !(navigator as { standalone?: boolean }).standalone) return 'install';
  return 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window ? 'yes' : 'unsupported';
}

/** The page tells its user what comes, now: it is looked at, or can speak up from behind. Phones let no page do that. */
export const pageTells = () =>
  !document.hidden || inDesktopWindow() || (!isPhone() && typeof Notification !== 'undefined' && Notification.permission === 'granted');

export class PushError extends Error {}
class Unreachable extends PushError {}

const MESSAGES: Record<string, string> = {
  unknown_service: 'Bu tarayıcının bildirim hizmeti desteklenmiyor. Chrome, Edge, Firefox ya da Safari kullanın.',
  no_device: 'Bu cihazın kaydı düşmüş. Bildirimleri kapatıp yeniden açın.',
  too_often: 'Çok sık denediniz; bir dakika bekleyin.',
  push_unreachable: 'Sunucu, tarayıcının bildirim hizmetine ulaşamadı. İnternet çıkışını yöneticiniz denetlemeli.',
};

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const token = await getValidAccessToken();
  if (!token) throw new PushError('Oturum kapalı.');
  let res: Response;
  try {
    res = await fetch(`${API_BASE}/push${path}`, {
      method,
      headers: { Authorization: `Bearer ${token}`, ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    throw new Unreachable('Sunucuya ulaşılamadı.');
  }
  const answer = res.status === 204 ? null : await res.json().catch(() => null);
  if (res.ok) return answer as T;
  const { code = '', error = '' } = (answer ?? {}) as { code?: string; error?: string };
  throw new PushError(code === 'push_refused' ? `Bildirim hizmeti kabul etmedi: ${error}` : MESSAGES[code] ?? `Sunucu ${res.status} döndü.`);
}

function wish(): Wish | null {
  try {
    return JSON.parse(localStorage.getItem(WISH) ?? 'null') as Wish | null;
  } catch {
    return null;
  }
}

function keep(next: Wish | null) {
  if (next) localStorage.setItem(WISH, JSON.stringify(next));
  else localStorage.removeItem(WISH);
  usePushStore.setState({ device: next?.device ?? '', text: next?.text ?? false });
}

const me = () => useAppStore.getState().auth.user?.id ?? '';
const registration = async () => ('serviceWorker' in navigator ? navigator.serviceWorker.getRegistration('/') : undefined);

function fromBase64Url(s: string): Uint8Array<ArrayBuffer> {
  const plain = atob(s.replace(/-/g, '+').replace(/_/g, '/'));
  return Uint8Array.from(plain, (c) => c.charCodeAt(0));
}

/** Subscribes, or shows the server the subscription there is. */
async function subscribe(serverKey: string, text: boolean): Promise<void> {
  const user = me();
  const worker = await navigator.serviceWorker.register('/sw.js', { scope: '/', updateViaCache: 'none' });
  await navigator.serviceWorker.ready;
  const key = fromBase64Url(serverKey);
  let subscription = await worker.pushManager.getSubscription();
  const theirs = subscription?.options.applicationServerKey;
  if (subscription && (!theirs || String(new Uint8Array(theirs)) !== String(key))) {
    await subscription.unsubscribe(); // of a server that lost its data
    subscription = null;
  }
  subscription ??= await worker.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
  const { id } = await request<{ id: string }>('PUT', '/device', { subscription: subscription.toJSON(), text });
  if (me() === user) keep({ user, device: id, text });
}

/** Turns notifications on, or changes what they show. Browsers ask the person only right after a tap. */
export async function turnOnPush(serverKey: string, text: boolean): Promise<void> {
  if ((await Notification.requestPermission()) !== 'granted') throw new PushError('Tarayıcı bildirime izin vermedi.');
  try {
    await subscribe(serverKey, text);
  } catch (error) {
    if (error instanceof PushError) throw error;
    throw new PushError(`Tarayıcı bildirimleri açamadı: ${error instanceof Error ? error.message : String(error)}`);
  }
}

/** Turns them off. Nobody has to answer for that: a subscription that ended is found out when something is sent. */
export async function turnOffPush(): Promise<void> {
  const { device } = usePushStore.getState();
  keep(null);
  const worker = await registration();
  await Promise.allSettled([
    device && request('DELETE', `/devices/${encodeURIComponent(device)}`),
    worker?.pushManager?.getSubscription().then((s) => s?.unsubscribe()),
    clearShown(() => true),
  ]);
}

/** For whoever signs out: gives the browser a moment to turn them off. */
export const leavePush = () =>
  wish() ? Promise.race([turnOffPush(), new Promise((resolve) => setTimeout(resolve, 2_000))]) : Promise.resolve();

/** When a trial last got to this device, as public/sw.js noted it. */
async function trialCame(): Promise<number> {
  const note = await (await window.caches?.open('uzek-push'))?.match('/trial');
  return note ? Number(await note.text()) : 0;
}

/** Sends a notification to this device in some seconds, and tells whether it got here. */
export async function tryPush(): Promise<boolean> {
  const since = Date.now();
  let lost: Unreachable | null = null;
  try {
    await request<null>('POST', `/devices/${encodeURIComponent(usePushStore.getState().device)}/try`);
  } catch (error) {
    if (!(error instanceof Unreachable)) throw error;
    lost = error; // a phone that is locked meanwhile drops the request; the server sends all the same
  }
  for (let second = 0; second < TRIAL_WAIT; second++) {
    if ((await trialCame()) >= since) return true;
    await new Promise((resolve) => setTimeout(resolve, 1_000));
  }
  if (lost) throw lost;
  return false;
}

/**
 * Keeps up what somebody turned on: phones let subscriptions lapse, and the
 * server forgets them when the password changes. For every time the panel
 * connects. serverKey is '' on a server without notifications.
 */
export async function keepUpPush(serverKey: string): Promise<void> {
  const wanted = wish();
  if (!wanted) return;
  if (wanted.user !== me()) return turnOffPush(); // it was somebody else's
  if (!serverKey || pushPlace() !== 'yes') return usePushStore.setState({ device: '' });
  if (Notification.permission !== 'granted') return keep(null); // taken back in the browser's settings
  keep(wanted); // as far as is known
  try {
    await subscribe(serverKey, wanted.text);
  } catch (error) {
    console.warn('Notifications were not renewed', error);
  }
}

/** Takes away notifications that are done with. */
export async function clearShown(done: (tag: string) => boolean): Promise<void> {
  const shown = (await (await registration())?.getNotifications?.()) ?? [];
  shown.filter((n) => done(n.tag)).forEach((n) => n.close());
}

/** The number on the panel's icon. */
export function showBadge(unread: number): void {
  const { setAppBadge, clearAppBadge } = navigator as Partial<Navigator>;
  void (unread > 0 ? setAppBadge?.call(navigator, unread) : clearAppBadge?.call(navigator))?.catch(() => undefined);
}

/** Calls `open` with a conversation when a notification about it was tapped, until the returned function is called. */
export function onPushOpened(open: (chat: string) => void): () => void {
  const workers = typeof navigator === 'undefined' ? undefined : navigator.serviceWorker;
  const listener = ({ data }: MessageEvent) => {
    const { type, path } = (data ?? {}) as { type?: string; path?: string };
    const chat = type === 'open' && path ? new URL(path, window.location.origin).searchParams.get(CHAT_PARAM) : null;
    if (chat) open(chat);
  };
  workers?.addEventListener('message', listener);
  return () => workers?.removeEventListener('message', listener);
}
