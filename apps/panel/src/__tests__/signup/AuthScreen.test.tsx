import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { AuthScreen } from '@/components/AuthScreen';
import { useAppStore } from '@/store';
import { answer } from '../chat/rows';

const tokens = { access_token: 'a', refresh_token: 'r', expires_in: 900, user: { id: 'u9', email: 'ayse@b.c', name: 'Ayşe', role: 'company_admin', company: 'c_1' } };

let sent: { url: string; body: Record<string, string> }[];
let answers: Record<string, () => Promise<Response>>;

beforeEach(() => {
  sent = [];
  answers = { '/auth/signup': () => answer({ id: 'p1' }, 202), '/auth/signup/verify': () => answer(tokens, 201) };
  useAppStore.getState().logout();
  global.fetch = jest.fn((url: string, init?: RequestInit) => {
    const path = url.replace('/api/control-plane', '');
    if (init?.method !== 'POST') return answer({ open: true, verify: true });
    sent.push({ url: path, body: JSON.parse(init.body as string) });
    return answers[path]();
  }) as unknown as typeof fetch;
});

const type = (label: string | RegExp, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });

async function openForm() {
  render(<AuthScreen />);
  fireEvent.click(await screen.findByRole('button', { name: 'Üye ol' }));
  type('Ad soyad', 'Ayşe Yılmaz');
  type('E-posta', 'ayse@b.c');
  type(/^Şifre(?! \(tekrar)/, 'uzun-sifre-1');
  type('Şifre (tekrar)', 'uzun-sifre-1');
}

const submit = async () => {
  await act(async () => {
    fireEvent.submit(document.querySelector('form')!);
  });
};

describe('signing up', () => {
  it('is not offered where the server does not allow it', async () => {
    global.fetch = jest.fn(() => answer({ open: false, verify: false })) as unknown as typeof fetch;
    await act(async () => void render(<AuthScreen />));
    expect(screen.queryByRole('button', { name: 'Üye ol' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Giriş Yap' })).toBeInTheDocument();
  });

  it('asks for the company only of a company, and insists on it', async () => {
    await openForm();
    expect(screen.queryByLabelText('Firma adı')).not.toBeInTheDocument();
    fireEvent.click(screen.getByLabelText(/Kurumsal/));
    expect(screen.getByLabelText('Firma adı')).toBeRequired();
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('firma adı zorunludur');
    expect(sent).toHaveLength(0);

    type('Firma adı', 'Örnek A.Ş.');
    await submit();
    expect(sent[0].body).toMatchObject({ kind: 'company', company: 'Örnek A.Ş.', name: 'Ayşe Yılmaz', email: 'ayse@b.c' });
  });

  it('opens the account with the code from the mail', async () => {
    await openForm();
    await submit();
    expect(await screen.findByText(/6 haneli bir kod/)).toBeInTheDocument();
    expect(useAppStore.getState().auth.authenticated).toBe(false);

    answers['/auth/signup/verify'] = () => answer({ code: 'bad_code' }, 400);
    type('Doğrulama kodu', '12 34-56 7');
    expect(screen.getByLabelText('Doğrulama kodu')).toHaveValue('123456');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('Kod yanlış');

    answers['/auth/signup/verify'] = () => answer(tokens, 201);
    await submit();
    expect(sent[sent.length - 1]).toEqual({ url: '/auth/signup/verify', body: { id: 'p1', code: '123456' } });
    await waitFor(() => expect(useAppStore.getState().auth).toMatchObject({ authenticated: true, token: 'a', user: { email: 'ayse@b.c', company: 'c_1' } }));
  });

  it('signs in at once where no mail is sent', async () => {
    answers['/auth/signup'] = () => answer(tokens, 201);
    await openForm();
    await submit();
    expect(useAppStore.getState().auth.authenticated).toBe(true);
    expect(sent[0].body.company).toBe('');
  });

  it('says what is wrong and keeps what was typed', async () => {
    answers['/auth/signup'] = () => answer({ code: 'email_taken' }, 409);
    await openForm();
    type('Şifre (tekrar)', 'baska');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('İki şifre aynı değil');
    type('Şifre (tekrar)', 'uzun-sifre-1');
    await submit();
    expect(screen.getByRole('alert')).toHaveTextContent('zaten bir hesap var');
    expect(screen.getByLabelText('Ad soyad')).toHaveValue('Ayşe Yılmaz');
  });
});
