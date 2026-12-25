/**
 * The theme setting reaches <html>, and panels saved before it did anything open dark.
 */
import '@testing-library/jest-dom';
import { renderHook } from '@testing-library/react';
import { useTheme } from '@/hooks/useTheme';
import type { Settings } from '@/types';

const isDark = () => document.documentElement.classList.contains('dark');

function systemIs(light: boolean) {
  window.matchMedia = jest.fn(() => ({
    matches: light,
    addEventListener: jest.fn(),
    removeEventListener: jest.fn(),
  })) as unknown as typeof window.matchMedia;
}

describe('useTheme', () => {
  beforeEach(() => {
    document.documentElement.className = 'dark';
  });

  it.each<[Settings['theme'], boolean, boolean]>([
    ['dark', true, true],
    ['light', false, false],
    ['system', true, false],
    ['system', false, true],
  ])('%s theme with a light system = %s → dark = %s', (theme, light, dark) => {
    systemIs(light);
    renderHook(() => useTheme(theme));
    expect(isDark()).toBe(dark);
  });
});

describe('saved settings', () => {
  const load = async (saved: unknown) => {
    jest.resetModules();
    localStorage.setItem('uzek-panel-storage', JSON.stringify(saved));
    const { useAppStore } = await import('@/store');
    return useAppStore.getState().settings;
  };

  afterEach(() => localStorage.clear());

  it('defaults to dark', async () => {
    jest.resetModules();
    const { useAppStore } = await import('@/store');
    expect(useAppStore.getState().settings.theme).toBe('dark');
  });

  it('moves version 0 settings to dark and keeps the rest', async () => {
    const settings = await load({ version: 0, state: { settings: { theme: 'system', language: 'en' } } });
    expect(settings).toMatchObject({ theme: 'dark', language: 'en' });
  });

  it('keeps a theme chosen since', async () => {
    const settings = await load({ version: 1, state: { settings: { theme: 'light' } } });
    expect(settings.theme).toBe('light');
  });
});
