import { act, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { Toaster } from '@/components/Toaster';
import { useAppStore } from '@/store';

const add = (type: 'success' | 'info' | 'warning' | 'error', title: string, action?: () => void) =>
  act(() => useAppStore.getState().addNotification({ type, title, message: '-', action: action && { label: 'Aç', onClick: action } }));

const wait = (ms: number) => act(() => void jest.advanceTimersByTime(ms));

const visibility = (state: 'visible' | 'hidden') => {
  Object.defineProperty(document, 'visibilityState', { value: state, configurable: true });
  act(() => void document.dispatchEvent(new Event('visibilitychange')));
};

beforeEach(() => {
  jest.useFakeTimers();
  useAppStore.setState({ notifications: [], meetingId: null });
  visibility('visible');
});

afterEach(() => jest.useRealTimers());

describe('toasts', () => {
  it('close themselves, a warning and one with a button later than the rest', () => {
    render(<Toaster />);
    add('success', 'gitti');
    add('warning', 'dikkat');
    add('info', 'davet', () => {});
    add('error', 'hata');

    wait(6_000);
    expect(screen.queryByText('gitti')).not.toBeInTheDocument();
    expect(screen.getByText('dikkat')).toBeInTheDocument();
    wait(4_000);
    expect(screen.queryByText('dikkat')).not.toBeInTheDocument();
    expect(screen.getByText('davet')).toBeInTheDocument();
    wait(20_000);
    expect(screen.queryByText('davet')).not.toBeInTheDocument();
    // An error waits to be read.
    wait(600_000);
    expect(screen.getByText('hata')).toBeInTheDocument();
  });

  it('wait while the page is not on screen', () => {
    render(<Toaster />);
    visibility('hidden');
    add('success', 'gitti');
    wait(600_000);
    expect(screen.getByText('gitti')).toBeInTheDocument();
    visibility('visible');
    wait(6_000);
    expect(screen.queryByText('gitti')).not.toBeInTheDocument();
  });

  it('keep their own time when another one comes', () => {
    render(<Toaster />);
    add('success', 'ilk');
    wait(4_000);
    add('success', 'ikinci');
    wait(2_000);
    expect(screen.queryByText('ilk')).not.toBeInTheDocument();
    expect(screen.getByText('ikinci')).toBeInTheDocument();
  });
});
