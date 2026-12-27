import '../signaling/textEncoding';
import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ConnectionModal } from '@/components/ConnectionModal';
import { RecordingsPanel } from '@/components/RecordingsPanel';
import { useWebRTC } from '@/components/WebRTCProvider';
import {
  formatLength,
  parseRecordingStatus,
  recordedMs,
  recordingControl,
  recordingEndNotice,
  recordingFileName,
  type Recording,
  type RecordingStatus,
} from '@/lib/recordings';
import { useAppStore } from '@/store';
import { signedIn } from '../chat/rows';
import type { Computer } from '@/types';

jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));
jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const status = (s: Partial<RecordingStatus> = {}): RecordingStatus =>
  ({ number: 1, on: false, running: false, elapsedMs: 0, end: null, saved: null, at: 1000, ...s });
const recording = (id: string, startedAt: string): Recording =>
  ({ id, startedAt, durationMs: 151_000, sizeBytes: 5 * 1024 * 1024, width: 1366, height: 768, type: 'video/mp4' });
const computer = (id: string, name: string, online: boolean, recordings = 'true') =>
  ({ id, name, hostname: name, os: 'windows', online, metadata: { recordings } }) as unknown as Computer;

describe('lib/recordings', () => {
  it('reads what the agent says', () => {
    const say = (text: string) => parseRecordingStatus(new TextEncoder().encode(text), 5);
    expect(say('{"number":2,"on":true,"running":true,"elapsedMs":1500,"end":null,"saved":null}'))
      .toEqual({ number: 2, on: true, running: true, elapsedMs: 1500, end: null, saved: null, at: 5 });
    expect(say('{')).toBeNull();
    expect(say('{}')).toBeNull();
    expect(Array.from(new Uint8Array(recordingControl(true)))).toEqual([0x34, 1]);
    expect(Array.from(new Uint8Array(recordingControl(false)))).toEqual([0x34, 0]);
  });

  it('counts only while pictures are written', () => {
    expect(recordedMs(status({ on: true, running: true, elapsedMs: 500 }), 3000)).toBe(2500);
    expect(recordedMs(status({ on: true, running: false, elapsedMs: 500 }), 3000)).toBe(500);
    expect([0, 61_999, 3_723_000].map(formatLength)).toEqual(['0:00', '1:01', '1:02:03']);
  });

  it('says why a recording ended', () => {
    const notice = (s: Partial<RecordingStatus>) => recordingEndNotice(status({ elapsedMs: 151_000, saved: 'x', ...s }), 'Ofis');
    expect(notice({ end: 'stopped' })).toMatchObject({ type: 'success', message: expect.stringMatching(/^Ofis, 2:31\. Kayıtlar/) });
    expect(notice({ end: 'disk_full' })).toMatchObject({ type: 'warning', message: expect.stringContaining('Diskte 2 GB') });
    expect(notice({ end: 'failed', saved: null })).toMatchObject({ type: 'error', title: 'Kayıt alınamadı' });
    expect(notice({ end: 'stopped', saved: null }).message).toContain('Görüntü gelmeden durduruldu');
  });

  it('names a download after the computer and the local time', () => {
    const name = recordingFileName(recording('a', '2026-12-25T10:05:00Z'), 'Ofis: PC/1');
    const local = new Date('2026-12-25T10:05:00Z');
    expect(name).toBe(`Ofis_ PC_1 2026-12-25 ${String(local.getHours()).padStart(2, '0')}.${String(local.getMinutes()).padStart(2, '0')}.mp4`);
  });
});

