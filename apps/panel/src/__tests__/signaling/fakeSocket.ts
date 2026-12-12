/**
 * Test double for a socket.io-client Socket: records emits, lets a test play
 * the server (connect, drop, refuse) and tells whether the socket was closed.
 */
type Handler = (...args: any[]) => void;

export class FakeSocket {
  readonly url: string;
  readonly opts: any;
  connected = false;
  /** Like Socket.active: true while connected or still retrying. */
  active = true;
  emitted: Array<{ event: string; data: any }> = [];
  private handlers = new Map<string, Handler[]>();

  constructor(url: string, opts: any) {
    this.url = url;
    this.opts = opts;
  }

  on(event: string, handler: Handler) {
    this.handlers.set(event, [...(this.handlers.get(event) ?? []), handler]);
    return this;
  }

  off(event?: string, handler?: Handler) {
    if (!event) this.handlers.clear();
    else if (!handler) this.handlers.delete(event);
    else this.handlers.set(event, (this.handlers.get(event) ?? []).filter((h) => h !== handler));
    return this;
  }

  removeAllListeners = jest.fn(() => {
    this.handlers.clear();
    return this;
  });

  disconnect = jest.fn(() => {
    this.connected = false;
    this.active = false;
    return this;
  });

  emit(event: string, data?: any) {
    this.emitted.push({ event, data });
    return this;
  }

  listenerCount(event: string) {
    return this.handlers.get(event)?.length ?? 0;
  }

  /** Runs the handlers of an event as Socket.IO would. */
  fire(event: string, ...args: any[]) {
    for (const handler of [...(this.handlers.get(event) ?? [])]) handler(...args);
  }

  /** The (re)connect succeeds. */
  serverUp() {
    this.connected = true;
    this.active = true;
    this.fire('connect');
  }

  /** The connection drops; Socket.IO keeps retrying (e.g. control plane restart). */
  serverDown(reason = 'transport close') {
    this.connected = false;
    this.fire('disconnect', reason);
  }

  /** A connection attempt fails. */
  connectError(message = 'xhr poll error') {
    this.fire('connect_error', new Error(message));
  }

  /** The server closes the socket; Socket.IO does not retry. */
  serverClose() {
    this.connected = false;
    this.active = false;
    this.fire('disconnect', 'io server disconnect');
  }

  /** The token the next (re)connect would send. */
  authToken(): string | null | undefined {
    const auth = this.opts?.auth;
    if (typeof auth !== 'function') return auth?.token;
    let token: string | null | undefined;
    auth((data: { token?: string | null }) => {
      token = data.token;
    });
    return token;
  }

  get closed() {
    return this.disconnect.mock.calls.length > 0;
  }
}
