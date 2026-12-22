'use client';

import { useEffect, useState } from 'react';

export interface VisibleArea {
  top: number;
  height: number;
  /** The on-screen keyboard covers part of the page. */
  keyboard: boolean;
}

/** An on-screen keyboard is taller than this; a browser's address bar is not (CSS pixels). */
const KEYBOARD_MIN_HEIGHT = 120;

function readVisibleArea(): VisibleArea | null {
  const viewport = typeof window === 'undefined' ? null : window.visualViewport;
  // A page the user zoomed in is not covered by anything.
  if (!viewport || viewport.scale > 1.01) return null;
  return {
    top: viewport.offsetTop,
    height: viewport.height,
    keyboard: window.innerHeight - viewport.height > KEYBOARD_MIN_HEIGHT,
  };
}

/**
 * The part of the page the on-screen keyboard leaves visible. Phones slide the keyboard
 * over the page without resizing it, so a full-screen element has to shrink by itself.
 */
export function useVisibleArea(enabled: boolean): VisibleArea | null {
  const [area, setArea] = useState<VisibleArea | null>(null);

  useEffect(() => {
    const viewport = window.visualViewport;
    if (!enabled || !viewport) {
      setArea(null);
      return;
    }
    const update = () => setArea(readVisibleArea());
    update();
    viewport.addEventListener('resize', update);
    viewport.addEventListener('scroll', update);
    return () => {
      viewport.removeEventListener('resize', update);
      viewport.removeEventListener('scroll', update);
    };
  }, [enabled]);

  return area;
}