describe('recording in the connection window', () => {
  const setRecording = jest.fn();
  const open = (touch: boolean, said?: RecordingStatus) => {
    window.matchMedia = ((query: string) => ({
      matches: touch && query === '(pointer: coarse)',
      addEventListener: () => {},
      removeEventListener: () => {},
    })) as unknown as typeof window.matchMedia;
    (useWebRTC as jest.Mock).mockReturnValue({
      peerConnections: new Map(),
      dataChannels: new Map(),
      connections: new Map([['pc', { computerId: 'pc', status: 'connected', recording: said }]]),
      disconnect: jest.fn(),
      setRecording,
    });
    useAppStore.setState({ computers: [computer('pc', 'Ofis', true)], selectedComputerId: 'pc', touchHintSeen: true });
    return render(<ConnectionModal />);
  };
  beforeEach(() => {
    setRecording.mockClear();
    jest.useFakeTimers({ now: 1000 });
  });
  afterEach(() => jest.useRealTimers());

  it('offers nothing with an agent that cannot record', () => {
    open(false);
    expect(screen.queryByRole('button', { name: 'Kaydı başlat' })).not.toBeInTheDocument();
  });

  it('starts only when asked, and shows the time while it runs', () => {
    const view = open(false, status());
    expect(setRecording).not.toHaveBeenCalled();
    expect(screen.queryByRole('status', { name: 'Kaydediliyor' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Kaydı başlat' }));
    expect(setRecording).toHaveBeenLastCalledWith('pc', true);
    view.unmount();

    open(false, status({ on: true, running: true }));
    act(() => void jest.advanceTimersByTime(65_000));
    expect(screen.getByRole('status', { name: 'Kaydediliyor' })).toHaveTextContent('1:05');
    fireEvent.click(screen.getByRole('button', { name: 'Kaydı durdur' }));
    expect(setRecording).toHaveBeenLastCalledWith('pc', false);
  });

  it('on a phone is in the menu, and stays visible when the bar is hidden', () => {
    open(true, status({ on: true, running: true }));
    fireEvent.click(screen.getByRole('button', { name: /^Dokunma biçimi/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Kaydı durdur' }));
    expect(setRecording).toHaveBeenCalledWith('pc', false);
    fireEvent.click(screen.getByRole('button', { name: 'Çubuğu gizle' }));
    expect(screen.getByRole('status', { name: 'Kaydediliyor' })).toBeInTheDocument();
  });
});

describe('the recordings page', () => {
  let requests: string[];
  let answers: Record<string, { status: number; body: unknown }>;
  const show = async (computers: Computer[], role = 'admin') => {
    useAppStore.setState({ computers, notifications: [], auth: signedIn(role) });
    await act(async () => void render(<RecordingsPanel />));
  };
  const press = (name: string | RegExp) => act(async () => void fireEvent.click(screen.getAllByRole('button', { name })[0]));

  beforeEach(() => {
    requests = [];
    answers = {
      'GET /nodes/ev/recordings': { status: 200, body: { recordings: [recording('20261225-100000', '2026-12-25T10:00:00Z')] } },
      'GET /nodes/ofis/recordings': { status: 200, body: { recordings: [recording('20261226-100000', '2026-12-26T10:00:00Z')] } },
      'POST /nodes/ofis/recordings/20261226-100000/link': { status: 200, body: { link: 'LINK' } },
      'DELETE /nodes/ofis/recordings/20261226-100000': { status: 204, body: undefined },
    };
    global.fetch = jest.fn(async (url: string, init: RequestInit) => {
      const key = `${init.method} ${url.replace('/api/control-plane', '')}`;
      requests.push(key);
      const answer = answers[key] ?? { status: 502, body: { code: 'agent_failed' } };
      return { ok: answer.status < 400, status: answer.status, json: async () => {
        if (answer.body === undefined) throw new Error('empty');
        return answer.body;
      } };
    }) as unknown as typeof fetch;
  });
  afterEach(() => jest.restoreAllMocks());

  const two = [computer('ev', 'EVPC', true), computer('ofis', 'OFISPC', true)];

  it('lists what the computers that are on have, newest first', async () => {
    await show([...two, computer('dell', 'DELL', false), computer('eski', 'ESKIPC', true, '')]);
    expect(screen.getAllByRole('listitem').map((li) => /EVPC|OFISPC/.exec(li.textContent!)![0])).toEqual(['OFISPC', 'EVPC']);
    expect(screen.getAllByText('2:31 · 5 MB')).toHaveLength(2);
    expect(screen.getByText(/2 kayıt, 10 MB/)).toBeInTheDocument();
    expect(screen.getByText(/kayıtları görünmeyen: DELL/)).toBeInTheDocument();
    expect(screen.getByText(/güncellenmesi gereken: ESKIPC/)).toBeInTheDocument();
    expect(requests).toEqual(['GET /nodes/ev/recordings', 'GET /nodes/ofis/recordings']);

    // The list of computers is replaced every few seconds.
    await act(async () => useAppStore.setState({ computers: two.map((c) => ({ ...c })) }));
    expect(requests).toHaveLength(2);
  });

  it('shows one computer’s problem next to the other’s recordings', async () => {
    answers['GET /nodes/ofis/recordings'] = { status: 504, body: { code: 'agent_timeout' } };
    await show(two);
    expect(screen.getAllByRole('listitem')).toHaveLength(1);
    expect(screen.getByRole('alert')).toHaveTextContent('OFISPC: Bilgisayar yanıt vermedi.');
  });

  it('plays one, and goes on where it was after an interruption', async () => {
    await show(two);
    await press(/^İzle: OFISPC/);
    const player = () => document.querySelector('video') as HTMLVideoElement;
    expect(player().src).toMatch(/^http:\/\/localhost:8080\/api\/v1\/recordings\/play\/LINK\/OFISPC%202026-12-26%20\d\d\.\d\d\.mp4$/);
    expect(player()).toHaveAttribute('controls');

    player().currentTime = 42;
    fireEvent.error(player());
    expect(document.querySelector('video')).toBeNull();
    await press('Tekrar dene');
    fireEvent.loadedMetadata(player());
    expect(player().currentTime).toBe(42);

    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('downloads one', async () => {
    let href = '';
    jest.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { href = this.href; });
    await show(two);
    await press('İndir');
    expect(href).toMatch(/\/recordings\/play\/LINK\/.*\.mp4\?download=1$/);
  });

  it('deletes one only after a question', async () => {
    const confirm = jest.spyOn(window, 'confirm').mockReturnValue(false);
    await show(two);
    await press('Sil');
    expect(requests).not.toContain('DELETE /nodes/ofis/recordings/20261226-100000');

    confirm.mockReturnValue(true);
    answers['GET /nodes/ofis/recordings'] = { status: 200, body: { recordings: [] } };
    await press('Sil');
    expect(requests).toContain('DELETE /nodes/ofis/recordings/20261226-100000');
    expect(screen.getAllByRole('listitem')).toHaveLength(1);
    expect(useAppStore.getState().notifications).toEqual([]);
  });

  it('does not offer deleting to who only uses the computers', async () => {
    await show(two, 'member');
    expect(screen.getAllByRole('button', { name: 'İndir' })).toHaveLength(2);
    expect(screen.queryByRole('button', { name: 'Sil' })).not.toBeInTheDocument();
  });

  it('tells how to make the first one', async () => {
    answers['GET /nodes/ev/recordings'] = { status: 200, body: { recordings: [] } };
    await show([two[0]]);
    expect(screen.getByText('Henüz kayıt yok')).toBeInTheDocument();
  });
});
