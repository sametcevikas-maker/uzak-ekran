import { create } from 'zustand';

interface PushState {
  /** What the server calls this browser; '' while it gets no notifications. */
  device: string;
  /** What was written may stand on the lock screen. */
  text: boolean;
}

/** Notifications on this device while the panel is closed (lib/push.ts). */
export const usePushStore = create<PushState>()(() => ({ device: '', text: false }));
