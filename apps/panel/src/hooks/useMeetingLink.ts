'use client';

import { useEffect } from 'react';
import { MEETING_PARAM, parseMeetingCode } from '@/lib/meetings';
import { useAppStore } from '@/store';

/**
 * Keeps the page's address and the open meeting the same: a link opens its
 * meeting (after signing in), and a reload comes back to it.
 */
export function useMeetingLink() {
  useEffect(() => {
    const id = parseMeetingCode(new URLSearchParams(window.location.search).get(MEETING_PARAM) ?? '');
    if (id) useAppStore.getState().setMeetingId(id);

    return useAppStore.subscribe((state, before) => {
      if (state.meetingId === before.meetingId) return;
      const url = new URL(window.location.href);
      if (state.meetingId) url.searchParams.set(MEETING_PARAM, state.meetingId);
      else url.searchParams.delete(MEETING_PARAM);
      window.history.replaceState(window.history.state, '', url);
    });
  }, []);
}
