'use client';

import { useEffect, useState } from 'react';
import { Phone, PhoneOff, Video } from 'lucide-react';
import { ChatAvatar } from '@/components/chat/parts';
import { acceptCall, refuseCall } from '@/lib/calls';
import { chatName } from '@/lib/chat';
import { devicesAllowed } from '@/lib/meetings';
import { ring } from '@/lib/ringtone';
import { useAppStore } from '@/store';
import { useChatStore } from '@/store/chat';

/** Rings, over everything else, while somebody calls this account. */
export function IncomingCall() {
  const chat = useChatStore((s) => s.overview?.chats.find((c) => c.call?.rings));
  const meeting = chat?.call?.meeting;
  const me = useAppStore((s) => s.auth.user?.id);
  // Whoever is talking already sees it; a ring would go to the others too.
  const quiet = useAppStore((s) => !!s.meetingId);
  const secureUrl = useChatStore((s) => s.overview?.secureUrl ?? '');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setBusy(false);
    if (meeting && !quiet) return ring('incoming');
  }, [meeting, quiet]);

  if (!chat?.call) return null;
  const { byName, video } = chat.call;
  const act = async (action: Promise<unknown>) => {
    setBusy(true);
    await action;
    setBusy(false);
  };
  const button = 'flex flex-1 flex-col items-center gap-1 rounded-xl px-2 py-3 text-sm text-white disabled:opacity-50';

  return (
    <div role="alertdialog" aria-label={`${byName} arıyor`} className="dark fixed inset-x-4 top-4 z-[60] mx-auto max-w-sm rounded-2xl border border-border bg-card p-4 text-foreground shadow-2xl">
      <div className="flex items-center gap-4">
        <ChatAvatar chat={chat} me={me} presence={false} />
        <div className="min-w-0">
          <p className="truncate text-lg font-semibold">{chatName(chat, me)}</p>
          <p className="truncate text-sm text-muted-foreground">
            {chat.group && `${byName}, `}
            {video ? 'görüntülü arıyor' : 'sesli arıyor'}…
          </p>
        </div>
      </div>
      {!devicesAllowed() && (
        <p className="mt-3 text-sm text-yellow-400">
          Bu adres şifreli (https) olmadığı için mikrofon ve kamera açılamaz: siz duyarsınız, sizi duymazlar.{' '}
          {secureUrl && (
            <a href={secureUrl} className="font-medium underline">
              Güvenli adresi aç
            </a>
          )}
        </p>
      )}
      <div className="mt-4 flex gap-2">
        <button type="button" disabled={busy} onClick={() => void act(refuseCall(chat.id))} className={`${button} bg-red-600 hover:bg-red-700`}>
          <PhoneOff className="h-6 w-6" />
          Reddet
        </button>
        <button type="button" disabled={busy} onClick={() => void act(acceptCall(chat.id, false))} className={`${button} bg-green-700 hover:bg-green-800`}>
          <Phone className="h-6 w-6" />
          {devicesAllowed() ? 'Sesli yanıtla' : 'Dinle'}
        </button>
        {devicesAllowed() && (
          <button type="button" disabled={busy} onClick={() => void act(acceptCall(chat.id, true))} className={`${button} bg-green-700 hover:bg-green-800`}>
            <Video className="h-6 w-6" />
            Görüntülü
          </button>
        )}
      </div>
    </div>
  );
}
