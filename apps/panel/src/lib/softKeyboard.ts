// Typing on the remote computer with a phone's on-screen keyboard.
//
// Phone keyboards do not report which key was pressed: Android sends keyCode 229 for
// everything, and suggestions, swipe typing and autocorrect replace whole words. So the
// text field itself is watched, and what changed in it is replayed on the remote computer
// as Backspaces and text.

import { agentKey, keyMessage, type AgentKey } from './remoteInput';

const TEXT_INPUT = 0x07;

/**
 * What the empty field holds. Backspace in an empty field changes nothing and would be
 * lost; with something before the cursor it removes one of these. Line breaks, because
 * keyboards treat them as the end of the last word.
 */
export const FIELD_FILLER = '\n'.repeat(32);

export interface FieldEdit {
  /** Characters removed from the end. */
  backspaces: number;
  /** Text added after that. */
  text: string;
}

/** What to type to turn `before` into `after`, with the cursor at the end of both. */
export function fieldEdit(before: string, after: string): FieldEdit {
  // By character, not UTF-16 unit: one Backspace removes a whole emoji.
  const a = Array.from(before);
  const b = Array.from(after);
  let same = 0;
  while (same < a.length && same < b.length && a[same] === b[same]) same++;
  return { backspaces: a.length - same, text: b.slice(same).join('') };
}

/** The TextInput message: UTF-8 text the agent types as Unicode, whatever its layout. */
export function textMessage(text: string): ArrayBuffer {
  const bytes = new TextEncoder().encode(text);
  const data = new Uint8Array(1 + bytes.length);
  data[0] = TEXT_INPUT;
  data.set(bytes, 1);
  return data.buffer;
}

export type Modifier = 'ctrl' | 'alt' | 'shift' | 'win';

const physical = (code: string, keyCode: number): AgentKey => agentKey({ code, keyCode, location: 0, key: '' });

const MODIFIER_KEYS: Record<Modifier, AgentKey> = {
  ctrl: physical('ControlLeft', 0x11),
  alt: physical('AltLeft', 0x12),
  shift: physical('ShiftLeft', 0x10),
  win: physical('MetaLeft', 0x5b),
};

/** Keys a phone keyboard lacks, in the order they are shown. */
export const EXTRA_KEYS = [
  { label: 'Esc', name: 'Esc', key: physical('Escape', 0x1b) },
  { label: 'Tab', name: 'Tab', key: physical('Tab', 0x09) },
  { label: '←', name: 'Sol ok', key: physical('ArrowLeft', 0x25) },
  { label: '↑', name: 'Yukarı ok', key: physical('ArrowUp', 0x26) },
  { label: '↓', name: 'Aşağı ok', key: physical('ArrowDown', 0x28) },
  { label: '→', name: 'Sağ ok', key: physical('ArrowRight', 0x27) },
  { label: 'Del', name: 'Delete', key: physical('Delete', 0x2e) },
  { label: 'Home', name: 'Home', key: physical('Home', 0x24) },
  { label: 'End', name: 'End', key: physical('End', 0x23) },
  { label: 'PgUp', name: 'Page Up', key: physical('PageUp', 0x21) },
  { label: 'PgDn', name: 'Page Down', key: physical('PageDown', 0x22) },
  ...Array.from({ length: 12 }, (_, i) => ({
    label: `F${i + 1}`,
    name: `F${i + 1}`,
    key: physical(`F${i + 1}`, 0x70 + i),
  })),
];

const BACKSPACE = physical('Backspace', 0x08);
const ENTER = physical('Enter', 0x0d);
const TAB = physical('Tab', 0x09);

/** One key press, with the modifiers held around it. */
export function pressMessages(key: AgentKey, modifiers: readonly Modifier[] = []): ArrayBuffer[] {
  const held = modifiers.map((m) => MODIFIER_KEYS[m]);
  return [
    ...held.map((k) => keyMessage(true, k)),
    keyMessage(true, key),
    keyMessage(false, key),
    ...held.reverse().map((k) => keyMessage(false, k)),
  ];
}

/** The Windows key alone opens the Start menu; Alt alone focuses a menu bar. */
export function pressModifier(modifier: Modifier): ArrayBuffer[] {
  return pressMessages(MODIFIER_KEYS[modifier]);
}

/** A letter or digit as a virtual key; the agent finds its place on the remote layout. */
function shortcutKey(char: string): AgentKey | null {
  if (!/^[a-z0-9]$/i.test(char)) return char === ' ' ? physical('Space', 0x20) : null;
  return { virtualKey: char.toUpperCase().charCodeAt(0), scanCode: 0, extended: false };
}

/**
 * The messages for an edit of the field. With modifiers on, the first typed character is a
 * shortcut (Ctrl+C) and goes as a key, not as text.
 */
export function editMessages(edit: FieldEdit, modifiers: readonly Modifier[] = []): ArrayBuffer[] {
  const messages: ArrayBuffer[] = [];
  let active = modifiers;
  for (let i = 0; i < edit.backspaces; i++) {
    messages.push(...pressMessages(BACKSPACE, active));
    active = [];
  }
  let text = '';
  const flush = () => {
    if (text) messages.push(textMessage(text));
    text = '';
  };
  for (const char of Array.from(edit.text)) {
    const key = char === '\n' ? ENTER : char === '\t' ? TAB : active.length > 0 ? shortcutKey(char) : null;
    if (key) {
      flush();
      messages.push(...pressMessages(key, active));
    } else {
      text += char;
    }
    active = [];
  }
  flush();
  return messages;
}
