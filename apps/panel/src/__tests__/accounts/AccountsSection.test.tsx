import React from 'react';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { AccountsSection } from '@/components/AccountsSection';
import { CompaniesSection } from '@/components/CompaniesSection';
import { useAppStore } from '@/store';
import { ME, signedIn } from '../chat/rows';

type Json = Record<string, unknown>;

let users: Json[];
let companies: Json[];
let canManage: boolean;
let calls: { url: string; method: string; body: Json }[];

function answer(body: unknown, status = 200) {
  return Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response);
}

const computer = (id: string, company = 'main', os = 'windows') => ({ id, name: id, os, company }) as never;
const sent = (method: string) => calls.filter((c) => c.method === method);

beforeEach(() => {
  users = [{ id: 'u_admin', email: 'admin@test', role: 'admin', company: 'main', builtin: true }];
  companies = [{ id: 'main', name: 'Ana firma', accounts: 1, computers: 2 }];
  canManage = true;
  calls = [];
  useAppStore.setState({
    auth: signedIn(),
    companies: null,
    computers: [computer('ofis'), computer('ev'), computer('iPhone', 'main', 'telefon'), computer('kuzey-pc', 'c_1')],
  });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input).replace('/api/control-plane', '');
    const method = init?.method ?? 'GET';
    const body = init?.body ? JSON.parse(String(init.body)) : null;
    calls.push({ url, method, body });
    const [, list, id] = url.replace('/auth', '').split('/');
    if (method === 'GET') return answer(list === 'companies' ? { companies } : { users, can_manage: canManage, available: true });
    if (list === 'companies') {
      if (companies.some((c) => c.name === body?.name)) return answer({ error: 'x', code: 'name_taken' }, 409);
      if (method === 'POST') companies = [...companies, { id: 'c_new', name: body.name, accounts: 0, computers: 0 }];
      if (method === 'PUT') companies = companies.map((c) => (c.id === id ? { ...c, ...body } : c));
      if (method === 'DELETE') companies = companies.filter((c) => c.id !== id);
      return answer({});
    }
    if (method === 'POST') {
      if (users.some((u) => u.email === body.email)) return answer({ error: 'x', code: 'email_taken' }, 409);
      users = [...users, { id: 'u_new', builtin: false, ...body }];
      return answer({}, 201);
    }
    if (method === 'PUT') users = users.map((u) => (u.id === id ? { ...u, ...body } : u));
    if (method === 'DELETE' && url.endsWith('/two-factor')) users = users.map((u) => (u.id === id ? { ...u, two_factor: false } : u));
    else if (method === 'DELETE') users = users.filter((u) => u.id !== id);
    return answer({ ok: true });
  }) as unknown as typeof fetch;
});

function fill(email: string, password: string, repeat = password) {
  fireEvent.change(screen.getByLabelText('Yeni e-posta'), { target: { value: email } });
  fireEvent.change(screen.getByLabelText('Yeni şifre'), { target: { value: password } });
  fireEvent.change(screen.getByLabelText('Yeni şifre (tekrar)'), { target: { value: repeat } });
  fireEvent.click(screen.getByRole('button', { name: 'Hesap ekle' }));
}

