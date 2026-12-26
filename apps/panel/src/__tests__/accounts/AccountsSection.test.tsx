import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { AccountsSection } from '@/components/AccountsSection';
import { useAppStore } from '@/store';

// A token whose exp is an hour away, so no refresh is attempted.
const token = `x.${btoa(JSON.stringify({ exp: Math.floor(Date.now() / 1000) + 3600 }))}.y`;

type Json = Record<string, unknown>;

let users: Json[];
let canManage: boolean;
let calls: { url: string; method: string; body: unknown }[];

function answer(body: unknown, status = 200) {
  return Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response);
}

beforeEach(() => {
  users = [{ id: 'u_admin', email: 'admin@test', role: 'admin', builtin: true }];
  canManage = true;
  calls = [];
  useAppStore.setState({ auth: { authenticated: true, token, refreshToken: 'r', user: null } });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input).replace('/api/control-plane', '');
    const method = init?.method ?? 'GET';
    const body = init?.body ? JSON.parse(String(init.body)) : null;
    calls.push({ url, method, body });
    if (url === '/auth/users' && method === 'GET') return answer({ users, can_manage: canManage, available: true });
    if (url === '/auth/users') {
      if (users.some((u) => u.email === body.email)) return answer({ error: 'x', code: 'email_taken' }, 409);
      users = [...users, { id: 'u_new', email: body.email, role: 'member', builtin: false }];
      return answer({}, 201);
    }
    users = users.filter((u) => `/auth/users/${u.id}` !== url);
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
  it('adds an account and deletes it again', async () => {
    render(<AccountsSection />);
    await screen.findByText('admin@test');
    expect(screen.queryByRole('button', { name: 'admin@test: Sil' })).toBeNull();

    fill(' Phone@Example.com ', 'phone-password', 'different-one');
    expect(screen.getByRole('alert')).toHaveTextContent('İki şifre aynı değil.');
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(0);

    fill(' Phone@Example.com ', 'phone-password');
    await screen.findByText('phone@example.com');
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ email: 'phone@example.com', password: 'phone-password' });
    await waitFor(() => expect(screen.getByLabelText('Yeni şifre')).toHaveValue(''));

    fireEvent.click(screen.getByRole('button', { name: 'phone@example.com: Sil' }));
    fireEvent.click(screen.getByRole('button', { name: 'Evet, sil' }));
    await waitFor(() => expect(screen.queryByText('phone@example.com')).toBeNull());
  });

  it('adds an account that only joins meetings', async () => {
    render(<AccountsSection />);
    await screen.findByText('admin@test');
    fireEvent.change(screen.getByLabelText('Adı (isteğe bağlı)'), { target: { value: ' Ayşe Kaya ' } });
    fireEvent.click(screen.getByRole('checkbox', { name: /Yalnız toplantı/ }));
    fill('ayse@example.com', 'long-password');
    await screen.findByText('ayse@example.com');
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ email: 'ayse@example.com', password: 'long-password', name: 'Ayşe Kaya', role: 'meeting' });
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
