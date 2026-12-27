import { answerCall, chatName, declineCall, endCall, startCall, type Chat, type Message } from '@/lib/chat';
import { devicesAllowed } from '@/lib/meetings';
import { useAppStore } from '@/store';
import { chatOf, problemOf, useChatStore } from '@/store/chat';

const failed = (title: string, error: unknown) => useAppStore.getState().addNotification({ type: 'warning', title, message: problemOf(error) });

/** The call this browser is in, or about to be. */
const inCallOf = (chat: string) => {
  const { meetingId, meetingCall } = useAppStore.getState();
  return !!meetingId && meetingCall?.chatId === chat;
};

/**
 * Calls everybody in a conversation, or comes into the call that goes on there.
 * Where the browser opens no microphone it asks first (DeafCall), unless the
 * person has said that listening is enough (`listen`).
 */
export async function placeCall(chat: string, video: boolean, listen = false): Promise<void> {
  if (inCallOf(chat)) return useAppStore.getState().setMeetingSmall(false);
  const heard = devicesAllowed();
  useAppStore.getState().setDeafCall(heard || listen ? null : { chatId: chat, video });
  if (!heard && !listen) return;
  try {
    const meeting = await startCall(chat, video);
    useAppStore.getState().openCall(meeting, { chatId: chat, video });
  } catch (error) {
    failed('Arama başlatılamadı', error);
  }
}

export async function acceptCall(chat: string, video: boolean): Promise<void> {
  try {
    const meeting = await answerCall(chat);
    useAppStore.getState().openCall(meeting, { chatId: chat, video });
  } catch (error) {
    failed('Arama yanıtlanamadı', error);
  }
}

export const refuseCall = (chat: string) => declineCall(chat).catch((error: unknown) => failed('Arama reddedilemedi', error));

/** Who calls, and how, under the name of the conversation. */
export const callText = (chat: Chat) => (chat.call ? `${chat.group ? `${chat.call.byName}, ` : ''}${chat.call.video ? 'görüntülü arıyor' : 'sesli arıyor'}…` : '');

/**
 * What leaving means for the others: a call between two is over, and so is one
 * that its caller gave up on. A group goes on without whoever leaves.
 */
export function hangUp(chatId: string, meeting: string): void {
  const chat = chatOf(useChatStore.getState(), chatId);
  if (!chat || (chat.call && chat.call.meeting !== meeting)) return;
  const givenUp = chat.call?.state === 'ringing' && chat.call.by === useAppStore.getState().auth.user?.id;
  // If this does not arrive, the server notices by itself who is still there.
  if (!chat.group || givenUp) void endCall(chatId).catch(() => undefined);
}

/** The line a call has in its conversation, as far as this browser has heard. */
export function callMessage(chatId: string, meeting: string): (state: ReturnType<typeof useChatStore.getState>) => Message | undefined {
  return (state) => {
    const last = chatOf(state, chatId)?.last;
    return last?.call?.meeting === meeting ? last : state.pages[chatId]?.messages.find((m) => m.call?.meeting === meeting);
  };
}

/** What to tell somebody whose call has ended; '' while it has not. */
export function callOverText(message: Message | undefined, chat: Chat | undefined, me?: string): string {
  if (!message?.call) return '';
  const mine = message.userId === me;
  switch (message.call.state) {
    case 'ringing':
    case 'active':
      return '';
    case 'declined':
      return mine && chat && !chat.group ? `${chatName(chat, me)} aramayı reddetti.` : 'Arama reddedildi.';
    case 'missed':
      return 'Yanıt yok.';
    default:
      return 'Arama bitti.';
  }
}
