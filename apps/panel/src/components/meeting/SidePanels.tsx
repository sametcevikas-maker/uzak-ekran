'use client';

import { useEffect, useRef, useState } from 'react';
import { Track, type Participant } from 'livekit-client';
import { Hand, Mic, MicOff, SendHorizontal, UserX, X } from 'lucide-react';
import { ChatLines } from '@/components/meeting/ChatLines';
import { GuestAccess } from '@/components/meeting/GuestAccess';
import { aboutOf, handOf, nameOf, userOf } from '@/components/meeting/Tile';
import type { GuestList } from '@/hooks/useGuests';
import { fetchEmails, initials, muteParticipant, personColor, removeParticipant, type ChatMessage } from '@/lib/meetings';
import { useAppStore } from '@/store';

export function Head({ title, onClose }: { title: string; onClose: () => void }) {
  return (
    <div className="flex shrink-0 items-center justify-between border-b border-border px-4 py-2">
      <h3 className="font-medium">{title}</h3>
      <button type="button" onClick={onClose} className="rounded-lg p-2 hover:bg-accent" aria-label={`${title}: kapat`}>
        <X className="h-4 w-4" />
      </button>
    </div>
  );
}

/** The longest message the server takes. */
const MAX_TEXT = 4000;

export function ChatPanel({ messages, error, me, guest, onSend, onClose }: { messages: ChatMessage[]; error: string; me?: string; guest: boolean; onSend: (text: string) => Promise<boolean>; onClose: () => void }) {
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const list = useRef<HTMLDivElement>(null);
  const field = useRef<HTMLTextAreaElement>(null);
  // Follow new messages, unless the reader has scrolled up to older ones.
  const atEnd = useRef(true);

  useEffect(() => {
    if (atEnd.current && list.current) list.current.scrollTop = list.current.scrollHeight;
  }, [messages]);

  const send = async () => {
    const message = text.trim();
    if (!message || busy) return;
    setBusy(true);
    atEnd.current = true;
    if (await onSend(message)) setText('');
    setBusy(false);
    field.current?.focus();
  };

  return (
    <>
      <Head title="Yazışma" onClose={onClose} />
      <div
        ref={list}
        onScroll={(e) => {
          const { scrollHeight, scrollTop, clientHeight } = e.currentTarget;
          atEnd.current = scrollHeight - scrollTop - clientHeight < 40;
        }}
        className="min-h-0 flex-1 overflow-y-auto p-3"
        role="log"
      >
        {messages.length > 0 ? <ChatLines messages={messages} me={me} /> : (
          <p className="text-sm text-muted-foreground">
            Yazdıklarınızı toplantıya katılan herkes görür. {guest ? 'Siz, içeri alındıktan sonra yazılanları görürsünüz.' : 'Toplantı bitince de Toplantılar sayfasından okunur.'}
          </p>
        )}
      </div>
      {error && (
        <p role="alert" className="px-3 pb-1 text-sm text-red-400">
          {error}
        </p>
      )}
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void send();
        }}
        className="flex shrink-0 items-end gap-2 border-t border-border p-2"
      >
        <textarea
          ref={field}
          value={text}
          onChange={(e) => setText(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
              e.preventDefault();
              void send();
            }
          }}
          rows={Math.min(5, text.split('\n').length)}
          maxLength={MAX_TEXT}
          placeholder="Mesaj yazın"
          aria-label="Mesaj"
          enterKeyHint="send"
          className="min-w-0 flex-1 resize-none rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-primary"
        />
        <button type="submit" disabled={!text.trim() || busy} className="rounded-lg bg-primary p-2.5 text-primary-foreground hover:bg-primary/90 disabled:opacity-50" aria-label="Gönder">
          <SendHorizontal className="h-5 w-5" />
        </button>
      </form>
    </>
  );
}

/**
 * Who is in: raised hands first, in the order they went up. `guest`: seen by
 * somebody without an account. `access`: lets such people in, for the host.
 */
