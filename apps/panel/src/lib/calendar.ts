// When meetings take place (docs/adr/014-takvim.md). The control plane works
// out the days of one that repeats; the panel shows them and asks for changes.

import { controlPlaneUrl } from '@/lib/controlPlane';
import { request, toMeeting, type Meeting, type MeetingRow, type Plan } from '@/lib/meetings';

const MINUTE = 60_000;

/** What a plan form sends. */
export interface PlanInput {
  title: string;
  startsAt: Date;
  minutes: number;
  repeat: Plan['repeat'];
  every: number;
  days: number[];
  until: string;
  invited: string[];
}

export const ownZone = () => Intl.DateTimeFormat().resolvedOptions().timeZone;

const toBody = ({ startsAt, ...rest }: PlanInput) => ({ ...rest, starts_at: startsAt.toISOString(), zone: ownZone() });
const at = (id: string) => `/${encodeURIComponent(id)}`;

export const planMeeting = async (input: PlanInput): Promise<Meeting> =>
  toMeeting((await request<{ meeting: MeetingRow }>('POST', '', toBody(input))).meeting);

export const changeMeeting = async (id: string, input: PlanInput): Promise<Meeting> =>
  toMeeting((await request<{ meeting: MeetingRow }>('PUT', at(id), toBody(input))).meeting);

/** Calls one time of a meeting that repeats off, or puts it back. */
export const skipMeeting = (id: string, startsAt: string, skipped: boolean) =>
  request<null>('PUT', `${at(id)}/skipped`, { at: startsAt, skipped });

/** One time that a meeting is held. */
export interface Occurrence {
  meeting: Meeting;
  startsAt: Date;
  endsAt: Date;
}

export async function fetchCalendar(from: Date, to: Date): Promise<Occurrence[]> {
  const body = await request<{ meetings: MeetingRow[]; occurrences: { meeting_id: string; starts_at: string }[] | null }>(
    'GET',
    `/calendar?from=${from.toISOString()}&to=${to.toISOString()}`,
  );
  const meetings = new Map(body.meetings.map((m) => [m.id, toMeeting(m)]));
  return (body.occurrences ?? []).map(({ meeting_id, starts_at }) => {
    const meeting = meetings.get(meeting_id)!;
    const startsAt = new Date(starts_at);
    return { meeting, startsAt, endsAt: new Date(startsAt.getTime() + (meeting.plan?.minutes ?? 60) * MINUTE) };
  });
}

/** Where another calendar gets one meeting from, for some hours. */
export async function eventAddress(meeting: Meeting): Promise<string> {
  const { link } = await request<{ link: string }>('POST', `${at(meeting.id)}/ics`);
  const name = encodeURIComponent(`${meeting.title.replace(/[\\/:*?"<>|%#]/g, '_')}.ics`);
  return `${controlPlaneUrl()}/api/v1/meetings/ics/${link}/${name}`;
}

/** The secret in the address of this account's calendar; '' when it has none. */
export const fetchFeed = async () => (await request<{ token: string }>('GET', '/feed')).token;
/** A new address, in place of an older one; or none. */
export const switchFeed = async (on: boolean) => (await request<{ token: string }>('POST', '/feed', { on })).token;

/** Phones want https; the panel's https address leads to the control plane too. */
export const feedAddress = (token: string, secureUrl: string) =>
  `${(secureUrl || controlPlaneUrl()).replace(/\/+$/, '')}/api/v1/meetings/feed/${token}/uzak-ekran.ics`;

/** The address that a phone or computer takes to its calendar by itself. */
export const subscribeAddress = (address: string) => address.replace(/^https?:/, 'webcal:');

/** "45 dk", "1 saat", "1 saat 30 dk" */
export function formatMinutes(minutes: number): string {
  const hours = Math.floor(minutes / 60);
  return [hours && `${hours} saat`, minutes % 60 && `${minutes % 60} dk`].filter(Boolean).join(' ');
}

// ---- How it repeats ----

export const DAY_NAMES = ['Pzt', 'Sal', 'Çar', 'Per', 'Cum', 'Cmt', 'Paz'];
const WORKING_DAYS = [1, 2, 3, 4, 5];

/** 1 is Monday, 7 is Sunday. */
export const isoDay = (date: Date) => ((date.getDay() + 6) % 7) + 1;

const sameDays = (a: number[], b: number[]) => a.length === b.length && a.every((d, i) => d === b[i]);

/** "Her hafta Pzt, Per (30 Haziran 2027’ye kadar)"; '' for a meeting that is held once. */
export function describeRepeat(plan: Plan | null): string {
  if (!plan?.repeat) return '';
  const days = daysHere(plan);
  const every = plan.every > 1 ? `${plan.every} ` : '';
  let text: string;
  if (plan.repeat === 'daily') text = every ? `${every}günde bir` : 'Her gün';
  else if (plan.repeat === 'monthly') text = `${every ? `${every}ayda bir,` : 'Her ay'} ayın ${new Date(plan.firstAt).getDate()}. günü`;
  else if (!every && sameDays(days, WORKING_DAYS)) text = 'Hafta içi her gün';
  else text = `${every ? `${every}haftada bir` : 'Her hafta'} ${days.map((d) => DAY_NAMES[d - 1]).join(', ')}`;
  if (!plan.until) return text;
  const [y, m, d] = plan.until.split('-').map(Number);
  return `${text}, son gün ${new Date(y, m - 1, d).toLocaleDateString('tr-TR', { day: 'numeric', month: 'long', year: 'numeric' })}`;
}

