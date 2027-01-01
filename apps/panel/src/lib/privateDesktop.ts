// The private mode: Windows Remote Desktop through the control plane (ADR-007).
// The computer's own screen shows its sign-in screen meanwhile.

import { getValidAccessToken } from '@/lib/auth';
import { controlPlaneUrl } from '@/lib/controlPlane';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** GET /nodes/:id/desktop */
export interface PrivateTarget {
  /** The server has what it needs for the private mode (guacd). */
  enabled: boolean;
  /** What the computer's agent said about Remote Desktop; '' when it said nothing yet. */
  state: '' | 'on' | 'off' | 'unsupported';
  /** The address set in the panel, if any. */
  manual: string;
  /** The addresses the server tries. */
  addresses: string[];
  /** The one that answered; '' when none did. */
  reachable: string;
}

export interface SessionRequest {
  username: string;
  password: string;
  width: number;
  height: number;
  dpi: number;
  audio: string[];
  video: string[];
  image: string[];
  timezone: string;
}

export class PrivateDesktopError extends Error {
  constructor(public code: string, message: string) {
    super(message);
  }
}

const MESSAGES: Record<string, string> = {
  disabled: 'Sunucuda özel mod kapalı (guacd ayarlı değil).',
  node_not_found: 'Bilgisayar sunucuda kayıtlı değil.',
  no_address: 'Bu bilgisayarın adresi bilinmiyor. Aşağıya adresini yazın.',
  bad_address: 'Adres geçersiz. Örnek: 100.64.0.10',
  unsupported: 'Bu bilgisayarda Windows Home var; Windows Home uzak masaüstü bağlantısı kabul etmez.',
  off: 'Bu bilgisayarda Uzak Masaüstü kapalı. Windows Ayarlar > Sistem > Uzak Masaüstü sayfasından açın.',
  unreachable: 'Bilgisayara ulaşılamıyor: kapalı, uykuda ya da ağa bağlı değil.',
  busy: 'Sunucu şu anda çok fazla bağlantı kuruyor. Birazdan yeniden deneyin.',
  no_session: 'Bu bilgisayarda açık bir özel oturumunuz yok.',
  agent_offline: 'Uzak Ekran ajanı bu oturumda çalışmıyor; ekran geri verilemedi.',
  agent_timeout: 'Uzak Ekran ajanı yanıt vermedi; ajanın güncel olduğundan emin olun.',
  signed_out: 'Oturum sona erdi. Panele yeniden giriş yapın.',
  network: 'Sunucuya ulaşılamadı.',
};

async function request<T>(path: string, method = 'GET', body?: unknown): Promise<T> {
  const token = await getValidAccessToken();
  if (!token) throw new PrivateDesktopError('signed_out', MESSAGES.signed_out);
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      method,
      headers: {
        Authorization: `Bearer ${token}`,
        ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: 'no-store',
    });
  } catch {
    throw new PrivateDesktopError('network', MESSAGES.network);
  }
  const data = await res.json().catch(() => ({}));
  if (!res.ok) {
    const code = typeof data.code === 'string' ? data.code : `http_${res.status}`;
    throw new PrivateDesktopError(code, MESSAGES[code] ?? `İşlem başarısız: ${data.error ?? res.status}`);
  }
  return data as T;
}

const nodePath = (computerId: string) => `/nodes/${encodeURIComponent(computerId)}/desktop`;

export async function fetchTarget(computerId: string): Promise<PrivateTarget> {
  const target = await request<PrivateTarget>(nodePath(computerId));
  // Older servers send null when they know no address
  return { ...target, addresses: target.addresses ?? [] };
}

/** Sets the computer's address; an empty one goes back to what its agent reports. */
export const saveAddress = (computerId: string, address: string) =>
  request<{ manual: string }>(nodePath(computerId), 'PUT', { address });

/** Returns a ticket that opens the tunnel once, within seconds. */
export const createSession = (computerId: string, session: SessionRequest) =>
  request<{ ticket: string }>(`${nodePath(computerId)}/sessions`, 'POST', session);

