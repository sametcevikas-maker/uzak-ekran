import { act, fireEvent, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { AuthScreen } from '@/components/AuthScreen';
import { TwoFactorSettings } from '@/components/TwoFactorSettings';
import { useAppStore } from '@/store';
import { answer, signedIn, token } from '../chat/rows';

const user = { id: 'u9', email: 'ayse@b.c', name: 'Ayşe', role: 'company_admin', company: 'c_1', two_factor: true };
const tokens = { access_token: token, refresh_token: 'r', expires_in: 900, user };

let sent: { path: string; body: Record<string, string> }[];
let answers: Record<string, () => Promise<Response>>;

beforeEach(() => {
  sent = [];
  answers = {
    '/auth/signup': () => answer({ open: true, reset: true }),
    '/auth/login': () => answer({ two_factor: true, ticket: 't1', expires_in: 600 }, 202),
    '/auth/login/code': () => answer(tokens),
  };
  useAppStore.getState().logout();
  global.fetch = jest.fn((url: string, init?: RequestInit) => {
    const path = url.replace('/api/control-plane', '');
    if (init?.body) sent.push({ path, body: JSON.parse(init.body as string) });
    return answers[path]();
  }) as unknown as typeof fetch;
});

const type = (label: string | RegExp, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });
const submit = async () => {
  await act(async () => {
    fireEvent.submit(document.querySelector('form')!);
  });
};
const click = async (name: string) => {
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name }));
  });
};

describe('signing in with two steps', () => {
  const enterPassword = async () => {
    await act(async () => void render(<AuthScreen />));
    type('E-posta', 'ayse@b.c');
    type('Şifre', 'uzun-sifre-1');
    await submit();
  };

  it('asks for the code after the password', async () => {
    await enterPassword();
    expect(useAppStore.getState().auth.authenticated).toBe(false);
    expect(screen.queryByLabelText('Şifre')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Üye ol' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Giriş Yap' })).toBeDisabled();

    answers['/auth/login/code'] = () => answer({ code: 'bad_code' }, 400);
    type('Uygulamadaki kod', '000 000');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('Kod yanlış');

    answers['/auth/login/code'] = () => answer(tokens);
    type('Uygulamadaki kod', '123 456');
    await submit();
    expect(sent[sent.length - 1]).toEqual({ path: '/auth/login/code', body: { ticket: 't1', code: '123456' } });
    expect(useAppStore.getState().auth).toMatchObject({ authenticated: true, token, user: { twoFactorEnabled: true } });
  });

  it('takes a recovery code without the phone', async () => {
    await enterPassword();
    await click('Telefonum yanımda değil');
    type(/^Kurtarma kodu/, 'abcde-fghij');
    await submit();
    expect(sent[sent.length - 1].body).toEqual({ ticket: 't1', code: 'abcde-fghij' });
    expect(useAppStore.getState().auth.authenticated).toBe(true);
  });

  it('starts again when the time is up', async () => {
    await enterPassword();
    answers['/auth/login/code'] = () => answer({ code: 'ticket_expired' }, 410);
    type('Uygulamadaki kod', '123456');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('şifrenizle yeniden girin');
    await click('Başa dön');
    expect(screen.getByLabelText('E-posta')).toHaveValue('ayse@b.c');
    expect(screen.getByLabelText('Şifre')).toHaveValue('');
  });

  it('asks for the code after a mailed new password too', async () => {
    answers['/auth/password/forgot'] = () => answer({ id: 'p1' }, 202);
    answers['/auth/password/reset'] = answers['/auth/login'];
    await act(async () => void render(<AuthScreen />));
    await click('Şifremi unuttum');
    type('E-posta', 'ayse@b.c');
    await submit();
    type('Doğrulama kodu', '654321');
    type(/^Yeni şifre(?! \(tekrar)/, 'yeni-sifre-1');
    type('Yeni şifre (tekrar)', 'yeni-sifre-1');
    await submit();
    expect(useAppStore.getState().auth.authenticated).toBe(false);
    type('Uygulamadaki kod', '123456');
    await submit();
    expect(useAppStore.getState().auth.authenticated).toBe(true);
  });

  it('says when strangers used up the tries of the day', async () => {
    answers['/auth/login'] = () => answer({ code: 'too_many_today' }, 429);
    await enterPassword();
    expect(screen.getByRole('alert')).toHaveTextContent('Daha önce giriş yaptığınız bir cihazdan');
  });
});

