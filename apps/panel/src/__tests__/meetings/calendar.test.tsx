import '@testing-library/jest-dom';
import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { MeetingsPanel } from '@/components/meeting/MeetingsPanel';
import { loadMeetings, meetingsToAnnounce } from '@/hooks/useMeetingList';
import { daysHere, describeRepeat, feedAddress, formatMinutes, layOutDay, repeatChoice, subscribeAddress, weekStart, weekTitle, type Occurrence } from '@/lib/calendar';
import { groupMeetings, type Meeting, type Plan } from '@/lib/meetings';
import { useAppStore } from '@/store';

Element.prototype.scrollIntoView = () => undefined; // jsdom has none

const plan = (more: Partial<Plan> = {}): Plan => ({ firstAt: '2027-01-04T07:00:00Z', minutes: 60, zone: 'UTC', repeat: 'weekly', every: 1, days: [1], until: '', ...more });
const meeting = (id: string, more: Partial<Meeting> = {}): Meeting => ({
  id, title: id, hostName: 'Ali', isHost: true, createdAt: '2027-01-01T00:00:00Z', startsAt: null, plan: null, endedAt: null, people: 0, recording: false, recordings: 0, guestLink: false, waiting: 0, chatId: null, ...more,
});

test('how it repeats is said in words', () => {
  expect(describeRepeat(null)).toBe('');
  expect(describeRepeat(plan({ repeat: '' }))).toBe('');
  expect(describeRepeat(plan({ repeat: 'daily' }))).toBe('Her gün');
  expect(describeRepeat(plan({ days: [1, 2, 3, 4, 5] }))).toBe('Hafta içi her gün');
  expect(describeRepeat(plan({ days: [1, 4] }))).toBe('Her hafta Pzt, Per');
  expect(describeRepeat(plan({ every: 2, days: [1, 2, 3, 4, 5] }))).toBe('2 haftada bir Pzt, Sal, Çar, Per, Cum');
  expect(describeRepeat(plan({ repeat: 'monthly', until: '2027-06-30' }))).toBe('Her ay ayın 4. günü, son gün 30 Haziran 2027');
  expect([45, 60, 90].map(formatMinutes)).toEqual(['45 dk', '1 saat', '1 saat 30 dk']);
  expect([null, plan(), plan({ every: 2 }), plan({ days: [1, 2, 3, 4, 5] }), plan({ repeat: 'monthly' })].map(repeatChoice)).toEqual(['once', 'weekly', 'biweekly', 'working', 'monthly']);
});

test('days are those of this clock, not of whoever planned it', () => {
  // Half past midnight on Monday and Sunday in Istanbul is the evening before in UTC.
  expect(daysHere(plan({ firstAt: '2027-01-03T21:30:00Z', zone: 'Europe/Istanbul', days: [1, 7] }))).toEqual([6, 7]);
  expect(daysHere(plan({ zone: 'Europe/Istanbul', days: [1, 7] }))).toEqual([1, 7]);
});

test('a week begins on Monday, also across the new year', () => {
  const monday = new Date(2026, 11, 28);
  for (const day of [new Date(2026, 11, 28, 0, 0), new Date(2026, 11, 31, 12), new Date(2027, 0, 3, 23, 59)]) expect(weekStart(day)).toEqual(monday);
  expect(weekTitle(monday)).toBe('28 Aralık 2026 – 3 Ocak 2027');
  expect(weekTitle(new Date(2027, 0, 4))).toBe('4 – 10 Ocak 2027');
});

test('what overlaps is side by side, and what lasts past midnight is on both days', () => {
  const day = new Date(2027, 0, 4);
  const at = (hour: number, minute = 0) => new Date(2027, 0, 4, hour, minute);
  const held = (id: string, startsAt: Date, endsAt: Date): Occurrence => ({ meeting: meeting(id), startsAt, endsAt });
  const all = [held('c', at(10, 30), at(11)), held('a', at(9), at(12)), held('b', at(9, 30), at(10)), held('alone', at(14), at(14, 5)), held('night', at(23), at(25)), held('late', at(23, 50), at(24, 20))];
  const shown = (blocks: ReturnType<typeof layOutDay>) => blocks.map((b) => [b.occurrence.meeting.id, b.top, b.height, b.lane, b.lanes]);
  expect(shown(layOutDay(all, day))).toEqual([
    ['a', 9, 3, 0, 2],
    ['b', 9.5, 0.5, 1, 2],
    ['c', 10.5, 0.5, 1, 2],
    ['alone', 14, 0.5, 0, 1],
    ['night', 23, 1, 0, 2],
    ['late', 23.5, 0.5, 1, 2],
  ]);
  expect(shown(layOutDay(all, new Date(2027, 0, 5)))).toEqual([
    ['night', 0, 1, 0, 2],
    ['late', 0, 0.5, 1, 2],
  ]);
});

