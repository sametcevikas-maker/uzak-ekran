'use client';

import { useEffect } from 'react';
import type { Settings } from '@/types';
import { useMediaQuery } from './useMediaQuery';

const SYSTEM_LIGHT = '(prefers-color-scheme: light)';

/** Puts the chosen theme on <html>. The server already renders it dark. */
export function useTheme(theme: Settings['theme']) {
  const systemLight = useMediaQuery(SYSTEM_LIGHT);
  const dark = theme === 'dark' || (theme === 'system' && !systemLight);

  useEffect(() => {
    document.documentElement.classList.toggle('dark', dark);
  }, [dark]);
}
