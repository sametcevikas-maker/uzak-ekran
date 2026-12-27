'use client';

import { useEffect } from 'react';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useDark } from '@/hooks/useTheme';
import { acceptCall, callText, refuseCall } from '@/lib/calls';
import { chatName } from '@/lib/chat';
import { signedInHere, signedOutHere } from '@/lib/computers';
import { onDesktopComputer, onDesktopOrder, tellDesktop } from '@/lib/desktop';
import { devicesAllowed } from '@/lib/meetings';
import { useAppStore } from '@/store';
import { unreadCount, useChatStore } from '@/store/chat';

const ringing = () => useChatStore.getState().overview?.chats.find((c) => c.call?.rings);

/** Keeps the program's window informed, and does what was chosen there. Nothing in a browser. */
export function useDesktop() {
  const signedIn = useAppStore((s) => s.auth.authenticated);
  const me = useAppStore((s) => s.auth.user?.id);
  const dark = useDark(useAppStore((s) => s.settings.theme));
  const unread = useChatStore(unreadCount);
  const meeting = useAppStore((s) => !!s.meetingId);
  const remoteDesktop = useAppStore((s) => !!s.privateComputerId);
  const { connections } = useWebRTC();
  const connected = Array.from(connections.values()).some((c) => c.status === 'connecting' || c.status === 'connected');
  const busy = meeting || remoteDesktop || connected;

  const caller = useChatStore((s) => s.overview?.chats.find((c) => c.call?.rings));
  const call = caller?.call && !meeting ? caller.call : null;
  const id = call?.meeting;
  const name = caller && call ? chatName(caller, me) : '';
  const detail = caller && call ? callText(caller) : '';

  useEffect(() => {
    tellDesktop({ signedIn, unread, busy, dark, call: id ? { id, name, detail, listen: !devicesAllowed() } : null });
  }, [signedIn, unread, busy, dark, id, name, detail]);

  useEffect(
    () =>
      onDesktopOrder((order) => {
        const chat = ringing();
        // It may be over by the time somebody has found the button.
        if (chat?.call?.meeting !== order.call) return;
        void (order.type === 'answer' ? acceptCall(chat.id, order.video && devicesAllowed()) : refuseCall(chat.id));
      }),
    [],
  );

  // Others see beside this computer's name who is signed in here.
  useEffect(() => {
    let here = '';
    const stopListening = onDesktopComputer((computer) => {
      here = computer.id;
      void signedInHere(computer);
    });
    const stopWatching = useAppStore.subscribe((now, before) => {
      if (now.auth.authenticated || !before.auth.token || !here) return;
      void signedOutHere(here, before.auth.token); // the store has forgotten the token
      here = '';
    });
    return () => {
      stopListening();
      stopWatching();
    };
  }, []);
}
