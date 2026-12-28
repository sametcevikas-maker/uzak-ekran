import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { FileTransferPanel } from '@/components/FileTransferPanel';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import type { DirectoryListing } from '@/lib/filetransfer/protocol';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));

const COMPUTER = 'node-1';
const root: DirectoryListing = { path: 'C:\\', parent: '', error: null, entries: [
  { name: 'Belgeler', path: 'C:\\Belgeler', dir: true, size: 0, modified: 0 },
] };
const folder: DirectoryListing = { path: 'C:\\Belgeler', parent: 'C:\\', error: null, entries: [
  { name: 'rapor.pdf', path: 'C:\\Belgeler\\rapor.pdf', dir: false, size: 10, modified: 0 },
] };

let download: jest.Mock;
let list: jest.Mock;

const open = async (coarse: boolean) => {
  window.matchMedia = ((query: string) => ({
    matches: coarse && query === '(pointer: coarse)',
    addEventListener: () => {},
    removeEventListener: () => {},
  })) as unknown as typeof window.matchMedia;
  await act(async () => void render(<FileTransferPanel />));
};

const entry = (name: string) => screen.getByRole('button', { name: new RegExp(name) });
const touch = (name: string) => act(async () => void fireEvent.click(entry(name)));

beforeEach(() => {
  jest.useFakeTimers();
  download = jest.fn();
  list = jest.fn(async (_id: string, path: string) => (path === 'C:\\Belgeler' ? folder : root));
  useAppStore.setState({ fileTransfers: [], computers: [], transferTargetId: COMPUTER });
  (useWebRTC as jest.Mock).mockReturnValue({
    connections: new Map([[COMPUTER, { computerId: COMPUTER, status: 'connected' }]]),
    listRemoteDirectory: list,
    downloadRemoteFile: download,
  });
});

afterEach(() => jest.useRealTimers());

describe('the folders of the other computer', () => {
  it('opens a folder and takes a file with one tap on a phone', async () => {
    await open(true);
    await touch('Belgeler');
    expect(list).toHaveBeenLastCalledWith(COMPUTER, 'C:\\Belgeler');
    // The second tap of a double tap lands on what has just appeared: it is dropped.
    await touch('rapor');
    expect(download).not.toHaveBeenCalled();
    act(() => void jest.advanceTimersByTime(600));
    await touch('rapor');
    expect(download).toHaveBeenCalledTimes(1);
    expect(download).toHaveBeenCalledWith(COMPUTER, 'C:\\Belgeler\\rapor.pdf', 'rapor.pdf');
  });

  it('still takes a double click with a mouse', async () => {
    await open(false);
    await touch('Belgeler');
    expect(list).toHaveBeenCalledTimes(1);
    await act(async () => void fireEvent.doubleClick(entry('Belgeler')));
    expect(list).toHaveBeenLastCalledWith(COMPUTER, 'C:\\Belgeler');
    await act(async () => void fireEvent.keyDown(entry('rapor'), { key: 'Enter' }));
    expect(download).toHaveBeenCalledTimes(1);
  });

  it('shows the folder asked for last, whatever is answered last', async () => {
    let answerRoot!: (l: DirectoryListing) => void;
    list.mockImplementation((_id: string, path: string) =>
      path === '' ? new Promise((resolve) => (answerRoot = resolve)) : Promise.resolve(folder));
    await open(false);
    const box = screen.getByPlaceholderText('Sürücüler');
    fireEvent.change(box, { target: { value: 'C:\\Belgeler' } });
    await act(async () => void fireEvent.submit(box.closest('form')!));
    await act(async () => answerRoot(root));
    expect(entry('rapor')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Belgeler$/ })).not.toBeInTheDocument();
  });
});