export function PeoplePanel({
  id,
  people,
  canManage,
  guest,
  access,
  onClose,
}: {
  id: string;
  people: Participant[];
  canManage: boolean;
  guest: boolean;
  access?: { list: GuestList; title: string; secureUrl: string };
  onClose: () => void;
}) {
  const addNotification = useAppStore((s) => s.addNotification);
  const [asking, setAsking] = useState<string | null>(null);
  // People type their name themselves; the email tells who an account is.
  const [emails, setEmails] = useState<Record<string, string>>({});
  const accounts = people.filter((p) => !aboutOf(p).link).map(userOf).sort().join(' ');
  useEffect(() => {
    if (guest) return;
    let gone = false;
    fetchEmails(id).then(
      (found) => {
        if (!gone) setEmails(found);
      },
      () => undefined, // the names are there
    );
    return () => {
      gone = true;
    };
  }, [id, guest, accounts]);
  const sorted = [...people].sort((a, b) => {
    const [x, y] = [handOf(a), handOf(b)];
    return x && y ? x.localeCompare(y) : x ? -1 : y ? 1 : 0;
  });

  const act = (action: Promise<unknown>) =>
    action.catch((error: unknown) => addNotification({ type: 'warning', title: 'Yapılamadı', message: error instanceof Error ? error.message : 'Bilinmeyen hata.' }));

  return (
    <>
      <Head title={`Katılanlar (${people.length})`} onClose={onClose} />
      <div className="min-h-0 flex-1 overflow-y-auto">
        {access && access.list.guests && access.list.guests.waiting.length > 0 && (
          <section className="border-b border-border p-2" aria-label="Kapıda bekleyenler">
            <h4 className="px-2 py-1 text-sm font-medium">Kapıda bekleyenler</h4>
            <ul>
              {access.list.guests.waiting.map((w) => (
                <li key={w.id} className="flex flex-wrap items-center gap-2 px-2 py-1.5">
                  <span className="min-w-0 flex-1 basis-32 break-words">{w.name}</span>
                  <button type="button" onClick={() => void access.list.answer(w.id, true)} disabled={access.list.busy} className="rounded-lg bg-primary px-3 py-1.5 text-sm text-primary-foreground hover:bg-primary/90" aria-label={`${w.name}: içeri al`}>
                    İçeri al
                  </button>
                  <button type="button" onClick={() => void access.list.answer(w.id, false)} disabled={access.list.busy} className="rounded-lg border border-border px-3 py-1.5 text-sm hover:bg-accent" aria-label={`${w.name}: geri çevir`}>
                    Geri çevir
                  </button>
                </li>
              ))}
            </ul>
          </section>
        )}
        <ul className="p-2">
          {sorted.map((p) => {
            const about = aboutOf(p);
            const name = nameOf(p);
            const microphone = p.getTrackPublication(Track.Source.Microphone);
            const speaks = p.isMicrophoneEnabled && microphone;
            const manageable = canManage && !p.isLocal;
            return (
              <li key={p.identity} className="rounded-lg px-2 py-1.5">
                <div className="flex items-center gap-3">
                  <span className="flex h-9 w-9 shrink-0 items-center justify-center rounded-full text-sm font-medium text-white" style={{ backgroundColor: personColor(userOf(p)) }} aria-hidden="true">
                    {initials(name)}
                  </span>
                  <div className="min-w-0 flex-1">
                    <p className="truncate">
                      {name}
                      {p.isLocal && ' (siz)'}
                    </p>
                    <p className="truncate text-xs text-muted-foreground">{[about.host && 'Yönetici', about.link ? 'Linkle katıldı' : about.guest && 'Misafir', emails[userOf(p)]].filter(Boolean).join(' · ')}</p>
                  </div>
                  {handOf(p) && <Hand className="h-4 w-4 shrink-0 text-yellow-400" aria-label="Elini kaldırdı" />}
                  {manageable && speaks ? (
                    <button type="button" onClick={() => void act(muteParticipant(id, p.identity, microphone.trackSid))} className="rounded-lg p-2 hover:bg-accent" title="Mikrofonunu kapat" aria-label={`${name}: mikrofonunu kapat`}>
                      <Mic className="h-4 w-4" />
                    </button>
                  ) : speaks ? (
                    <Mic className="h-4 w-4 shrink-0" aria-label="Mikrofonu açık" />
                  ) : (
                    <MicOff className={`h-4 w-4 shrink-0 text-muted-foreground ${manageable ? 'mx-2' : ''}`} aria-label="Mikrofonu kapalı" />
                  )}
                  {manageable && !about.host && (
                    <button type="button" onClick={() => setAsking(asking === p.identity ? null : p.identity)} className="rounded-lg p-2 hover:bg-accent" title="Toplantıdan çıkar" aria-label={`${name}: toplantıdan çıkar`}>
                      <UserX className="h-4 w-4" />
                    </button>
                  )}
                </div>
                {asking === p.identity && (
                  <div className="mt-2 flex flex-wrap items-center gap-2 text-sm">
                    <span className="basis-full text-muted-foreground">{about.link ? 'Yeniden girmek isterse size sorulur.' : 'Toplantı bitene kadar yeniden giremez.'}</span>
                    <button
                      type="button"
                      onClick={() => {
                        setAsking(null);
                        void act(removeParticipant(id, p.identity));
                      }}
                      className="rounded-lg bg-red-600 px-3 py-1.5 text-white hover:bg-red-700"
                    >
                      Evet, çıkar
                    </button>
                    <button type="button" onClick={() => setAsking(null)} className="rounded-lg border border-border px-3 py-1.5 hover:bg-accent">
                      Vazgeç
                    </button>
                  </div>
                )}
              </li>
            );
          })}
        </ul>
        {access && (
          <section className="border-t border-border p-4" aria-label="Misafir linki">
            <h4 className="mb-2 text-sm font-medium">Misafir linki</h4>
            <GuestAccess {...access} />
          </section>
        )}
      </div>
    </>
  );
}