test('one that repeats is announced each time, and stays among the coming ones while it lasts', () => {
  const now = Date.parse('2027-01-11T06:56:00Z');
  const reminded = new Set(['a 2027-01-04T07:00:00Z']);
  const next = meeting('a', { startsAt: '2027-01-11T07:00:00Z', plan: plan({ minutes: 180 }) });
  expect(meetingsToAnnounce([next], [next], now, reminded).soon).toEqual([next]);
  expect(groupMeetings([next], now + 170 * 60_000).coming).toEqual([next]);
  expect(groupMeetings([next], now + 190 * 60_000).past).toEqual([next]);
});

test('a phone is given the https address', () => {
  const address = feedAddress('T', 'https://pc.example/');
  expect(address).toBe('https://pc.example/api/v1/meetings/feed/T/uzak-ekran.ics');
  expect(subscribeAddress(address)).toBe('webcal://pc.example/api/v1/meetings/feed/T/uzak-ekran.ics');
  expect(feedAddress('T', '')).toBe('http://localhost:8080/api/v1/meetings/feed/T/uzak-ekran.ics');
});

describe('the page', () => {
  const token = `x.${btoa(JSON.stringify({ exp: 4e9 }))}.y`;
  const row = {
    id: 'kfm-qzra-xpt', title: 'Haftalık', host_name: 'Ali', is_host: true, created_at: '2027-01-01T00:00:00Z', starts_at: '2027-01-06T10:00:00Z', ended_at: null, people: 0,
    plan: { first_at: '2026-12-30T10:00:00Z', minutes: 45, zone: 'UTC', repeat: 'weekly', every: 1, days: [3], until: '' },
  };
  let calls: { method: string; path: string; body: unknown }[];
  let canCreate: boolean;
  const sent = (method: string) => calls.filter((c) => c.method === method);

  beforeEach(() => {
    jest.useFakeTimers({ now: new Date(2027, 0, 5, 12, 0), doNotFake: ['queueMicrotask', 'nextTick'] });
    calls = [];
    canCreate = true;
    useAppStore.setState((s) => ({
      auth: { ...s.auth, authenticated: true, token, refreshToken: 'r' },
      meetingList: null, meetingListError: null, meetingId: null, notifications: [],
      meetingPrefs: { ...s.meetingPrefs, calendar: true },
    }));
    global.fetch = jest.fn(async (url: string, init: RequestInit) => {
      const path = url.replace('/api/control-plane/meetings', '');
      const method = init.method!;
      calls.push({ method, path, body: init.body ? JSON.parse(init.body as string) : null });
      let body: unknown = { available: true, media: true, can_create: canCreate, secure_url: 'https://pc.example', meetings: [row] };
      if (path === '/people') body = { people: [{ id: 'u2', name: 'Ayşe', email: 'ayse@b.c' }] };
      else if (path === '/feed') body = { token: method === 'POST' && (JSON.parse(init.body as string) as { on: boolean }).on ? 'TOKEN' : '' };
      else if (path.startsWith('/calendar')) body = { meetings: [row], occurrences: path.includes('from=2027-01-04') ? [{ meeting_id: row.id, starts_at: '2027-01-06T10:00:00Z' }] : [] };
      else if (path.startsWith('/kfm')) body = { meeting: row, name: 'Ali', secure_url: '', invited: ['u2'] };
      else if (method === 'POST') body = { meeting: row };
      return { ok: true, status: 200, json: async () => body };
    }) as unknown as typeof fetch;
  });
  afterEach(() => jest.useRealTimers());

  const show = async () => {
    render(<MeetingsPanel />);
    await act(() => loadMeetings());
  };
  const press = (name: string | RegExp) => act(async () => void fireEvent.click(screen.getByRole('button', { name })));
  const OPEN = 'Haftalık, Çar 10:00';

  it('goes through the weeks', async () => {
    await show();
    expect(screen.getByRole('heading', { name: '4 – 10 Ocak 2027' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: OPEN }).closest('[data-day]')).toHaveAttribute('data-day', '3');
    await press('Sonraki hafta');
    expect(screen.getByRole('heading', { name: '11 – 17 Ocak 2027' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: OPEN })).toBeNull();
    await press('Bu hafta');
    expect(screen.getByRole('button', { name: OPEN })).toBeInTheDocument();
  });

  it('calls one day off, and puts it back', async () => {
    await show();
    await press(OPEN);
    expect(within(screen.getByRole('dialog')).getByText('Her hafta Çar')).toBeInTheDocument();
    await press('Yalnız bu günü iptal et');
    expect(sent('PUT')).toEqual([{ method: 'PUT', path: '/kfm-qzra-xpt/skipped', body: { at: '2027-01-06T10:00:00.000Z', skipped: true } }]);
    expect(screen.queryByRole('dialog')).toBeNull();
    await act(async () => useAppStore.getState().notifications[0].action!.onClick());
    expect(sent('PUT')[1].body).toEqual({ at: '2027-01-06T10:00:00.000Z', skipped: false });
  });

  it('changes one that has been held for a while, and keeps what is not changed', async () => {
    await show();
    await press(OPEN);
    await press('Haftalık: düzenle');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByLabelText('İlk toplantı')).toHaveValue('2026-12-30T10:00');
    expect(screen.getByRole('checkbox', { name: /Ayşe/ })).toBeChecked();
    fireEvent.change(screen.getByLabelText('Süresi'), { target: { value: '90' } });
    await press('Cum');
    await press('Kaydet');
    expect(sent('PUT')[0]).toEqual({
      method: 'PUT',
      path: '/kfm-qzra-xpt',
      body: { title: 'Haftalık', starts_at: '2026-12-30T10:00:00.000Z', minutes: 90, zone: 'UTC', repeat: 'weekly', every: 1, days: [3, 5], until: '', invited: ['u2'] },
    });
    expect(screen.getByText(/planlandı/)).toBeInTheDocument();
  });

  it('plans one at the hour that is pressed', async () => {
    await show();
    const friday = document.querySelector('[data-day="5"]')!;
    await act(async () => void fireEvent.click(friday, { clientY: 14.6 * 48 }));
    expect(screen.getByLabelText('Ne zaman')).toHaveValue('2027-01-08T14:30');
    fireEvent.change(screen.getByLabelText('Tekrar'), { target: { value: 'weekly' } });
    expect(screen.getByRole('button', { name: 'Cum' })).toHaveAttribute('aria-pressed', 'true');
    await press('Cum');
    fireEvent.submit(screen.getByRole('heading', { name: 'Toplantı planla' }).closest('form')!);
    expect(screen.getByRole('alert')).toHaveTextContent('günleri');
    await press('Sal');
    fireEvent.change(screen.getByLabelText(/^Son gün/), { target: { value: '2027-03-01' } });
    await act(async () => void fireEvent.submit(screen.getByRole('heading', { name: 'Toplantı planla' }).closest('form')!));
    expect(sent('POST')[0].body).toMatchObject({ repeat: 'weekly', days: [2], until: '2027-03-01', minutes: 60 });
  });

  it('is only looked at by an account for meetings only', async () => {
    canCreate = false;
    await show();
    await act(async () => void fireEvent.click(document.querySelector('[data-day="5"]')!, { clientY: 480 }));
    expect(screen.queryByRole('heading', { name: 'Toplantı planla' })).toBeNull();
  });

  it('gives a phone an address, and takes it away', async () => {
    await show();
    await press('Telefon takvimi');
    await press('Takvim adresi oluştur');
    expect(screen.getByLabelText('Takvim adresi')).toHaveValue('https://pc.example/api/v1/meetings/feed/TOKEN/uzak-ekran.ics');
    expect(screen.getByRole('link', { name: /Bu cihazın takvimine bağla/ })).toHaveAttribute('href', expect.stringMatching(/^webcal:/));
    await press('Takvim: Kapat');
    await press('Evet, adresi kaldır');
    expect(sent('POST')[1].body).toEqual({ on: false });
    expect(screen.getByRole('button', { name: 'Takvim adresi oluştur' })).toBeInTheDocument();
  });
});
