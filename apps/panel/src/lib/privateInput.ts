// Input for the private mode. The normal mode talks to the agent in scan codes and virtual
// keys; Guacamole wants X11 keysyms. The on-screen keyboard (lib/softKeyboard) is shared,
// so its messages are translated here.

/** A key going down or up, as Guacamole.Client.sendKeyEvent takes it. */
export interface KeysymEvent {
  down: boolean;
  keysym: number;
}

export const Keysym = {
  ControlLeft: 0xffe3,
  AltLeft: 0xffe9,
  MetaLeft: 0xffeb,
  Delete: 0xffff,
} as const;

/** Ctrl+V. The browser's own paste is needed for the local clipboard. */
export function isPasteKey(keysym: number, modifiers: { ctrl: boolean; alt: boolean; meta: boolean }): boolean {
  return (keysym === 0x76 || keysym === 0x56) && modifiers.ctrl && !modifiers.alt && !modifiers.meta;
}

/** Keysyms by virtual key, for the keys that type nothing. */
const VIRTUAL_KEYS: Record<number, number> = {
  0x08: 0xff08, // Backspace
  0x09: 0xff09, // Tab
  0x0d: 0xff0d, // Enter
  0x10: 0xffe1, // Shift
  0x11: Keysym.ControlLeft,
  0x12: Keysym.AltLeft,
  0x1b: 0xff1b, // Escape
  0x20: 0x0020, // Space
  0x21: 0xff55, // Page Up
  0x22: 0xff56, // Page Down
  0x23: 0xff57, // End
  0x24: 0xff50, // Home
  0x25: 0xff51, // Left
  0x26: 0xff52, // Up
  0x27: 0xff53, // Right
  0x28: 0xff54, // Down
  0x2e: Keysym.Delete,
  0x5b: Keysym.MetaLeft,
};

function virtualKeyToKeysym(vk: number): number | null {
  if (vk >= 0x70 && vk <= 0x7b) return 0xffbe + (vk - 0x70); // F1-F12
  if (vk >= 0x30 && vk <= 0x39) return vk; // digits
  if (vk >= 0x41 && vk <= 0x5a) return vk + 0x20; // letters, unshifted
  return VIRTUAL_KEYS[vk] ?? null;
}

/** The keysym that types a character. */
export function charToKeysym(char: string): number {
  const code = char.codePointAt(0) ?? 0;
  if (char === '\n') return 0xff0d;
  if (char === '\t') return 0xff09;
  return code <= 0xff ? code : 0x01000000 | code;
}

/** Key events for one message of lib/softKeyboard. */
export function keysymEvents(message: ArrayBuffer): KeysymEvent[] {
  const view = new DataView(message);
  switch (view.getUint8(0)) {
    case 0x05:
    case 0x06: {
      const keysym = virtualKeyToKeysym(view.getUint16(1, true));
      return keysym === null ? [] : [{ down: view.getUint8(0) === 0x05, keysym }];
    }
    case 0x07:
      return Array.from(new TextDecoder().decode(new Uint8Array(message, 1))).flatMap((char) => {
        const keysym = charToKeysym(char);
        return [
          { down: true, keysym },
          { down: false, keysym },
        ];
      });
    default:
      return [];
  }
}

/** All of the keys down, then up in reverse: one shortcut. */
export function shortcut(...keysyms: number[]): KeysymEvent[] {
  return [
    ...keysyms.map((keysym) => ({ down: true, keysym })),
    ...[...keysyms].reverse().map((keysym) => ({ down: false, keysym })),
  ];
}

/** Collects wheel movement until it makes whole notches (100 pixels each); down is positive. */
export function wheelNotches(rest: number, delta: number): { notches: number; rest: number } {
  const total = rest + delta;
  const notches = Math.trunc(total / 100) + 0;
  return { notches, rest: total - notches * 100 };
}
