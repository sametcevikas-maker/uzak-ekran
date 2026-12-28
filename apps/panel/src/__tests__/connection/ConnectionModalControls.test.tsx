import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ConnectionModal } from '@/components/ConnectionModal';
import { ScreenshotPanel } from '@/components/ScreenshotPanel';
import { SettingsPanel } from '@/components/SettingsPanel';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));

const COMPUTER = 'node-1';

beforeEach(() => {
  useAppStore.setState({
    computers: [{ id: COMPUTER, name: 'ofis', hostname: 'ofis', os: 'windows', online: true } as Computer],
    selectedComputerId: COMPUTER,
    screenshots: [],
    notifications: [],
  });
  (useWebRTC as jest.Mock).mockReturnValue({
    peerConnections: new Map(),
    dataChannels: new Map(),
    connections: new Map([[COMPUTER, { computerId: COMPUTER, status: 'connected' }]]),
    disconnect: jest.fn(),
    sendInput: jest.fn(),
  });
  jest.spyOn(HTMLMediaElement.prototype, 'play').mockImplementation(async () => {});
});

afterEach(() => jest.restoreAllMocks());

describe('remote screen controls', () => {
  it('fills the screen with the browser full screen', async () => {
    const request = jest.fn(async () => {});
    document.documentElement.requestFullscreen = request;
    HTMLElement.prototype.requestFullscreen = request;
    render(<ConnectionModal />);
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Tam ekran' }));
    });
    expect(request).toHaveBeenCalledTimes(1);
  });

  it('shows no shortcuts the browser cannot send, and no made-up quality figure', () => {
    render(<ConnectionModal />);
    expect(screen.queryByText('Task Manager')).not.toBeInTheDocument();
    expect(screen.queryByText('Kilitle')).not.toBeInTheDocument();
    expect(screen.queryByText('good')).not.toBeInTheDocument();
  });

  it('downloads a screenshot and lists it on the screenshots page', () => {
    jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({ drawImage: jest.fn() } as never);
    jest.spyOn(HTMLCanvasElement.prototype, 'toDataURL').mockReturnValue('data:image/png;base64,AAAA');
    const download = jest.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    const view = render(<ConnectionModal />);
    const video = view.container.querySelector('video') as HTMLVideoElement;
    const camera = screen.getByRole('button', { name: 'Ekran görüntüsü indir' });

    // No picture yet: an empty file would be worse than saying so.
    fireEvent.click(camera);
    expect(download).not.toHaveBeenCalled();
    expect(useAppStore.getState().screenshots).toEqual([]);
    expect(useAppStore.getState().notifications[0].title).toBe('Ekran görüntüsü alınamadı');

    Object.defineProperty(video, 'videoWidth', { value: 1920 });
    Object.defineProperty(video, 'videoHeight', { value: 1080 });
    fireEvent.click(camera);
    expect(download).toHaveBeenCalledTimes(1);
    expect(useAppStore.getState().screenshots).toMatchObject([{ computerId: COMPUTER, width: 1920, height: 1080 }]);
    view.unmount();

    render(<ScreenshotPanel />);
    expect(screen.getByText('ofis')).toBeInTheDocument();
    expect(screen.getByTitle('İndir')).toHaveAttribute('href', 'data:image/png;base64,AAAA');

    // A tap opens the picture large, Escape closes it.
    fireEvent.click(screen.getByText('1920 × 1080'));
    expect(screen.getAllByRole('img')).toHaveLength(2);
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.getAllByRole('img')).toHaveLength(1);
  });

  it('sends this device clipboard without leaving the screen', async () => {
    const sendLocalClipboard = jest.fn(async () => true);
    const disconnect = jest.fn();
    (useWebRTC as jest.Mock).mockReturnValue({
      ...(useWebRTC as jest.Mock)(),
      sendLocalClipboard,
      disconnect,
    });
    render(<ConnectionModal />);
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Panomu bu bilgisayara gönder' }));
    });
    expect(sendLocalClipboard).toHaveBeenCalledWith(COMPUTER);
    expect(useAppStore.getState().notifications[0].title).toBe('Pano gönderildi');
    expect(useAppStore.getState().selectedComputerId).toBe(COMPUTER);
    expect(disconnect).not.toHaveBeenCalled();
  });

  it('does not say the clipboard went when it did not', async () => {
    (useWebRTC as jest.Mock).mockReturnValue({ ...(useWebRTC as jest.Mock)(), sendLocalClipboard: jest.fn(async () => false) });
    render(<ConnectionModal />);
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Panomu bu bilgisayara gönder' }));
    });
    expect(useAppStore.getState().notifications).toEqual([]);
  });

  it('keeps screenshots out of the browser storage, which they would fill', () => {
    useAppStore.getState().addScreenshot({
      id: 's', computerId: COMPUTER, dataUrl: 'data:image/png;base64,SECRET', timestamp: '', width: 1, height: 1,
    });
    expect(localStorage.getItem('uzek-panel-storage') ?? '').not.toContain('SECRET');
  });
});

describe('settings page', () => {
  it('offers only settings that do something', () => {
    render(<SettingsPanel />);
    expect(screen.getByText('Tema')).toBeInTheDocument();
    expect(screen.getByText('Ortak panoyu senkronize et')).toBeInTheDocument();
    expect(screen.getAllByRole('button').map((b) => b.textContent)).toEqual(['Şifreyi değiştir']);
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
    expect(screen.queryByText(/İki Faktörlü|Codec|Bant Genişliği/)).not.toBeInTheDocument();
  });
});
