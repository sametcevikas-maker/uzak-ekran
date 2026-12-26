import { callText, chatName, dayName, eventText, matches, mergeMessages, messagePreview, shortTime, toChat, toMessage, type CallRecord } from '@/lib/chat';
import { callOverText } from '@/lib/calls';
import { chatRow, ME, messageRow } from './rows';

const message = (...args: Parameters<typeof messageRow>) => toMessage(messageRow(...args));

test('the newest form of a message wins, and the order is theirs', () => {
  const merged = mergeMessages([message(1, ME, 'a'), message(3, ME, 'c')], [message(2, ME, 'b'), message(3, ME, 'c2')]);
  expect(merged.map((m) => m.text)).toEqual(['a', 'b', 'c2']);
});

test('a conversation of two is called like the other one', () => {
  expect(chatName(toChat(chatRow()), ME)).toBe('Ayşe');
  expect(chatName(toChat(chatRow({ group: true, title: 'Proje' })), ME)).toBe('Proje');
});

test('people are found with Turkish letters, by any part of what they are called', () => {
  expect(matches('ışık', 'Işık Kaya', 'isik@b.c')).toBe(true);
  expect(matches('kaya ışı', 'Işık Kaya')).toBe(true);
  expect(matches('ISIK', 'Işık Kaya')).toBe(false);
  expect(matches('', 'x')).toBe(true);
});

test('what became of a call depends on who called', () => {
  const call = (state: CallRecord['state'], more: Partial<CallRecord> = {}): CallRecord => ({ meeting: 'm', video: false, state, answered: null, ended: null, ...more });
  expect(callText(call('missed'), true)).toBe('Sesli arama, yanıt yok');
  expect(callText(call('missed'), false)).toBe('Cevapsız sesli arama');
  expect(callText(call('canceled', { video: true }), false)).toBe('Cevapsız görüntülü arama');
  expect(callText(call('canceled'), true)).toBe('Sesli arama, vazgeçildi');
  expect(callText(call('ended', { answered: '2026-12-26T09:00:00Z', ended: '2026-12-26T10:01:05Z' }), true)).toBe('Sesli arama, 1:01:05');
  expect(callText(call('ended', { answered: '2026-12-26T09:00:00Z', ended: '2026-12-26T09:00:07Z' }), true)).toBe('Sesli arama, 0:07');
});

test('the window of a call says how it ended', () => {
  const chat = toChat(chatRow());
  const ended = (state: CallRecord['state'], by = ME) => callOverText(message(1, by, '', { call: { meeting: 'm', video: false, state } }), chat, ME);
  expect(ended('ringing')).toBe('');
  expect(ended('active')).toBe('');
  expect(ended('declined')).toBe('Ayşe aramayı reddetti.');
  expect(ended('missed')).toBe('Yanıt yok.');
  expect(ended('ended')).toBe('Arama bitti.');
  expect(callOverText(undefined, chat, ME)).toBe('');
});

test('one line for every kind of message', () => {
  const file = { id: 'f', name: 'rapor.pdf', size: 1, type: '' };
  expect(messagePreview(message(1, 'u2', 'iki\nsatır'), ME)).toBe('iki satır');
  expect(messagePreview(message(1, 'u2', '', { files: [file] }), ME)).toBe('Dosya: rapor.pdf');
  expect(messagePreview(message(1, 'u2', '', { files: [{ ...file, type: 'image/png' }] }), ME)).toBe('Fotoğraf');
  expect(messagePreview(message(1, 'u2', '', { files: [file, file] }), ME)).toBe('2 dosya');
  expect(messagePreview(message(1, 'u2', '', { deleted_at: '2026-12-26T09:00:00Z' }), ME)).toBe('Mesaj silindi');
  expect(messagePreview(message(1, ME, '', { event: { what: 'left' } }), ME)).toBe('Gruptan ayrıldınız');
  expect(eventText({ what: 'added', names: ['Işık', 'Can'], title: '' }, 'Ayşe', false)).toBe('Ayşe gruba ekledi: Işık, Can');
});

test('days have names while they are near', () => {
  const now = new Date(2026, 11, 26, 12, 0); // a Saturday
  const day = (d: number, h = 9) => new Date(2026, 11, d, h, 5);
  expect(dayName(day(26), now)).toBe('Bugün');
  expect(dayName(day(25, 23), now)).toBe('Dün');
  expect(dayName(day(22), now)).toBe('Salı');
  expect(dayName(day(12), now)).toBe('12 Aralık');
  expect(dayName(new Date(2025, 11, 26), now)).toBe('26 Aralık 2025');
  expect(shortTime(day(26).toISOString(), now)).toBe('09:05');
  expect(shortTime(day(25).toISOString(), now)).toBe('Dün');
});
