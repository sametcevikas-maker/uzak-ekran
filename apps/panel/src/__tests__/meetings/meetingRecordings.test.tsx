import '@testing-library/jest-dom';
import { act, fireEvent, render, renderHook, screen } from '@testing-library/react';
import type { Room } from 'livekit-client';
import { MeetingRecordings } from '@/components/meeting/MeetingRecordings';
import { useMeetingRecording } from '@/hooks/useMeetingRecording';
import { chapterAt, chapters } from '@/lib/meetingRecordings';
import { useAppStore } from '@/store';

jest.mock('@/lib/auth', () => ({ getValidAccessToken: async () => 'token' }));

const row = (id: string, more: object = {}) => ({
  id, meeting_id: 'kfm-qzra-xpt', title: 'Haftalık: plan', host_name: 'Ali', started_at: '2026-12-26T10:00:00Z',
  length_ms: 151_000, size: 5 * 1024 * 1024, end: 'stopped', can_delete: true, call: false, ...more,
});

let requests: string[];
let answers: Record<string, { status: number; body?: unknown }>;
beforeEach(() => {
  requests = [];
  answers = {};
  global.fetch = jest.fn(async (url: string, init: RequestInit) => {
    const key = `${init.method} ${url.replace('/api/control-plane/meetings', '')}`;
    requests.push(init.body ? `${key} ${init.body as string}` : key);
    const answer = answers[key] ?? { status: 500 };
    return { ok: answer.status < 400, status: answer.status, json: async () => answer.body };
  }) as unknown as typeof fetch;
  useAppStore.setState({
    notifications: [],
    meetingList: { available: true, mediaUp: true, canCreate: true, secureUrl: '', meetings: [] },
  });
});
afterEach(() => {
  jest.restoreAllMocks();
  jest.useRealTimers();
});

const notified = () => useAppStore.getState().notifications.map((n) => `${n.title}: ${n.message}`);
const press = (name: string | RegExp) => act(async () => void fireEvent.click(screen.getByRole('button', { name })));

test('what is in a recording reads as a list to jump around in', () => {
  const list = chapters([
    { atMs: 0, kind: 'none', who: '' },
    { atMs: 1000, kind: 'speaker', who: 'Ayşe' },
    { atMs: 1000, kind: 'camera', who: 'Ayşe' },
    { atMs: 5000, kind: 'computer', who: 'DELL' },
    { atMs: 9000, kind: 'camera', who: 'Burak' },
    { atMs: 9500, kind: 'screen', who: 'Burak' },
  ]);
  expect(list).toEqual([
    { atMs: 1000, text: 'Ayşe konuşuyor' },
    { atMs: 5000, text: 'DELL bilgisayarı paylaşılıyor' },
    { atMs: 9000, text: 'Paylaşım bitti' },
    { atMs: 9500, text: 'Burak ekranını paylaşıyor' },
  ]);
  expect([0, 1000, 8999, 60_000].map((ms) => chapterAt(list, ms))).toEqual([-1, 0, 1, 3]);
});

