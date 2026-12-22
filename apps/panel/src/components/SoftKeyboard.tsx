'use client';

import { forwardRef, useEffect, useImperativeHandle, useRef, useState } from 'react';
import {
  EXTRA_KEYS,
  FIELD_FILLER,
  editMessages,
  fieldEdit,
  pressMessages,
  pressModifier,
  type Modifier,
} from '@/lib/softKeyboard';

const MODIFIERS: { id: Modifier; label: string }[] = [
  { id: 'ctrl', label: 'Ctrl' },
  { id: 'alt', label: 'Alt' },
  { id: 'shift', label: 'Shift' },
  { id: 'win', label: 'Win' },
];

/** The field is emptied when it grows past this many characters. */
const FIELD_LIMIT = 400;

export interface SoftKeyboardHandle {
  /** Shows or hides the phone's keyboard. Must be called from a tap. */
  toggle(): void;
}

interface SoftKeyboardProps {
  /** Sends messages on the input channel, in order. */
  send: (messages: ArrayBuffer[]) => void;
  onOpenChange: (open: boolean) => void;
  /** The phone's keyboard covers part of the page now. */
  visible: boolean;
}

/**
 * The phone's own keyboard, typing on the remote computer, with a row of the keys it lacks.
 * An invisible text field takes the typing: phones only show their keyboard for one.
 */
export const SoftKeyboard = forwardRef<SoftKeyboardHandle, SoftKeyboardProps>(function SoftKeyboard(
  { send, onOpenChange, visible },
  ref,
) {
  const fieldRef = useRef<HTMLTextAreaElement>(null);
  const valueRef = useRef(FIELD_FILLER);
  const [open, setOpen] = useState(false);
  const [modifiers, setModifiers] = useState<readonly Modifier[]>([]);

  const resetField = () => {
    const field = fieldRef.current;
    if (!field) return;
    field.value = valueRef.current = FIELD_FILLER;
    field.setSelectionRange(FIELD_FILLER.length, FIELD_FILLER.length);
  };

  useImperativeHandle(ref, () => ({
    toggle() {
      const field = fieldRef.current;
      if (!field) return;
      if (document.activeElement === field) field.blur();
      else field.focus({ preventScroll: true });
    },
  }));

  // Android's Back button hides the keyboard but leaves the field focused, and only a new
  // focus brings the keyboard back: when it goes, the focus goes too.
  const wasVisible = useRef(false);
  useEffect(() => {
    if (wasVisible.current && !visible) fieldRef.current?.blur();
    wasVisible.current = visible;
  }, [visible]);

  const changeOpen = (value: boolean) => {
    setOpen(value);
    setModifiers([]);
    onOpenChange(value);
  };

  const handleInput = (e: React.FormEvent<HTMLTextAreaElement>) => {
    const value = e.currentTarget.value;
    const messages = editMessages(fieldEdit(valueRef.current, value), modifiers);
    valueRef.current = value;
    if (messages.length === 0) return;
    send(messages);
    setModifiers([]);
    // Refill what Backspace used up, but never under a word the keyboard is still composing.
    const composing = (e.nativeEvent as InputEvent).isComposing;
    if (!composing && (value.length > FIELD_LIMIT || value.length < FIELD_FILLER.length / 2)) resetField();
  };

  const toggleModifier = (id: Modifier) => {
    if (!modifiers.includes(id)) {
      setModifiers([...modifiers, id]);
      return;
    }
    setModifiers(modifiers.filter((m) => m !== id));
    // Tapped twice: the key by itself. Win opens the Start menu.
    if (id === 'win' && modifiers.length === 1) send(pressModifier('win'));
  };

  const keyClass = 'h-10 min-w-[2.75rem] shrink-0 rounded-lg px-3 text-sm font-medium touch-manipulation select-none';

  return (
    <>
      <textarea
        ref={fieldRef}
        aria-label="Uzak bilgisayara yaz"
        defaultValue={FIELD_FILLER}
        tabIndex={-1}
        autoCapitalize="none"
        autoComplete="off"
        autoCorrect="off"
        spellCheck={false}
        onFocus={() => {
          resetField();
          changeOpen(true);
        }}
        onBlur={() => changeOpen(false)}
        onInput={handleInput}
        // 16px: iPhones zoom the page in on a field with smaller text.
        className="pointer-events-none absolute left-0 top-0 h-6 w-6 resize-none border-0 p-0 text-[16px] opacity-0"
      />
      {open && (
        <div
          role="toolbar"
          aria-label="Özel tuşlar"
          className="scrollbar-hide flex shrink-0 gap-1.5 overflow-x-auto border-t border-border bg-card px-2 py-1.5"
          // Keeps the focus, and with it the keyboard, on the text field.
          onMouseDown={(e) => e.preventDefault()}
        >
          {MODIFIERS.map(({ id, label }) => (
            <button
              key={id}
              type="button"
              tabIndex={-1}
              aria-pressed={modifiers.includes(id)}
              onClick={() => toggleModifier(id)}
              className={`${keyClass} ${modifiers.includes(id) ? 'bg-primary text-primary-foreground' : 'bg-muted'}`}
            >
              {label}
            </button>
          ))}
          {EXTRA_KEYS.map(({ label, name, key }) => (
            <button
              key={label}
              type="button"
              tabIndex={-1}
              aria-label={name}
              onClick={() => {
                send(pressMessages(key, modifiers));
                setModifiers([]);
              }}
              className={`${keyClass} bg-muted active:bg-accent`}
            >
              {label}
            </button>
          ))}
        </div>
      )}
    </>
  );
});
