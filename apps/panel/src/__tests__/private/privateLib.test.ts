import '../signaling/textEncoding';
import { desktopSize, endReason, targetProblem, tunnelUrl, WRONG_LOGIN, type PrivateTarget } from '@/lib/privateDesktop';
import { charToKeysym, isPasteKey, keysymEvents, shortcut, wheelNotches } from '@/lib/privateInput';
import { EXTRA_KEYS, editMessages, pressMessages } from '@/lib/softKeyboard';

const target = (over: Partial<PrivateTarget> = {}): PrivateTarget => ({
  enabled: true,
  state: 'on',
  manual: '',
  addresses: ['100.64.0.10:3389'],
  reachable: '100.64.0.10:3389',
  ...over,
});

describe('what keeps the private mode from working', () => {
  it('is nothing when the computer answered, whatever its agent said', () => {
    expect(targetProblem(target())).toBeNull();
    expect(targetProblem(target({ state: 'off' }))).toBeNull();
  });

  it('is told apart', () => {
    expect(targetProblem(target({ enabled: false }))).toMatch(/guacd/);
    expect(targetProblem(target({ state: 'unsupported', reachable: '' }))).toMatch(/Windows Home/);
    expect(targetProblem(target({ state: 'off', reachable: '' }))).toMatch(/Uzak Masaüstü kapalı/);
    expect(targetProblem(target({ state: '', addresses: [], reachable: '' }))).toMatch(/adresi bilinmiyor/);
    expect(targetProblem(target({ reachable: '' }))).toMatch(/ulaşılamıyor/);
  });

  it('is the address when it was typed by hand, not what the agent said', () => {
    expect(targetProblem(target({ state: 'unsupported', manual: '10.0.0.5', reachable: '' }))).toMatch(/ulaşılamıyor/);
  });
});

describe('endReason', () => {
  it('tells a refused sign-in from a lost connection', () => {
    expect(endReason(WRONG_LOGIN, false)).toMatch(/PIN değil.*Windows Hello/);
    expect(endReason(0x0208, false)).toMatch(/PIN değil.*Windows Hello/);
    expect(endReason(0x0208, true)).toBe('Bilgisayarla bağlantı koptu.');
  });

  it('shows a code it does not know', () => {
    expect(endReason(0x0200, true)).toContain('512');
  });
});

describe('desktopSize', () => {
  it('fits the window, with an even width', () => {
    expect(desktopSize({ width: 1281, height: 700 }, false)).toEqual({ width: 1280, height: 700, dpi: 96 });
  });

  it('limits a very large window and keeps its shape', () => {
    const size = desktopSize({ width: 3840, height: 2160 }, false);
    expect(size.width * size.height).toBeLessThanOrEqual(2560 * 1440);
    expect(size.width / size.height).toBeCloseTo(16 / 9, 1);
  });

  it('gives a phone a desktop that windows fit in', () => {
    expect(desktopSize({ width: 390, height: 700 }, true)).toMatchObject({ width: 1280, height: 720 });
  });
});

it('puts the tunnel on the signaling server', () => {
  expect(tunnelUrl('http://server:8080/')).toBe('ws://server:8080/api/v1/desktop/tunnel');
  expect(tunnelUrl('https://server')).toBe('wss://server/api/v1/desktop/tunnel');
});

describe('keys', () => {
  it('types characters by keysym', () => {
    expect(charToKeysym('a')).toBe(0x61);
    expect(charToKeysym('ç')).toBe(0xe7);
    expect(charToKeysym('ğ')).toBe(0x0100011f);
    expect(charToKeysym('\n')).toBe(0xff0d);
  });

  it('translates what the on-screen keyboard sends', () => {
    const typed = editMessages({ backspaces: 0, text: 'şa' }, []).flatMap(keysymEvents);
    expect(typed.map((e) => [e.down, e.keysym])).toEqual([
      [true, 0x0100015f],
      [false, 0x0100015f],
      [true, 0x61],
      [false, 0x61],
    ]);
    expect(editMessages({ backspaces: 1, text: '' }, []).flatMap(keysymEvents)).toEqual(shortcut(0xff08));
    expect(editMessages({ backspaces: 0, text: 'c' }, ['ctrl']).flatMap(keysymEvents)).toEqual(shortcut(0xffe3, 0x63));
  });

  it('knows every extra key of the on-screen keyboard', () => {
    for (const { key } of EXTRA_KEYS) {
      expect(pressMessages(key, []).flatMap(keysymEvents)).toHaveLength(2);
    }
  });

  it('recognizes Ctrl+V and nothing else', () => {
    const none = { ctrl: false, alt: false, meta: false };
    expect(isPasteKey(0x76, { ...none, ctrl: true })).toBe(true);
    expect(isPasteKey(0x76, none)).toBe(false);
    expect(isPasteKey(0x76, { ...none, ctrl: true, alt: true })).toBe(false); // AltGr+V
    expect(isPasteKey(0x63, { ...none, ctrl: true })).toBe(false);
  });
});

it('collects wheel pixels into whole notches', () => {
  expect(wheelNotches(0, 60)).toEqual({ notches: 0, rest: 60 });
  expect(wheelNotches(60, 60)).toEqual({ notches: 1, rest: 20 });
  expect(wheelNotches(0, -250)).toEqual({ notches: -2, rest: -50 });
});