/**
 * The days of the week it is on by this browser's clock. They are kept by the
 * clock of whoever planned it: half past midnight there may be the day before here.
 */
export function daysHere(plan: Plan): number[] {
  const first = new Date(plan.firstAt);
  const there = first.toLocaleDateString('en-US', { weekday: 'short', timeZone: plan.zone });
  const shift = isoDay(first) - (['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'].indexOf(there) + 1);
  return plan.days.map((d) => ((d - 1 + shift + 7) % 7) + 1).sort((a, b) => a - b);
}

/** What the form offers, and what each means. */
export const REPEATS = {
  once: { label: 'Tekrarlanmaz', repeat: '', every: 0 },
  daily: { label: 'Her gün', repeat: 'daily', every: 1 },
  working: { label: 'Hafta içi her gün', repeat: 'weekly', every: 1 },
  weekly: { label: 'Her hafta', repeat: 'weekly', every: 1 },
  biweekly: { label: 'İki haftada bir', repeat: 'weekly', every: 2 },
  monthly: { label: 'Her ay', repeat: 'monthly', every: 1 },
} as const;
export type RepeatChoice = keyof typeof REPEATS;

export function repeatChoice(plan: Plan | null): RepeatChoice {
  if (plan?.repeat === 'weekly') return plan.every === 2 ? 'biweekly' : sameDays(daysHere(plan), WORKING_DAYS) ? 'working' : 'weekly';
  return plan?.repeat || 'once';
}

export const daysOf = (choice: RepeatChoice, chosen: number[]) =>
  choice === 'working' ? WORKING_DAYS : REPEATS[choice].repeat === 'weekly' ? [...chosen].sort((a, b) => a - b) : [];

// ---- The week on the screen ----

/** The Monday of a date's week, at midnight. */
export function weekStart(date: Date): Date {
  return new Date(date.getFullYear(), date.getMonth(), date.getDate() - isoDay(date) + 1);
}

export const addDays = (date: Date, days: number) => new Date(date.getFullYear(), date.getMonth(), date.getDate() + days);

/** "28 Aralık 2026 – 3 Ocak 2027", without what both ends share. */
export function weekTitle(monday: Date): string {
  const sunday = addDays(monday, 6);
  const sameYear = monday.getFullYear() === sunday.getFullYear();
  const sameMonth = sameYear && monday.getMonth() === sunday.getMonth();
  const from = monday.toLocaleDateString('tr-TR', { day: 'numeric', month: sameMonth ? undefined : 'long', year: sameYear ? undefined : 'numeric' });
  return `${from} – ${sunday.toLocaleDateString('tr-TR', { day: 'numeric', month: 'long', year: 'numeric' })}`;
}

export const hourAndMinute = (date: Date) => date.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });

/** Where one is drawn in the column of a day; `top` and `height` in hours. */
export interface Block {
  occurrence: Occurrence;
  top: number;
  height: number;
  /** Which of `lanes` columns next to each other it is in. */
  lane: number;
  lanes: number;
}

/** The part of a day that is no shorter than this can still be read and pressed. */
const MIN_HOURS = 0.5;

/** Puts what is on during a day side by side where it overlaps. */
export function layOutDay(all: Occurrence[], day: Date): Block[] {
  const from = day.getTime();
  const to = addDays(day, 1).getTime();
  const hours = (ms: number) => (ms - from) / (60 * MINUTE);
  const blocks: Block[] = all
    .filter((o) => o.startsAt.getTime() < to && o.endsAt.getTime() > from)
    .map((occurrence) => {
      const end = hours(Math.min(occurrence.endsAt.getTime(), to));
      const top = Math.min(hours(Math.max(occurrence.startsAt.getTime(), from)), 24 - MIN_HOURS);
      return { occurrence, top, height: Math.max(end - top, MIN_HOURS), lane: 0, lanes: 1 };
    })
    .sort((a, b) => a.top - b.top || b.height - a.height);
  let group: Block[] = [];
  let ends: number[] = []; // of the last block in each lane
  const close = () => {
    for (const block of group) block.lanes = ends.length;
    group = [];
    ends = [];
  };
  for (const block of blocks) {
    if (ends.every((end) => end <= block.top)) close();
    const free = ends.findIndex((end) => end <= block.top);
    block.lane = free < 0 ? ends.length : free;
    ends[block.lane] = block.top + block.height;
    group.push(block);
  }
  close();
  return blocks;
}
