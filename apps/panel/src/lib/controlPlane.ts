/**
 * Where the browser reaches the control plane directly: signaling, recordings,
 * the private mode and meetings do not go through the panel's own server.
 *
 * It is built in as NEXT_PUBLIC_SOCKET_URL. A page opened over https may not
 * talk to an http address, so there the server that hands out https has to pass
 * the control plane's paths on too (docs/adr/010-toplanti.md), and the
 * page's own address is the one to use.
 */
export function controlPlaneUrl(): string {
  const configured = (process.env.NEXT_PUBLIC_SOCKET_URL || 'http://localhost:8080').replace(/\/+$/, '');
  if (typeof window !== 'undefined' && window.location.protocol === 'https:' && configured.startsWith('http:')) {
    return window.location.origin;
  }
  return configured;
}

/** The same for WebSockets. */
export const controlPlaneSocketUrl = () => controlPlaneUrl().replace(/^http/, 'ws');
