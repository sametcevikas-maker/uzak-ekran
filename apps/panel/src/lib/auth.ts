import { useAppStore } from '@/store';
import type { User } from '@/types';

// Requests go through the Next.js rewrite in next.config.js
// (/api/control-plane/* -> <control plane>/api/v1/*), so no CORS is needed.
const API_BASE = '/api/control-plane';

// Refresh the access token when it has less than this left.
const REFRESH_MARGIN_MS = 60_000;

export class AuthError extends Error {
  constructor(message: string, public status: number) {
    super(message);
  }
}

export interface TokenResponse {
  access_token: string;
  refresh_token: string;
  expires_in: number;
  user: { id: string; email: string; name: string; role: string; company?: string; builtin?: boolean; two_factor?: boolean };
}

function toUser(u: TokenResponse['user']): User {
  return {
    id: u.id,
    email: u.email,
    name: u.name || u.email.split('@')[0],
    role: u.role,
    company: u.company,
    builtin: u.builtin,
    twoFactorEnabled: !!u.two_factor,
    createdAt: new Date().toISOString(),
  };
}

/** A form that the server did not take. */
export class FormError extends Error {
  constructor(message: string, public code: string) {
    super(message);
  }
}

/** Sends a form about an account. messages explains the server's codes, fallback what has none. */
export async function submitForm(
  path: string,
  body: unknown,
  messages: Record<string, string>,
  fallback: string,
  init: { method?: string; token?: string } = {},
): Promise<unknown> {
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      method: init.method ?? 'POST',
      headers: { 'Content-Type': 'application/json', ...(init.token && { Authorization: `Bearer ${init.token}` }) },
      body: JSON.stringify(body),
    });
  } catch {
    throw new FormError('Sunucuya ulaşılamadı.', '');
  }
  const answer = (await res.json().catch(() => null)) as { code?: string } | null;
  if (!res.ok) {
    const code = answer?.code ?? '';
    throw new FormError(messages[code] ?? fallback, code);
  }
  return answer;
}

/** What a password alone gets from an account with two-step sign-in. */
interface CodeNeeded {
  two_factor: true;
  ticket: string;
}

async function post<T = TokenResponse>(path: string, body: unknown): Promise<T> {
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
  } catch {
    throw new AuthError('Sunucuya ulaşılamadı.', 0);
  }
  if (!res.ok) {
    let message = 'Giriş başarısız. Lütfen tekrar deneyin.';
    if (res.status === 401) message = 'E-posta veya şifre hatalı.';
    if (res.status === 429) {
      const code = ((await res.json().catch(() => null)) as { code?: string } | null)?.code;
      message =
        code === 'too_many_today'
          ? 'Bu hesap için son 24 saatte çok fazla yanlış şifre denendi. Daha önce giriş yaptığınız bir cihazdan girin ya da yarın tekrar deneyin.'
          : 'Çok fazla hatalı deneme. Lütfen 15 dakika sonra tekrar deneyin.';
    }
    if (res.status >= 500) message = 'Sunucu hatası. Lütfen daha sonra tekrar deneyin.';
    throw new AuthError(message, res.status);
  }
  return res.json();
}

export function applyTokens(data: TokenResponse) {
  useAppStore.getState().setAuth({
    authenticated: true,
    user: toUser(data.user),
    token: data.access_token,
    refreshToken: data.refresh_token,
  });
}

/**
 * Signs in with what a password got. An account with two-step sign-in is not signed in yet:
 * then this returns the ticket that signInWithCode takes.
 */
export function signedIn(answer: TokenResponse | CodeNeeded): string | null {
  if ('ticket' in answer) return answer.ticket;
  applyTokens(answer);
  return null;
}

/** Signs in, or returns a ticket for signInWithCode. */
export async function login(email: string, password: string): Promise<string | null> {
  return signedIn(await post<TokenResponse | CodeNeeded>('/auth/login', { email, password }));
}

/** Seconds-since-epoch `exp` claim of a JWT, or null if it cannot be read. */
export function tokenExpiry(token: string | null): number | null {
  if (!token) return null;
  try {
    const part = token.split('.')[1];
    const json = atob(part.replace(/-/g, '+').replace(/_/g, '/'));
    const exp = JSON.parse(json).exp;
    return typeof exp === 'number' ? exp * 1000 : null;
  } catch {
    return null;
  }
}

let inflight: Promise<string | null> | null = null;

/** Exchanges the refresh token for a new pair; signs out if that fails. */
export function refreshSession(): Promise<string | null> {
  if (inflight) return inflight;
  inflight = (async () => {
    const { auth, logout } = useAppStore.getState();
    if (!auth.refreshToken) {
      logout();
      return null;
    }
    try {
      const data = await post('/auth/refresh', { refresh_token: auth.refreshToken });
      applyTokens(data);
      return data.access_token;
    } catch (err) {
      // Only a rejected refresh token ends the session; network errors keep it.
      if (err instanceof AuthError && (err.status === 401 || err.status === 400)) logout();
      return null;
    } finally {
      inflight = null;
    }
  })();
  return inflight;
}

/**
 * Goes on with the tokens of answer. Whoever needs a token waits for them: the
 * old ones may stop working before the answer is here.
 */
export async function replaceSession(answer: Promise<TokenResponse>): Promise<void> {
  const done = answer
    .then((data) => {
      applyTokens(data);
      return data.access_token;
    })
    .catch(() => useAppStore.getState().auth.token)
    .finally(() => {
      if (inflight === done) inflight = null;
    });
  inflight = done;
  await answer;
  await done;
}

/** Returns an access token that is valid for at least a minute, or null. */
export async function getValidAccessToken(): Promise<string | null> {
  if (inflight) return inflight;
  const { auth } = useAppStore.getState();
  if (!auth.authenticated || !auth.token) return null;
  const exp = tokenExpiry(auth.token);
  if (exp !== null && exp - Date.now() > REFRESH_MARGIN_MS) return auth.token;
  return refreshSession();
}

/** Delay until the current access token should be refreshed. */
export function msUntilRefresh(token: string | null): number | null {
  const exp = tokenExpiry(token);
  if (exp === null) return null;
  return Math.max(0, exp - Date.now() - REFRESH_MARGIN_MS);
}
