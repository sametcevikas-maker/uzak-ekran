import { TextDecoder } from 'util';
import { controlPlaneUrl } from '@/lib/controlPlane';
import { meetingsToAnnounce } from '@/hooks/useMeetingList';
import {
  formatMeetingTime,
  gridColumns,
  groupMeetings,
  initials,
  invitation,
  mergeMessages,
  nextHalfHour,
  parseChatPacket,
  parseMeetingCode,
  splitLinks,
  toTimeField,
  visiblePeople,
  type ChatMessage,
  type Meeting,
} from '@/lib/meetings';

global.TextDecoder ??= TextDecoder as typeof global.TextDecoder; // jsdom has none

const NOW = Date.parse('2026-12-26T12:00:00Z');
const at = (minutes: number) => new Date(NOW + minutes * 60_000).toISOString();
const meeting = (id: string, more: Partial<Meeting> = {}): Meeting => ({
  id,
  title: id,
  hostName: 'Ali',
  isHost: false,
  createdAt: at(-120),
  startsAt: null,
  plan: null,
  endedAt: null,
  people: 0,
  recording: false,
  recordings: 0, guestLink: false, waiting: 0,
  chatId: null,
  ...more,
});
const ids = (list: Meeting[]) => list.map((m) => m.id);

test('a code is found in whatever people paste', () => {
  for (const text of ['kfm-qzra-xpt', ' KFM-QZRA-XPT ', 'kfmqzraxpt', 'kfm qzra xpt', 'https://pc.example:8443/?toplanti=kfm-qzra-xpt', 'http://a/?x=1&toplanti=kfm-qzra-xpt#y'])
    expect(parseMeetingCode(text)).toBe('kfm-qzra-xpt');
  for (const text of ['', 'kfm-qzra', 'kfm-qzra-xpt1', 'https://pc.example/', '../../etc/passwd']) expect(parseMeetingCode(text)).toBeNull();
});

test('meetings are grouped by what one can do with them', () => {
  const groups = groupMeetings(
    [
      meeting('left', { people: 0 }),
      meeting('ended', { endedAt: at(-1), people: 2 }), // the server's count may lag behind
      meeting('live', { people: 1 }),
      meeting('tomorrow', { startsAt: at(24 * 60) }),
      meeting('late', { startsAt: at(-10) }),
      meeting('missed', { startsAt: at(-90) }),
      meeting('soon', { startsAt: at(5) }),
    ],
    NOW,
  );
  expect(ids(groups.live)).toEqual(['live']);
  expect(ids(groups.coming)).toEqual(['late', 'soon', 'tomorrow']);
  expect(ids(groups.past)).toEqual(['left', 'ended', 'missed']);
});

test('a meeting is announced when somebody enters it, and shortly before its time', () => {
  const before = [meeting('a'), meeting('b', { people: 1 }), meeting('c', { startsAt: at(4) }), meeting('d', { startsAt: at(20) })];
  const now = [meeting('a', { people: 1 }), meeting('b', { people: 3 }), before[2], before[3], meeting('new', { people: 1 })];
  const { started, soon } = meetingsToAnnounce(before, now, NOW, new Set());
  expect(ids(started)).toEqual(['a', 'new']);
  expect(ids(soon)).toEqual(['c']);
  expect(meetingsToAnnounce(now, now, NOW, new Set([`c ${at(4)}`])).soon).toEqual([]);
});

test('the invitation names the meeting, its time and the address where cameras work', () => {
  const lines = invitation(meeting('kfm-qzra-xpt', { title: 'Haftalık', startsAt: at(0) }), 'https://pc.example/').split('\n');
  expect(lines[0]).toBe('Haftalık');
  expect(lines[2]).toBe('https://pc.example/?toplanti=kfm-qzra-xpt');
  expect(invitation(meeting('kfm-qzra-xpt'), '')).toBe('kfm-qzra-xpt\nhttp://localhost/?toplanti=kfm-qzra-xpt');
});

test('chat messages arrive once and in order, however they arrive', () => {
  const message = (id: number): ChatMessage => ({ id, userId: 'u', name: 'Ali', text: `${id}`, sentAt: at(id) });
  expect(mergeMessages([message(1), message(3)], [message(3), message(2)]).map((m) => m.id)).toEqual([1, 2, 3]);

  const encode = (value: unknown) => new Uint8Array(Buffer.from(JSON.stringify(value)));
  expect(parseChatPacket(encode({ id: 4, user_id: 'u', name: 'Ali', text: 'ş', sent_at: at(0) }))).toEqual({ id: 4, userId: 'u', name: 'Ali', text: 'ş', sentAt: at(0) });
  expect(parseChatPacket(encode({ text: 'x' }))).toBeNull();
  expect(parseChatPacket(encode(null))).toBeNull();
  expect(parseChatPacket(new Uint8Array([255, 0]))).toBeNull();
});

test('only web addresses become links, without the punctuation after them', () => {
  expect(splitLinks('Bak: https://a.example/b?c=1, sonra javascript:alert(1)')).toEqual([
    { text: 'Bak: ', link: false },
    { text: 'https://a.example/b?c=1', link: true },
    { text: ', sonra javascript:alert(1)', link: false },
  ]);
});

test('tiles fill the space', () => {
  expect(gridColumns(1, 1280, 600)).toBe(1);
  expect(gridColumns(2, 1280, 600)).toBe(2);
  expect(gridColumns(4, 1280, 600)).toBe(2);
  expect(gridColumns(9, 1280, 720)).toBe(3);
  expect(gridColumns(3, 390, 600)).toBe(1); // a phone held upright
});

test('with more people than tiles, you and the last to speak are seen, in the order they came', () => {
  const person = (id: string, spoke?: number, isLocal = false) => ({ id, isLocal, lastSpokeAt: spoke === undefined ? undefined : new Date(spoke) });
  const people = [person('me', undefined, true), person('a', 1), person('b'), person('c', 3), person('d', 2)];
  expect(visiblePeople(people, 3).map((p) => p.id)).toEqual(['me', 'c', 'd']);
  expect(visiblePeople(people, 5)).toBe(people);
});

test('initials follow Turkish letters', () => {
  expect(initials('ismail şen kaya')).toBe('İK');
  expect(initials('Ayşe Yılmaz (misafir)')).toBe('AY');
  expect(initials('  ')).toBe('?');
});

test('a page over http uses the address that was built in', () => {
  process.env.NEXT_PUBLIC_SOCKET_URL = 'http://server:8080/';
  expect(controlPlaneUrl()).toBe('http://server:8080');
  delete process.env.NEXT_PUBLIC_SOCKET_URL;
});

it('offers the next full or half hour, also over midnight and new year', () => {
  expect(toTimeField(nextHalfHour(new Date(2026, 11, 26, 16, 44, 9)))).toBe('2026-12-26T17:00');
  expect(toTimeField(nextHalfHour(new Date(2026, 11, 26, 16, 0)))).toBe('2026-12-26T16:30');
  expect(toTimeField(nextHalfHour(new Date(2026, 11, 31, 23, 30)))).toBe('2027-01-01T00:00');
});

it('writes the year of a meeting only when it is not this year', () => {
  const year = new Date().getFullYear();
  expect(formatMeetingTime(new Date(year, 5, 1, 9, 0).toISOString())).not.toContain(String(year));
  expect(formatMeetingTime(new Date(year + 1, 5, 1, 9, 0).toISOString())).toContain(String(year + 1));
});
