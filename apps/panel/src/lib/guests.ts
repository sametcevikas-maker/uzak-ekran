// Guests (docs/adr/018-misafir-linki.md): people without an account who come
// into a meeting with a link. The secret stands behind the # of the address:
// a browser sends that part to no server, so it is in nobody's logs.

import { ask, enterAsGuest, formatMeetingTime, MeetingError, type Meeting } from '@/lib/meetings';

/** The page a guest link opens: <panel>/misafir#<secret> */
const GUEST_PAGE = '/misafir';

// ---- the host's side ----

export interface WaitingGuest {
  id: string;
  /** With "(misafir)" behind it, which the server adds. */
  name: string;
}

export interface Guests {
  /** The secret of the link; '' while there is none. */
  link: string;
  /** The host lets in each guest. */
  waits: boolean;
  waiting: WaitingGuest[];
}

const at = (id: string) => `/${encodeURIComponent(id)}/guests`;

export const guestLink = (secret: string, secureUrl: string) => `${(secureUrl || window.location.origin).replace(/\/+$/, '')}${GUEST_PAGE}#${secret}`;

/** What to paste into a mail or a message to somebody without an account. */
export const guestInvitation = (title: string, link: string, meeting?: Meeting, repeats = '') =>
  [title, meeting?.startsAt && [formatMeetingTime(meeting.startsAt), repeats].filter(Boolean).join(' · '), link, 'Üye olmanız ya da program kurmanız gerekmez; link tarayıcıda açılır.']
    .filter(Boolean)
    .join('\n');

export const guestsPath = { of: at, one: (id: string, guest: string) => `${at(id)}/${encodeURIComponent(guest)}` };

// ---- the guest's side ----

/** What the link leads to. */
export interface Door {
  title: string;
  hostName: string;
  startsAt: string | null;
  ended: boolean;
  /** Somebody is in. */
  started: boolean;
  recording: boolean;
  secureUrl: string;
}

export async function lookAtDoor(link: string): Promise<Door> {
  const d = await ask<{ title: string; host_name: string; starts_at: string | null; ended: boolean; started: boolean; recording: boolean; secure_url: string }>('POST', '/guests/look', { link }, null);
  return { title: d.title, hostName: d.host_name, startsAt: d.starts_at, ended: d.ended, started: d.started, recording: d.recording, secureUrl: d.secure_url };
}

/** What this browser was given at the door. A reload comes back in with it. */
export interface Pass {
  pass: string;
  /** This guest's user id. */
  id: string;
  /** '' until they are let in. */
  meeting: string;
  link: string;
  name: string;
}

const PASS_KEY = 'uzek-guest-pass';

function savedPass(link: string, name: string): Pass | null {
  try {
    const saved = JSON.parse(sessionStorage.getItem(PASS_KEY) ?? 'null') as Pass | null;
    // Whoever comes under another name has to be let in under that one.
    return saved?.link === link && saved.name === name ? saved : null;
  } catch {
    return null;
  }
}

function keepPass(pass: Pass): Pass {
  sessionStorage.setItem(PASS_KEY, JSON.stringify(pass));
  return pass;
}

async function knock(link: string, name: string): Promise<Pass> {
  const got = await ask<{ pass: string; id: string }>('POST', '/guests/knock', { link, name }, null);
  return keepPass({ pass: got.pass, id: got.id, meeting: '', link, name });
}

const POLL_MS = 2500;

/** Waits a while, less when the page is looked at again: browsers hardly run one that is hidden. */
const pause = (signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const done = () => {
      clearTimeout(timer);
      document.removeEventListener('visibilitychange', done);
      signal.removeEventListener('abort', done);
      resolve();
    };
    const timer = setTimeout(done, POLL_MS);
    document.addEventListener('visibilitychange', done);
    signal.addEventListener('abort', done);
  });

/**
 * Knocks, and resolves once this person is let in. From then on the meeting's
 * API is asked as this guest. `onWaiting` hears whether somebody is in already.
 */
export async function waitAtDoor(link: string, name: string, signal: AbortSignal, onWaiting: (started: boolean) => void): Promise<Pass> {
  let mine = savedPass(link, name);
  const goAway = () => {
    sessionStorage.removeItem(PASS_KEY);
    if (mine) void ask('DELETE', '/guests/me', undefined, mine.pass, true).catch(() => undefined); // the server notices by itself, later
  };
  window.addEventListener('pagehide', goAway);
  try {
    for (;;) {
      if (signal.aborted) {
        goAway();
        throw new MeetingError('', 'cancelled', 0);
      }
      mine ??= await knock(link, name);
      try {
        const state = await ask<{ waiting: boolean; started: boolean; meeting_id?: string }>('GET', '/guests/me', undefined, mine.pass);
        if (!state.waiting) {
          enterAsGuest(mine.pass);
          return keepPass({ ...mine, meeting: state.meeting_id ?? mine.meeting });
        }
        onWaiting(state.started);
      } catch (error) {
        const { code, status } = error instanceof MeetingError ? error : { code: '', status: 0 };
        // The server forgot this person, as when it was restarted or they were away too long: ask again.
        if (code === 'no_guest') mine = null;
        else if (code !== 'unreachable' && status < 500) {
          sessionStorage.removeItem(PASS_KEY);
          throw error;
        }
      }
      await pause(signal);
    }
  } finally {
    window.removeEventListener('pagehide', goAway);
  }
}