describe('the list', () => {
  const show = () => act(async () => void render(<MeetingRecordings />));

  it('plays one with its sound, and jumps to what somebody said', async () => {
    answers['GET /recordings'] = { status: 200, body: { recordings: [row('a')] } };
    answers['POST /recordings/a/link'] = { status: 200, body: { link: 'LINK', moments: [{ at_ms: 0, kind: 'none' }, { at_ms: 65_000, kind: 'speaker', who: 'Ayşe' }] } };
    jest.spyOn(HTMLMediaElement.prototype, 'play').mockResolvedValue();
    await show();
    expect(screen.getByText('2:31 · 5 MB')).toBeInTheDocument();
    await press(/^İzle: Haftalık/);
    const video = document.querySelector('video')!;
    expect(video.muted).toBe(false);
    expect(video.src).toMatch(/\/api\/v1\/meetings\/recordings\/play\/LINK\/Haftal%C4%B1k_%20plan%202026-12-26%20\d\d\.\d\d\.webm$/);
    await press(/1:05 ?Ayşe konuşuyor/);
    expect(video.currentTime).toBe(65);
  });

  it('awaits the end of one that goes on, and says why it ended early', async () => {
    jest.useFakeTimers();
    answers['GET /recordings'] = { status: 200, body: { recordings: [row('a', { end: '' })] } };
    await show();
    expect(screen.getByRole('button', { name: /^Kaydediliyor: / })).toBeDisabled();
    expect(screen.queryByRole('button', { name: /^Sil: / })).toBeNull();
    answers['GET /recordings'] = { status: 200, body: { recordings: [row('a', { end: 'disk_full' })] } };
    await act(async () => void jest.advanceTimersByTime(5000));
    expect(screen.getByRole('button', { name: /^İzle: / })).toHaveTextContent('Kayıtlara ayrılan yer dolduğu için durdu.');
    await act(async () => void jest.advanceTimersByTime(30_000));
    expect(requests).toHaveLength(2);
  });

  it('deletes one after a question, and only where that is allowed', async () => {
    answers['GET /recordings'] = { status: 200, body: { recordings: [row('a'), row('b', { title: 'Başka', can_delete: false })] } };
    answers['DELETE /recordings/a'] = { status: 204 };
    const confirm = jest.spyOn(window, 'confirm').mockReturnValue(false);
    await show();
    expect(screen.queryByRole('button', { name: /^Sil: Başka/ })).toBeNull();
    await press(/^Sil: /);
    expect(requests).toEqual(['GET /recordings']);
    confirm.mockReturnValue(true);
    await press(/^Sil: /);
    expect(requests).toEqual(['GET /recordings', 'DELETE /recordings/a', 'GET /recordings']);
  });

  it('is not there without meetings on the server', async () => {
    useAppStore.setState({ meetingList: null });
    await show();
    expect(screen.queryByText('Toplantılar ve aramalar')).toBeNull();
    expect(requests).toEqual([]);
  });
});

describe('the switch in the room', () => {
  const use = (mayRecord: boolean, isRecording = false) => {
    const room = { isRecording };
    const hook = renderHook(() => useMeetingRecording(room as Room, 'm', mayRecord));
    const news = (on: boolean) =>
      act(async () => {
        room.isRecording = on;
        hook.rerender();
      });
    return { ...hook, news };
  };

  it('does not tell whoever started it what they know, but tells how it ended', async () => {
    answers['POST /m/recording'] = { status: 204 };
    answers['GET /recordings'] = { status: 200, body: { recordings: [row('x'), row('a', { meeting_id: 'm', end: 'disk_full' })] } };
    const { result, news } = use(true);
    await act(async () => result.current.toggle());
    expect(requests).toEqual(['POST /m/recording {"on":true}']);
    expect(result.current).toMatchObject({ on: false, busy: true });
    await news(true);
    expect(result.current).toMatchObject({ on: true, busy: false, news: false });
    await news(false);
    expect(notified()).toEqual(['Kayıt durdu: Kayıtlara ayrılan yer dolduğu için durdu. Kayıtlar sayfasından izleyebilirsiniz.']);
  });

  it('tells everybody else, each time', async () => {
    const { result, news } = use(false, true); // it went on when they came in
    expect(result.current.news).toBe(true);
    act(() => result.current.dismiss());
    expect(result.current).toMatchObject({ on: true, news: false });
    await news(false);
    await news(true);
    expect(result.current.news).toBe(true);
    expect(requests).toEqual([]);
  });

  it('can be pressed again after it failed', async () => {
    answers['POST /m/recording'] = { status: 507, body: { code: 'disk_full' } };
    const { result, news } = use(true);
    await act(async () => result.current.toggle());
    expect(result.current.busy).toBe(false);
    expect(notified()).toEqual(['Kayıt başlatılamadı: Sunucuda kayıt için yer yok: en az 2 GB boş yer gerekiyor.']);
    await news(true); // somebody else started one
    expect(result.current.news).toBe(true);
  });
});
