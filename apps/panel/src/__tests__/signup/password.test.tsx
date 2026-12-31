import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { AuthScreen } from '@/components/AuthScreen';
import { OwnPassword } from '@/components/OwnPassword';
import { getValidAccessToken, refreshSession } from '@/lib/auth';
import { useAppStore } from '@/store';
import { answer, token } from '../chat/rows';

const user = { id: 'u9', email: 'ayse@b.c', name: 'Ayşe', role: 'company_admin', company: 'c_1' };
const fresh = `${token}2`;
const tokens = { access_token: fresh, refresh_token: 'r2', expires_in: 900, user };

let sent: { path: string; method: string; body: Record<string, string>; token?: string }[];
let answers: Record<string, () => Promise<Response>>;

beforeEach(() => {
  sent = [];
  answers = {
    '/auth/password/forgot': () => answer({ id: 'p1' }, 202),
    '/auth/password/reset': () => answer(tokens),
    '/auth/password': () => answer(tokens),
  };
  useAppStore.getState().logout();
  useAppStore.setState({ notifications: [] });
  global.fetch = jest.fn((url: string, init?: RequestInit) => {
    const path = url.replace('/api/control-plane', '');
    if (!init?.method) return answer({ open: false, verify: true, reset: true });
    const auth = (init.headers as Record<string, string>).Authorization;
    sent.push({ path, method: init.method, body: JSON.parse(init.body as string), token: auth?.replace('Bearer ', '') });
    return answers[path]();
  }) as unknown as typeof fetch;
});

const type = (label: string | RegExp, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });
const submit = async () => {
  await act(async () => {
    fireEvent.submit(document.querySelector('form')!);
  });
};
const typeNew = (password: string, repeat = password) => {
  type(/^Yeni şifre(?! \(tekrar)/, password);
  type('Yeni şifre (tekrar)', repeat);
};

describe('a forgotten password', () => {
  it('is not offered where the server sends no mail', async () => {
    global.fetch = jest.fn(() => answer({ open: true, verify: false })) as unknown as typeof fetch;
    await act(async () => void render(<AuthScreen />));
    expect(screen.queryByRole('button', { name: 'Şifremi unuttum' })).not.toBeInTheDocument();
  });

  it('is replaced with the code from the mail', async () => {
    render(<AuthScreen />);
    type('E-posta', 'ayse@b.c');
    fireEvent.click(await screen.findByRole('button', { name: 'Şifremi unuttum' }));
    // What was typed for signing in is still there.
    expect(screen.getByLabelText('E-posta')).toHaveValue('ayse@b.c');
    await submit();
    expect(sent).toEqual([{ path: '/auth/password/forgot', method: 'POST', body: { email: 'ayse@b.c' }, token: undefined }]);
    expect(screen.getByText(/bir hesap varsa/)).toBeInTheDocument();

    type('Doğrulama kodu', '12345678');
    typeNew('yeni-sifre-1', 'yeni-sifre-2');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('İki şifre aynı değil');
    expect(sent).toHaveLength(1);

    answers['/auth/password/reset'] = () => answer({ code: 'bad_code' }, 400);
    typeNew('yeni-sifre-1');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('Kod yanlış');
    expect(useAppStore.getState().auth.authenticated).toBe(false);

    answers['/auth/password/reset'] = () => answer(tokens);
    await submit();
    expect(sent[2]).toMatchObject({ path: '/auth/password/reset', body: { id: 'p1', code: '12345678', password: 'yeni-sifre-1' } });
    expect(useAppStore.getState().auth).toMatchObject({ authenticated: true, token: fresh, refreshToken: 'r2' });
  });

  it('leads back to signing in', async () => {
    render(<AuthScreen />);
    fireEvent.click(await screen.findByRole('button', { name: 'Şifremi unuttum' }));
    fireEvent.click(screen.getByRole('button', { name: 'Girişe dön' }));
    expect(screen.getByRole('button', { name: 'Giriş Yap' })).toBeInTheDocument();
  });
});

describe('changing the own password', () => {
  const signIn = (builtin?: boolean) =>
    useAppStore.setState({
      auth: { authenticated: true, token, refreshToken: 'r', user: { ...user, builtin, twoFactorEnabled: false, createdAt: '' } },
    });

  const open = () => {
    render(<OwnPassword />);
    fireEvent.click(screen.getByRole('button', { name: 'Şifreyi değiştir' }));
    type('Şu anki şifre', 'eski-sifre-1');
    typeNew('yeni-sifre-1');
  };

  it('goes on with the new tokens', async () => {
    signIn();
    open();
    await submit();
    expect(sent).toEqual([{ path: '/auth/password', method: 'PUT', body: { current: 'eski-sifre-1', password: 'yeni-sifre-1' }, token }]);
    expect(useAppStore.getState().auth).toMatchObject({ authenticated: true, token: fresh, refreshToken: 'r2' });
    expect(useAppStore.getState().notifications[0].title).toBe('Şifre değişti');
    expect(screen.queryByLabelText('Şu anki şifre')).not.toBeInTheDocument();
  });

  it('keeps the session when the old password is wrong', async () => {
    signIn();
    answers['/auth/password'] = () => answer({ code: 'wrong_password' }, 403);
    open();
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('Şu anki şifreniz yanlış');
    expect(useAppStore.getState().auth).toMatchObject({ authenticated: true, token });
    expect(await getValidAccessToken()).toBe(token);
  });

  // The server closes the connections of this session before it answers, and
  // whoever notices asks for new tokens with the old ones.
  it('lets nobody use the old tokens meanwhile', async () => {
    signIn();
    let respond: (r: Response) => void = () => {};
    answers['/auth/password'] = () => new Promise((resolve) => (respond = resolve));
    open();
    await submit();
    const refreshed = refreshSession();
    const asked = getValidAccessToken();
    await act(async () => respond(await answer(tokens)));
    expect(await refreshed).toBe(fresh);
    expect(await asked).toBe(fresh);
    expect(sent).toHaveLength(1);
    expect(useAppStore.getState().auth.authenticated).toBe(true);
  });

  it('is not offered for an account from the server settings', () => {
    signIn(true);
    render(<OwnPassword />);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.getByText(/sunucunun ayar dosyasında/)).toBeInTheDocument();
  });
});
