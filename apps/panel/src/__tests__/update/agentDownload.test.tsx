import { act, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { AgentDownload } from '@/components/AgentDownload';
import { useAppStore } from '@/store';
import { answer, signedIn } from '../chat/rows';

const URL = 'https://github.com/sametcevikas-maker/uzak-ekran/releases/download/agent-v1.0.12/UzakEkran-Agent-1.0.12-win-x64.zip';

const serve = (body: unknown, status = 200) => {
  global.fetch = jest.fn(() => answer(body, status)) as unknown as typeof fetch;
};
const show = () => act(async () => void render(<AgentDownload />));

beforeEach(() => useAppStore.setState({ auth: signedIn() }));

describe('AgentDownload', () => {
  it('links to the package of the newest release', async () => {
    serve({ version: '1.0.12', download_url: URL, download_size: 97630620 });
    await show();
    expect(screen.getByRole('link', { name: 'Kurulum paketini indir' })).toHaveAttribute('href', URL);
    expect(screen.getByText(/sürüm 1\.0\.12, 93\.1 MB/)).toBeInTheDocument();
    expect(global.fetch).toHaveBeenCalledWith('/api/control-plane/agent-release', expect.anything());
  });

  it.each([
    ['a release without the package', { version: '1.0.12', download_url: '' }, 200],
    ['an older control plane', { version: '1.0.12' }, 200],
    ['no answer', {}, 500],
  ])('shows nothing for %s', async (_, body, status) => {
    serve(body, status);
    await show();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });
});
