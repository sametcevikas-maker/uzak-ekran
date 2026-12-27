import { DisconnectReason } from 'livekit-client';

export interface Goodbye {
  text: string;
  /** Coming back makes sense. */
  back: boolean;
}

/** What to say when the meeting, or the call, ended for this person without their asking. */
export function goodbye(reason: DisconnectReason | undefined, call: boolean): Goodbye {
  switch (reason) {
    case DisconnectReason.ROOM_DELETED:
    case DisconnectReason.ROOM_CLOSED:
      return { text: call ? 'Arama bitti.' : 'Toplantı bitti.', back: false };
    case DisconnectReason.PARTICIPANT_REMOVED:
      return { text: call ? 'Aramayı başlatan kişi sizi çıkardı.' : 'Toplantıyı yöneten kişi sizi çıkardı.', back: false };
    case DisconnectReason.DUPLICATE_IDENTITY:
      return { text: `Bu ${call ? 'aramaya' : 'toplantıya'} başka bir sekmeden katıldınız.`, back: true };
    default:
      return { text: `${call ? 'Aramayla' : 'Toplantıyla'} bağlantı koptu.`, back: true };
  }
}