describe('the settings of two-step sign-in', () => {
  const codes = ['aaaaa-bbbbb', 'ccccc-ddddd'];
  let state: Record<string, unknown>;

  beforeEach(() => {
    state = { available: true, enabled: false };
    useAppStore.setState({ auth: signedIn() });
    answers['/auth/two-factor'] = () => answer(state);
    answers['/auth/two-factor/setup'] = () => answer({ secret: 'ABCDEFGH', uri: 'otpauth://totp/Uzak%20Ekran:ayse@b.c?secret=ABCDEFGH' });
    answers['/auth/two-factor/enable'] = () => {
      state = { available: true, enabled: true, recovery_left: 10 };
      return answer({ recovery_codes: codes });
    };
  });

  const open = async () => {
    await act(async () => void render(<TwoFactorSettings />));
  };

  it('are not shown where the server has none', async () => {
    answers['/auth/two-factor'] = () => answer(null, 404);
    await open();
    expect(document.body).toHaveTextContent('');
    state = { available: false, enabled: false };
    answers['/auth/two-factor'] = () => answer(state);
    await open();
    expect(screen.queryByText('İki adımlı giriş')).not.toBeInTheDocument();
  });

  it('turn it on with the first code, and show the recovery codes once', async () => {
    await open();
    expect(screen.getByText('Kapalı')).toBeInTheDocument();
    await click('İki adımlı girişi aç');
    type('Şifreniz', 'uzun-sifre-1');
    await submit();
    expect(screen.getByTitle('İki adımlı giriş karekodu')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'buradan açın' })).toHaveAttribute('href', 'otpauth://totp/Uzak%20Ekran:ayse@b.c?secret=ABCDEFGH');
    expect(screen.getByText('ABCD EFGH')).toBeInTheDocument();
    expect(screen.getByText('Kapalı')).toBeInTheDocument();

    type('Uygulamadaki kod', '123456');
    await submit();
    expect(sent).toEqual([
      { path: '/auth/two-factor/setup', body: { password: 'uzun-sifre-1' } },
      { path: '/auth/two-factor/enable', body: { code: '123456' } },
    ]);
    const shown = within(screen.getByRole('group', { name: 'Kurtarma kodları' }));
    codes.forEach((c) => expect(shown.getByText(c)).toBeInTheDocument());
    await click('Sakladım');
    expect(screen.queryByText(codes[0])).not.toBeInTheDocument();
    expect(screen.getByText('Açık')).toBeInTheDocument();
  });

  it('turn it off with the password and a code', async () => {
    state = { available: true, enabled: true, recovery_left: 1 };
    await open();
    expect(screen.getByText(/bitmek üzere/)).toBeInTheDocument();
    await click('Kapat');
    answers['/auth/two-factor/disable'] = () => answer({ code: 'wrong_password' }, 403);
    type('Şifreniz', 'yanlis');
    type('Uygulamadaki kod', '123456');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('Şifreniz yanlış');

    answers['/auth/two-factor/disable'] = () => {
      state = { available: true, enabled: false };
      return answer({ ok: true });
    };
    type('Şifreniz', 'uzun-sifre-1');
    type('Uygulamadaki kod', '123456');
    await submit();
    expect(sent[sent.length - 1]).toEqual({ path: '/auth/two-factor/disable', body: { password: 'uzun-sifre-1', code: '123456' } });
    expect(screen.getByText('Kapalı')).toBeInTheDocument();
  });
});