describe('AccountsSection', () => {
  it('adds an account with the chosen computers and deletes it again', async () => {
    render(<AccountsSection />);
    await screen.findByText('admin@test');
    expect(screen.queryByRole('button', { name: 'admin@test: Sil' })).toBeNull();
    expect(screen.queryByRole('checkbox', { name: 'iPhone' })).toBeNull();
    expect(screen.queryByRole('checkbox', { name: 'kuzey-pc' })).toBeNull();
    fireEvent.click(screen.getByRole('checkbox', { name: 'ofis' }));

    fill(' Phone@Example.com ', 'phone-password', 'different-one');
    expect(screen.getByRole('alert')).toHaveTextContent('İki şifre aynı değil.');
    expect(sent('POST')).toHaveLength(0);

    fill(' Phone@Example.com ', 'phone-password');
    const row = (await screen.findByText('phone@example.com')).closest('li')!;
    expect(row).toHaveTextContent('Kullanıcı · 1 bilgisayar');
    expect(sent('POST')[0].body).toEqual({
      email: 'phone@example.com',
      password: 'phone-password',
      company: 'main',
      role: 'member',
      all_computers: false,
      computers: ['ofis'],
    });
    await waitFor(() => expect(screen.getByLabelText('Yeni şifre')).toHaveValue(''));
    // The next account does not get this one's computers unasked.
    expect(screen.getByRole('checkbox', { name: 'ofis' })).not.toBeChecked();

    fireEvent.click(screen.getByRole('button', { name: 'phone@example.com: Sil' }));
    fireEvent.click(screen.getByRole('button', { name: 'Evet, sil' }));
    await waitFor(() => expect(screen.queryByText('phone@example.com')).toBeNull());
  });

  it('adds an account that only joins meetings', async () => {
    render(<AccountsSection />);
    await screen.findByText('admin@test');
    fireEvent.change(screen.getByLabelText('Adı (isteğe bağlı)'), { target: { value: ' Ayşe Kaya ' } });
    fireEvent.click(screen.getByRole('radio', { name: /Yalnız toplantı/ }));
    expect(screen.queryByRole('checkbox')).toBeNull();
    fill('ayse@example.com', 'long-password');
    await screen.findByText('ayse@example.com');
    expect(sent('POST')[0].body).toEqual({
      email: 'ayse@example.com',
      password: 'long-password',
      name: 'Ayşe Kaya',
      company: 'main',
      role: 'meeting',
    });
  });

  it('changes what an account may use', async () => {
    users.push({ id: 'u_veli', email: 'veli@test', role: 'member', company: 'main', computers: ['ev'] });
    render(<AccountsSection />);
    const edit = async () => {
      fireEvent.click(await screen.findByRole('button', { name: 'veli@test: düzenle' }));
      return within(screen.getByRole('form', { name: 'veli@test: düzenle' }));
    };
    let form = await edit();
    expect(form.getByRole('checkbox', { name: 'ev' })).toBeChecked();
    fireEvent.click(form.getByRole('checkbox', { name: 'ev' }));
    fireEvent.click(form.getByRole('checkbox', { name: 'ofis' }));
    fireEvent.click(form.getByRole('button', { name: 'Kaydet' }));
    await waitFor(() => expect(screen.queryByRole('form', { name: 'veli@test: düzenle' })).toBeNull());
    expect(sent('PUT')).toEqual([{ url: '/auth/users/u_veli', method: 'PUT', body: { name: '', role: 'member', all_computers: false, computers: ['ofis'] } }]);

    form = await edit();
    fireEvent.click(form.getByRole('radio', { name: /Firma yöneticisi/ }));
    fireEvent.click(form.getByRole('button', { name: 'Kaydet' }));
    await waitFor(() => expect(sent('PUT')[1]?.body).toEqual({ name: '', role: 'company_admin' }));
  });

  it('puts an account in another company, with the computers of that one', async () => {
    companies.push({ id: 'c_1', name: 'Kuzey Ltd', accounts: 0, computers: 1 });
    render(<AccountsSection />);
    fireEvent.click(await screen.findByRole('checkbox', { name: 'ofis' }));
    fireEvent.change(await screen.findByLabelText('Firması'), { target: { value: 'c_1' } });
    expect(screen.queryByRole('checkbox', { name: 'ofis' })).toBeNull();
    expect(screen.queryByRole('radio', { name: /Sunucu yöneticisi/ })).toBeNull();
    fireEvent.click(screen.getByRole('checkbox', { name: 'kuzey-pc' }));
    fill('musteri@test', 'long-password');
    expect((await screen.findByText('musteri@test')).closest('li')).toHaveTextContent('Kuzey Ltd · Kullanıcı · 1 bilgisayar');
    expect(sent('POST')[0].body).toMatchObject({ company: 'c_1', computers: ['kuzey-pc'] });
  });

  it('gives an account that is there already a name and another company', async () => {
    companies.push({ id: 'c_1', name: 'Kuzey Ltd', accounts: 0, computers: 1 });
    users.push({ id: 'u_veli', email: 'veli@test', name: 'veli@test', role: 'admin', company: 'main', all_computers: true });
    render(<AccountsSection />);
    fireEvent.click(await screen.findByRole('button', { name: 'veli@test: düzenle' }));
    const form = within(screen.getByRole('form', { name: 'veli@test: düzenle' }));
    expect(form.getByLabelText('Adı')).toHaveValue('');
    fireEvent.change(form.getByLabelText('Adı'), { target: { value: ' Veli Kaya ' } });
    fireEvent.change(form.getByLabelText('Firması'), { target: { value: 'c_1' } });
    // Nobody runs the server from a customer's company.
    expect(form.getByRole('radio', { name: /Firma yöneticisi/ })).toBeChecked();
    fireEvent.click(form.getByRole('radio', { name: /Kullanıcı/ }));
    expect(form.queryByRole('checkbox', { name: 'ofis' })).toBeNull();
    fireEvent.click(form.getByRole('checkbox', { name: 'kuzey-pc' }));
    fireEvent.click(form.getByRole('button', { name: 'Kaydet' }));
    await waitFor(() => expect(screen.getByText('veli@test').closest('li')).toHaveTextContent('Veli Kaya · Kuzey Ltd · Kullanıcı · 1 bilgisayar'));
    expect(sent('PUT')[0].body).toEqual({ name: 'Veli Kaya', company: 'c_1', role: 'member', all_computers: false, computers: ['kuzey-pc'] });
  });

  it('leaves who signed up in the company of their own', async () => {
    companies.push({ id: 'c_1', name: 'Kuzey Ltd', accounts: 0, computers: 1 }, { id: 'c_2', name: 'Can Ak', accounts: 1, computers: 1, signed_up: true });
    users.push({ id: 'u_veli', email: 'veli@test', role: 'member', company: 'main' }, { id: 'u_can', email: 'can@test', role: 'company_admin', company: 'c_2' });
    render(<AccountsSection />);
    fireEvent.click(await screen.findByRole('button', { name: 'can@test: düzenle' }));
    expect(within(screen.getByRole('form', { name: 'can@test: düzenle' })).queryByLabelText('Firması')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'veli@test: düzenle' }));
    const choices = within(within(screen.getByRole('form', { name: 'veli@test: düzenle' })).getByLabelText('Firması')).getAllByRole('option');
    expect(choices.map((o) => o.textContent)).toEqual(['Ana firma', 'Kuzey Ltd']);
  });

  it('lets an admin change only the name of their own account', async () => {
    users.push({ id: ME, email: 'ben@test', role: 'admin', company: 'main' });
    render(<AccountsSection />);
    fireEvent.click(await screen.findByRole('button', { name: 'ben@test: düzenle' }));
    expect(screen.queryByRole('button', { name: 'ben@test: Sil' })).toBeNull();
    const form = within(screen.getByRole('form', { name: 'ben@test: düzenle' }));
    expect(form.queryByRole('radio')).toBeNull();
    fireEvent.change(form.getByLabelText('Adı'), { target: { value: 'Samet' } });
    fireEvent.click(form.getByRole('button', { name: 'Kaydet' }));
    await waitFor(() => expect(sent('PUT')[0]?.body).toEqual({ name: 'Samet' }));
    // The panel asks who it is now.
    await waitFor(() => expect(calls.some((c) => c.url === '/auth/refresh')).toBe(true));
  });

  it('says where another company comes from when there is only one', async () => {
    users.push({ id: 'u_veli', email: 'veli@test', role: 'member', company: 'main' });
    render(<AccountsSection />);
    fireEvent.click(await screen.findByRole('button', { name: 'veli@test: düzenle' }));
    expect(await screen.findByText(/önce aşağıdaki Firmalar bölümünden/)).toBeInTheDocument();
  });

  it('keeps a company admin below who runs the server', async () => {
    users = [
      { id: 'u_op', email: 'isleten@test', role: 'admin', company: 'main' },
      { id: ME, email: 'ben@test', role: 'company_admin', company: 'main' },
      { id: 'u_veli', email: 'veli@test', role: 'member', company: 'main', all_computers: true },
    ];
    useAppStore.setState({ auth: signedIn('company_admin') });
    render(<AccountsSection />);
    expect((await screen.findByText('veli@test')).closest('li')).toHaveTextContent('bütün bilgisayarlar');
    expect(screen.getAllByRole('button', { name: /: düzenle/ }).map((b) => b.getAttribute('aria-label'))).toEqual(['ben@test: düzenle', 'veli@test: düzenle']);
    expect(screen.queryByRole('radio', { name: /Sunucu yöneticisi/ })).toBeNull();
    expect(screen.queryByLabelText('Firması')).toBeNull();
  });

  it('lets somebody in who lost their phone', async () => {
    users.push({ id: 'u_1', email: 'ayse@example.com', role: 'member', company: 'main', two_factor: true });
    render(<AccountsSection />);
    expect(await screen.findByText(/iki adımlı giriş açık/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'ayse@example.com: İki adımlı girişi kapat' }));
    fireEvent.click(screen.getByRole('button', { name: 'Evet, kapat' }));
    await waitFor(() => expect(screen.queryByText(/iki adımlı giriş açık/)).toBeNull());
    expect(sent('DELETE').map((c) => c.url)).toEqual(['/auth/users/u_1/two-factor']);
    expect(screen.getByText('ayse@example.com')).toBeInTheDocument();
  });

  it('shows why an account was not added', async () => {
    render(<AccountsSection />);
    await screen.findByText('admin@test');
    fill('admin@test', 'phone-password');
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Bu e-posta ile zaten bir hesap var.'));
  });

  it('offers no changes to an account that may not manage', async () => {
    canManage = false;
    render(<AccountsSection />);
    await screen.findByText('admin@test');
    expect(screen.queryByRole('button', { name: 'Hesap ekle' })).toBeNull();
  });
});

