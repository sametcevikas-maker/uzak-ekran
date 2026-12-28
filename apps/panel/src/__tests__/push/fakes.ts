// What a browser that can get notifications has, for the tests.

export const shown: { tag: string; close: () => void }[] = [];
export let subscription: FakeSubscription | null = null;
export const worker = { listeners: [] as ((e: { data: unknown }) => void)[], subscribed: 0 };

export class FakeSubscription {
  options: { applicationServerKey: ArrayBuffer };
  constructor(key: Uint8Array) {
    this.options = { applicationServerKey: new Uint8Array(key).buffer };
  }
  toJSON = () => ({ endpoint: `https://web.push.apple.com/${worker.subscribed}`, keys: { p256dh: 'p', auth: 'a' } });
  unsubscribe = async () => {
    subscription = null;
    return true;
  };
}

const registration = {
  pushManager: {
    getSubscription: async () => subscription,
    subscribe: async ({ applicationServerKey }: { applicationServerKey: Uint8Array }) => {
      worker.subscribed++;
      return (subscription = new FakeSubscription(applicationServerKey));
    },
  },
  getNotifications: async () => shown,
};

let trial = '';
/** Notes that a trial came, as public/sw.js does. */
export const trialCame = (at: number) => void (trial = String(at));

export const permission = { now: 'default', answer: 'granted' };

/** Makes the page one in a browser with this name; `standalone`: opened from an iPhone's home screen. */
export function browser(userAgent: string, { standalone = false, push = true, secure = true } = {}) {
  subscription = null;
  worker.subscribed = 0;
  shown.length = 0;
  trial = '';
  Object.assign(permission, { now: 'default', answer: 'granted' });
  const define = (on: object, name: string, value: unknown) => Object.defineProperty(on, name, { value, configurable: true, writable: true });
  define(navigator, 'userAgent', userAgent);
  define(navigator, 'standalone', standalone);
  define(window, 'isSecureContext', secure);
  define(window, 'caches', { open: async () => ({ match: async () => (trial ? { text: async () => trial } : undefined) }) });
  define(navigator, 'serviceWorker', {
    register: async () => registration,
    getRegistration: async () => registration,
    ready: Promise.resolve(registration),
    addEventListener: (_: string, listener: (e: { data: unknown }) => void) => void worker.listeners.push(listener),
    removeEventListener: (_: string, listener: unknown) => void (worker.listeners = worker.listeners.filter((l) => l !== listener)),
  });
  for (const [name, value] of [
    ['PushManager', class {}],
    [
      'Notification',
      {
        get permission() {
          return permission.now;
        },
        requestPermission: async () => (permission.now = permission.answer),
      },
    ],
  ] as const) {
    if (push) define(window, name, value);
    else delete (window as unknown as Record<string, unknown>)[name];
  }
}

export const IPHONE = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_7 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/27.0 Mobile/15E148 Safari/604.1';
export const CHROME = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36';
