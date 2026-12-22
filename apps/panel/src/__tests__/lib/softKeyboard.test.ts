import '../signaling/textEncoding';
import { EXTRA_KEYS, editMessages, fieldEdit, pressMessages, pressModifier } from '@/lib/softKeyboard';

/** The messages as the agent reads them. */
const read = (messages: ArrayBuffer[]) =>
  messages.map((m) => {
    const v = new DataView(m);
    if (v.getUint8(0) === 0x07) return new TextDecoder().decode(new Uint8Array(m, 1));
    return `${v.getUint8(0) === 0x05 ? '+' : '-'}${v.getUint16(1, true).toString(16)}/${v.getUint16(3, true).toString(16)}${v.getUint8(5) ? 'e' : ''}`;
  });

describe('fieldEdit', () => {
  it('finds what was typed, removed or replaced by the keyboard', () => {
    expect(fieldEdit('\n\nmer', '\n\nmerh')).toEqual({ backspaces: 0, text: 'h' });
    expect(fieldEdit('\n\n', '\n')).toEqual({ backspaces: 1, text: '' });
    // A suggestion replaces the word being written.
    expect(fieldEdit('\nmerhab', '\nMerhaba ')).toEqual({ backspaces: 6, text: 'Merhaba ' });
    // iPhone: two spaces become a full stop.
    expect(fieldEdit('\ntamam ', '\ntamam. ')).toEqual({ backspaces: 1, text: '. ' });
    expect(fieldEdit('\na👍', '\na')).toEqual({ backspaces: 1, text: '' });
    expect(fieldEdit('\na', '\na')).toEqual({ backspaces: 0, text: '' });
  });
});

describe('editMessages', () => {
  it('sends text as text, in the order it was typed', () => {
    expect(read(editMessages({ backspaces: 2, text: 'ığüşöç\nİ' }))).toEqual([
      '+8/e', '-8/e', '+8/e', '-8/e', 'ığüşöç', '+d/1c', '-d/1c', 'İ',
    ]);
  });

  it('sends the first letter after Ctrl as a key, the rest as text', () => {
    expect(read(editMessages({ backspaces: 0, text: 'cd' }, ['ctrl']))).toEqual(['+11/1d', '+43/0', '-43/0', '-11/1d', 'd']);
  });

  it('does not hold Ctrl around a letter that has no key of its own', () => {
    expect(read(editMessages({ backspaces: 0, text: 'ş' }, ['ctrl']))).toEqual(['ş']);
  });
});

describe('extra keys', () => {
  it('releases the modifiers in reverse, after the key', () => {
    const f4 = EXTRA_KEYS.find((k) => k.label === 'F4')!;
    expect(read(pressMessages(f4.key, ['alt', 'shift']))).toEqual(['+12/38', '+10/2a', '+73/3e', '-73/3e', '-10/2a', '-12/38']);
  });

  it('presses the Windows key alone', () => {
    expect(read(pressModifier('win'))).toEqual(['+5b/5be', '-5b/5be']);
  });

  it('gives every key a scan code', () => {
    for (const { key } of EXTRA_KEYS) expect(key.scanCode).toBeGreaterThan(0);
  });
});