describe('CompaniesSection', () => {
  const add = (name: string) => {
    fireEvent.change(screen.getByLabelText('Yeni firma'), { target: { value: name } });
    fireEvent.click(screen.getByRole('button', { name: 'Firma ekle' }));
  };

  it('adds, renames and deletes a company', async () => {
    render(<CompaniesSection />);
    expect((await screen.findByText('Ana firma')).closest('li')).toHaveTextContent('1 hesap · 2 cihaz');
    expect(screen.queryByRole('button', { name: 'Ana firma: Sil' })).toBeNull();

    add(' Kuzey ');
    fireEvent.click(await screen.findByRole('button', { name: 'Kuzey: adını değiştir' }));
    fireEvent.change(screen.getByLabelText('Kuzey: yeni ad'), { target: { value: 'Kuzey Ltd' } });
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }));
    await screen.findByText('Kuzey Ltd');
    expect(sent('PUT')).toEqual([{ url: '/companies/c_new', method: 'PUT', body: { name: 'Kuzey Ltd' } }]);

    fireEvent.click(await screen.findByRole('button', { name: 'Kuzey Ltd: Sil' }));
    fireEvent.click(screen.getByRole('button', { name: 'Evet, sil' }));
    await waitFor(() => expect(screen.queryByText('Kuzey Ltd')).toBeNull());
  });

  it('does not offer to delete one that is in use, and says why a name is refused', async () => {
    companies.push({ id: 'c_1', name: 'Kuzey Ltd', accounts: 1, computers: 0 });
    render(<CompaniesSection />);
    await screen.findByText('Kuzey Ltd');
    expect(screen.queryByRole('button', { name: 'Kuzey Ltd: Sil' })).toBeNull();
    add('Kuzey Ltd');
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu adla bir firma zaten var.');
    expect(screen.getByLabelText('Yeni firma')).toHaveValue('Kuzey Ltd');
  });
});