/** Gives the Windows session back to the computer's own screen, unlocked. */
export const releaseScreen = (computerId: string) => request<unknown>(`${nodePath(computerId)}/release`, 'POST');

/** What keeps the private mode from working, in words, or null when nothing does. */
export function targetProblem(target: PrivateTarget): string | null {
  if (!target.enabled) return MESSAGES.disabled;
  if (target.reachable) return null;
  if (!target.manual && (target.state === 'unsupported' || target.state === 'off')) return MESSAGES[target.state];
  return target.addresses.length === 0 ? MESSAGES.no_address : MESSAGES.unreachable;
}

/** The tunnel's WebSocket address, on the server the browser's signaling uses. */
export function tunnelUrl(server = controlPlaneUrl()): string {
  return `${server.replace(/\/$/, '').replace(/^http/, 'ws')}/api/v1/desktop/tunnel`;
}

/** The status code for a user name or password that Windows does not accept. */
export const WRONG_LOGIN = 0x0301;

const CHECK_LOGIN =
  'Kullanıcı adını ve parolayı kontrol edin (PIN değil, hesabın parolası). Parola doğruysa o bilgisayarda Ayarlar > Hesaplar > ' +
  'Oturum açma seçenekleri altında yalnızca Windows Hello ile girişe izin veren ayarı kapatın, bilgisayarı kilitleyip bir kez parolayla açın.';

/** Why a session ended, by Guacamole status code; `opened`: the remote desktop was on the screen before. */
export function endReason(code: number, opened: boolean): string {
  switch (code) {
    case WRONG_LOGIN:
      return `Windows girişi reddetti. ${CHECK_LOGIN}`;
    case 0x0303:
      return 'Windows bu hesabın uzaktan girişine izin vermiyor (hesap kilitli, parolanın süresi dolmuş ya da yetkisi yok).';
    case 0x0202:
    case 0x0207:
    case 0x0208:
      if (opened) return 'Bilgisayarla bağlantı koptu.';
      // The server had reached the computer just before, so it is on: it hung up during
      // sign-in, which some versions of Windows also do for a wrong password.
      return `Bilgisayar bağlantıyı kabul etmedi. ${CHECK_LOGIN}`;
    case 0x0209:
      return 'Oturum başka bir yerden devralındı: biri bilgisayarın başında ya da başka bir cihazdan giriş yaptı.';
    case 0x020a:
      return 'Oturum uzun süre boş kaldığı için Windows kapattı.';
    case 0x020b:
      return 'Windows oturumu kapattı.';
    case 0x0308:
      return 'Panelle bağlantı koptu (uzun süre yanıt gelmedi).';
    default:
      return `Bağlantı beklenmedik biçimde kapandı (kod ${code}).`;
  }
}

/** A larger desktop makes the server and the browser work hard for detail nobody sees. */
const MAX_PIXELS = 2560 * 1440;

/**
 * The size to ask Windows for: the box in CSS pixels, because the gateway cannot tell
 * Windows to draw larger for a dense screen. Phones get a fixed desktop, as in the normal
 * mode, and zoom into it: windows do not fit a desktop as narrow as the phone.
 */
export function desktopSize(box: { width: number; height: number }, phone: boolean) {
  if (phone) return { width: 1280, height: 720, dpi: 96 };
  const scale = Math.min(1, Math.sqrt(MAX_PIXELS / Math.max(1, box.width * box.height)));
  return {
    // RDP wants an even width.
    width: Math.max(640, Math.floor((box.width * scale) / 2) * 2),
    height: Math.max(480, Math.floor((box.height * scale) / 2) * 2),
    dpi: 96,
  };
}

const userKey = (computerId: string) => `uzek-private-user:${computerId}`;

/** The Windows user name last used on this computer. The password is never kept. */
export function rememberedUser(computerId: string): string {
  try {
    return localStorage.getItem(userKey(computerId)) ?? '';
  } catch {
    return '';
  }
}

export function rememberUser(computerId: string, username: string) {
  try {
    localStorage.setItem(userKey(computerId), username);
  } catch {
    // Private browsing: it is asked again next time.
  }
}
