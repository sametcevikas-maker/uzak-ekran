'use client';

import { useCallback, useSyncExternalStore } from 'react';

/** A phone or tablet: the finger is the main pointer. */
export const TOUCH_QUERY = '(pointer: coarse)';
/** Too narrow, or on a phone held sideways too low, for the desktop layout. Same as `compact:` in Tailwind. */
export const COMPACT_QUERY = '(max-width: 767px), (pointer: coarse) and (max-height: 500px)';

/** Whether a CSS media query matches now. False while rendering on the server. */
export function useMediaQuery(query: string): boolean {
  const subscribe = useCallback(
    (onChange: () => void) => {
      const list = window.matchMedia?.(query);
      list?.addEventListener?.('change', onChange);
      return () => list?.removeEventListener?.('change', onChange);
    },
    [query],
  );
  return useSyncExternalStore(
    subscribe,
    () => window.matchMedia?.(query)?.matches ?? false,
    () => false,
  );
}
