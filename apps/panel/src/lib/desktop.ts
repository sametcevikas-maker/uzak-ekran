// The panel in the program's own window on Windows (docs/adr/015-masaustu-penceresi.md).
// While nobody sees the page, the window shows calls for it, from what the page tells here.

/** What the window shows; the page repeats all of it whenever something changes. */
export interface DesktopState {
  signedIn: boolean;
  /** Messages nobody has read. */
  unread: number;
  /** A meeting or a remote computer is open: closing or reloading would cut it off. */
  busy: boolean;
  dark: boolean;
  /** The call that rings. `listen`: this page gets no microphone. */
  call: { id: string; name: string; detail: string; listen: boolean } | null;
}

/** What somebody chose in the window's small call window. */
export type DesktopOrder = { type: 'answer'; call: string; video: boolean } | { type: 'refuse'; call: string };

interface Host {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (e: { data: unknown }) => void): void;
  removeEventListener(type: 'message', listener: (e: { data: unknown }) => void): void;
}

const host = (): Host | undefined => (typeof window === 'undefined' ? undefined : (window as { chrome?: { webview?: Host } }).chrome?.webview);

/** The panel runs in the program's window, not in a browser. The program rings by itself. */
export const inDesktopWindow = () => !!host();

export const tellDesktop = (state: DesktopState) => host()?.postMessage({ type: 'state', ...state });

/** Which computer the window is on, signed by the agent there. The control plane takes it for some minutes. */
export interface DesktopComputer {
  type: 'computer';
  id: string;
  /** Unix seconds. */
  at: number;
  signature: string;
}

/** Calls `act` for every message of the window until the returned function is called. */
function listen(act: (message: { type?: unknown }) => void): () => void {
  const window = host();
  const listener = ({ data }: { data: unknown }) => {
    if (data && typeof data === 'object') act(data);
  };
  window?.addEventListener('message', listener);
  return () => window?.removeEventListener('message', listener);
}

export const onDesktopOrder = (act: (order: DesktopOrder) => void) =>
  listen((message) => {
    const order = message as DesktopOrder;
    if ((order.type === 'answer' || order.type === 'refuse') && typeof order.call === 'string') act(order);
  });

/** The window says it when somebody has signed in, and again from time to time. */
export const onDesktopComputer = (act: (computer: DesktopComputer) => void) =>
  listen((message) => {
    const computer = message as DesktopComputer;
    if (computer.type === 'computer' && typeof computer.id === 'string') act(computer);
  });
