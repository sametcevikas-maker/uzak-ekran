/**
 * Where the browser reaches the control plane directly: signaling, recordings,
 * the private mode and meetings do not go through the panel's own server.
 *
 * It is built in as NEXT_PUBLIC_SOCKET_URL. A page opened over https may not
 * talk to an http address, so there the server that hands out https has to pass
 * the control plane's paths on too (docs/adr/010-toplanti.md), and the
 * page's own address is the one to use.
 *
 * A page opened at a computer's mesh address is on a device that reaches that
 * computer only there, such as a phone on the WireGuard app (ADR-012): the
 * built-in address may be another network's. The control plane is then at the
 * page's address too, on its usual port.
 */
export function controlPlaneUrl(): string {
  const configured = (process.env.NEXT_PUBLIC_SOCKET_URL || 'http://localhost:8080').replace(/\/+$/, '');
  if (typeof window !== 'undefined' && window.location.protocol === 'https:' && configured.startsWith('http:')) {
    return window.location.origin;
  }
  if (typeof window !== 'undefined' && window.location.protocol === 'http:' && isMeshAddress(window.location.hostname)) {
    const url = new URL(configured);
    if (url.protocol === 'http:') {
      url.hostname = window.location.hostname;
      return url.origin;
    }
  }
  return configured;
}

/** Whether host is an address the mesh hands out: 100.64.0.0/10 or its IPv6 prefix. */
function isMeshAddress(host: string): boolean {
  const v4 = /^100\.(\d{1,3})\.\d{1,3}\.\d{1,3}$/.exec(host);
  if (v4) return Number(v4[1]) >= 64 && Number(v4[1]) <= 127;
  return /^\[fd7a:7a6b:6d73:/i.test(host);
}

/** The same for WebSockets. */
export const controlPlaneSocketUrl = () => controlPlaneUrl().replace(/^http/, 'ws');
