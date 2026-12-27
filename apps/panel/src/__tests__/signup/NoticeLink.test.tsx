import { fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { AuthScreen } from '@/components/AuthScreen';
import { blocksOf } from '@/components/NoticeLink';
import { useAppStore } from '@/store';
import { answer } from '../chat/rows';

const serve = (state: object, text: string | null) => {
  global.fetch = jest.fn((url: string) =>
    url.endsWith('/auth/notice') ? (text === null ? answer({ error: 'x' }, 404) : answer({ text })) : answer(state),
  ) as unknown as typeof fetch;
};

beforeEach(() => useAppStore.getState().logout());

describe('the text on personal data', () => {
  it('can be read before signing up, without agreeing to anything', async () => {
    serve({ open: true, notice: true }, '# Metin\n\nBir <b>açıklama</b>.\n\n- bir\n- iki');
    render(<AuthScreen />);
    fireEvent.click(await screen.findByRole('button', { name: 'Üye ol' }));
    expect(screen.getByText(/Üye olmadan önce okuyun/)).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /aydınlatma metni/ }));
    expect(await screen.findByRole('heading', { name: 'Metin' })).toBeInTheDocument();
    expect(screen.getByText('Bir <b>açıklama</b>.')).toBeInTheDocument();
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('is not offered by a server without one', async () => {
    serve({ open: true }, null);
    render(<AuthScreen />);
    await screen.findByRole('button', { name: 'Üye ol' });
    expect(screen.queryByRole('button', { name: /aydınlatma metni/ })).not.toBeInTheDocument();
  });

  it('says so when it cannot be read', async () => {
    serve({ open: false, notice: true }, null);
    render(<AuthScreen />);
    fireEvent.click(await screen.findByRole('button', { name: /aydınlatma metni/ }));
    expect(await screen.findByText(/Metin açılamadı/)).toBeInTheDocument();
  });

  it('keeps wrapped lines together', () => {
    expect(blocksOf('## Baş\r\nbir\r\niki\r\n\r\n- a\r\n  b\r\n- c\r\nson')).toEqual([
      { kind: 'heading', text: 'Baş' },
      { kind: 'text', text: 'bir iki' },
      { kind: 'list', items: ['a b', 'c son'] },
    ]);
  });
});
