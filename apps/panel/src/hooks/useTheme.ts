'use client';

import { useEffect } from 'react';
import type { Settings } from '@/types';
import { useMediaQuery } from './useMediaQuery';

const SYSTEM_LIGHT = '(prefers-color-scheme: light)';

/** Whether the chosen theme is dark now. */
export function useDark(theme: Settings['theme']): boolean {
  const systemLight = useMediaQuery(SYSTEM_LIGHT);
  return theme === 'dark' || (theme === 'system' && !systemLight);
}

/** Puts the chosen theme on <html>. The server already renders it dark. */
export function useTheme(theme: Settings['theme']) {
  const dark = useDark(theme);

  useEffect(() => {
    document.documentElement.classList.toggle('dark', dark);
  }, [dark]);
}
