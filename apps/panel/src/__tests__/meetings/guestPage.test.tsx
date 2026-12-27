import React from 'react';
import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { TextDecoder, TextEncoder } from 'util';

global.TextDecoder ??= TextDecoder as typeof global.TextDecoder; // jsdom has none, and livekit-client asks for both
global.TextEncoder ??= TextEncoder;

const answers = (notice: boolean) => {
  global.fetch = jest.fn((input: RequestInfo | URL) => {
    const body = String(input).endsWith('/auth/signup')
      ? { open: false, notice }
      : { title: 'Teklif', host_name: 'Ali', starts_at: null, ended: false, started: true, recording: true, waits: true, secure_url: 'https://pc.example' };
    return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(body) } as Response);
  }) as unknown as typeof fetch;
};

it.each([true, false])('says whose meeting it is and, where the server has a text on personal data (%s), offers it', async (notice) => {
  answers(notice);
  window.history.replaceState(null, '', '#s3cret'); // no hashchange, which reloads the page
  const { default: GuestMeeting } = await import('@/components/meeting/GuestMeeting');
  render(<GuestMeeting />);
  expect(await screen.findByRole('heading', { name: 'Teklif' })).toBeInTheDocument();
  expect(screen.getByText('Toplantı sürüyor, yöneten Ali')).toBeInTheDocument();
  expect(screen.getByText('Bu toplantı şu an kaydediliyor.')).toBeInTheDocument();
  // A page over http has no camera, so it points to the one that has.
  expect(screen.getByRole('link', { name: /güvenli adresi aç/ })).toHaveAttribute('href', 'https://pc.example/misafir#s3cret');
  expect(screen.queryAllByRole('button', { name: /aydınlatma metni/ })).toHaveLength(notice ? 1 : 0);
});
