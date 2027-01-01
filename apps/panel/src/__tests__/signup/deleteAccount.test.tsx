import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { DeleteAccount } from '@/components/DeleteAccount';
import { useAppStore } from '@/store';
import { answer, signedIn } from '../chat/rows';

let sent: { path: string; body: Record<string, string> }[];
let state: Record<string, unknown>;
let deletion: () => Promise<Response>;

beforeEach(() => {
  sent = [];
  state = { deletable: true, reason: '', last: true, computers: 2 };
  deletion = () => answer({ ok: true });
  sessionStorage.clear();
  useAppStore.getState().logout();
  useAppStore.getState().setAuth(signedIn('company_admin'));
  global.fetch = jest.fn((url: string, init?: RequestInit) => {
    const path = url.replace('/api/control-plane', '');
    if (path === '/auth/account') return answer(state);
    sent.push({ path, body: JSON.parse(init!.body as string) });
    return deletion();
  }) as unknown as typeof fetch;
});

const show = () => act(async () => void render(<DeleteAccount />));
const click = async (name: string) => {
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name }));
  });
};
const type = (label: string | RegExp, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });
const submit = async () => {
  await act(async () => {
    fireEvent.submit(screen.getByRole('form', { name: 'Hesabımı sil' }));
  });
};

describe('deleting the own account', () => {
  it('says what goes, takes the password and signs out', async () => {
    // jsdom cannot load a page again, and says so.
    const quiet = jest.spyOn(console, 'error').mockImplementation(() => {});
    await show();
    await click('Hesabımı sil');
    expect(screen.getByText(/2 bilgisayarınız da silinir/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Uygulamadaki kod')).not.toBeInTheDocument();

    deletion = () => answer({ code: 'wrong_password' }, 403);
    type('Şifreniz', 'yanlis-sifre');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('Şifreniz yanlış.');
    expect(useAppStore.getState().auth.authenticated).toBe(true);

    deletion = () => answer({ ok: true });
    type('Şifreniz', 'uzun-sifre-1');
    await submit();
    expect(sent[sent.length - 1]).toEqual({ path: '/auth/account/delete', body: { password: 'uzun-sifre-1', code: '' } });
    expect(useAppStore.getState().auth.authenticated).toBe(false);
    expect(sessionStorage.getItem('uzek-account-deleted')).toBe('1');
    quiet.mockRestore();
  });

  it('asks for the code where the account has a second step', async () => {
    await show();
    await click('Hesabımı sil');
    deletion = () => answer({ code: 'code_required' }, 400);
    type('Şifreniz', 'uzun-sifre-1');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('İki adımlı giriş açık');

    deletion = () => answer({ code: 'bad_code' }, 400);
    type('Uygulamadaki kod', '123 456');
    await submit();
    expect(sent[sent.length - 1].body).toEqual({ password: 'uzun-sifre-1', code: '123456' });
    expect(screen.getByRole('alert')).toHaveTextContent('Kod yanlış');
  });

  it('says that a company with others in it keeps its computers', async () => {
    state = { deletable: true, reason: '', last: false };
    await show();
    await click('Hesabımı sil');
    expect(screen.getByText(/bilgisayarları, toplantı kayıtları ve öbür hesapları kalır/)).toBeInTheDocument();
    await click('Vazgeç');
    expect(screen.queryByLabelText('Şifreniz')).not.toBeInTheDocument();
  });

  it('tells the only admin of others what to do first', async () => {
    state = { deletable: false, reason: 'last_admin', last: false };
    await show();
    await click('Hesabımı sil');
    expect(screen.getByText(/Firmada başka yönetici yok/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Şifreniz')).not.toBeInTheDocument();
  });

  it.each(['not_member', 'builtin_account'])('offers nothing to an account that cannot: %s', async (reason) => {
    state = { deletable: false, reason, last: false };
    await show();
    expect(screen.queryByRole('button', { name: 'Hesabımı sil' })).not.toBeInTheDocument();
  });
});
