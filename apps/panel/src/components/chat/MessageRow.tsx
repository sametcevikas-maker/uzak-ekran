'use client';

import { Pencil, Phone, PhoneMissed, Trash2, Video } from 'lucide-react';
import { FileCard } from '@/components/chat/Files';
import { PersonAvatar } from '@/components/chat/parts';
import { callText, clockTime, eventText, type Message } from '@/lib/chat';
import { splitLinks } from '@/lib/meetings';

/** Two messages by one person within this time stand under one name. */
const SAME_TURN_MS = 3 * 60_000;

export const goesOn = (before: Message | undefined, m: Message) =>
  !!before && !before.event && !before.call && before.userId === m.userId && Date.parse(m.sentAt) - Date.parse(before.sentAt) < SAME_TURN_MS;

/** A line of a conversation. `follows`: it stands under the one before, by the same person. */
export function MessageRow({
  message: m,
  mine,
  named,
  follows,
  chosen,
  onChoose,
  onEdit,
  onRemove,
}: {
  message: Message;
  mine: boolean;
  /** Says who wrote it: in a group. */
  named: boolean;
  follows: boolean;
  /** Its buttons show; a finger cannot hover. */
  chosen: boolean;
  onChoose: () => void;
  onEdit: () => void;
  onRemove: () => void;
}) {
  const time = clockTime(new Date(m.sentAt));

  if (m.event) return <li className="py-2 text-center text-xs text-muted-foreground">{eventText(m.event, m.name, mine)}</li>;

  if (m.call) {
    const missed = !mine && (m.call.state === 'missed' || m.call.state === 'canceled');
    const Icon = missed ? PhoneMissed : m.call.video ? Video : Phone;
    return (
      <li className="flex justify-center py-2">
        <span className={`inline-flex items-center gap-2 rounded-full border border-border px-3 py-1.5 text-sm ${missed ? 'text-red-600 dark:text-red-400' : 'text-muted-foreground'}`}>
          <Icon className="h-4 w-4 shrink-0" />
          {named && !mine && `${m.name}: `}
          {callText(m.call, mine)}
          <time className="text-xs" dateTime={m.sentAt}>
            {time}
          </time>
        </span>
      </li>
    );
  }

  const own = mine && !m.deletedAt;
  return (
    <li className={`group flex gap-2 ${follows ? 'pt-0.5' : 'pt-3'} ${mine ? 'flex-row-reverse' : ''}`}>
      {named && !mine && <span className="w-8 shrink-0">{!follows && <PersonAvatar id={m.userId} name={m.name} size="small" />}</span>}
      <div className={`flex min-w-0 max-w-[80%] flex-col gap-1 ${mine ? 'items-end' : 'items-start'}`}>
        {named && !mine && !follows && <p className="text-xs font-medium text-muted-foreground">{m.name}</p>}
        {m.files.map((f) => (
          <FileCard key={f.id} file={f} />
        ))}
        {(m.text || m.deletedAt || m.files.length > 0) && (
          <div
            onClick={own ? onChoose : undefined}
            className={
              m.deletedAt
                ? 'rounded-2xl border border-dashed border-border px-3 py-1.5 text-sm italic text-muted-foreground'
                : m.text
                  ? `max-w-full rounded-2xl px-3 py-1.5 ${mine ? 'bg-primary text-primary-foreground' : 'bg-muted'}`
                  : 'text-muted-foreground'
            }
          >
            {m.deletedAt ? (
              'Mesaj silindi'
            ) : (
              <span className="whitespace-pre-wrap break-words">
                {splitLinks(m.text).map((part, i) =>
                  part.link ? (
                    <a key={i} href={part.text} target="_blank" rel="noopener noreferrer" className="underline">
                      {part.text}
                    </a>
                  ) : (
                    part.text
                  ),
                )}
              </span>
            )}
            <time className="ml-2 inline-block text-xs opacity-75" dateTime={m.sentAt} title={new Date(m.sentAt).toLocaleString('tr-TR')}>
              {m.editedAt && !m.deletedAt && 'düzenlendi '}
              {time}
            </time>
          </div>
        )}
      </div>
      {own && (
        <span className={`flex shrink-0 items-center self-center transition-opacity focus-within:opacity-100 ${chosen ? '' : 'opacity-0 group-hover:opacity-100 compact:hidden'}`}>
          <button type="button" onClick={onEdit} className="rounded-lg p-2 text-muted-foreground hover:bg-accent hover:text-foreground" aria-label="Mesajı düzenle" title="Düzenle">
            <Pencil className="h-4 w-4" />
          </button>
          <button type="button" onClick={onRemove} className="rounded-lg p-2 text-muted-foreground hover:bg-accent hover:text-red-500" aria-label="Mesajı sil" title="Sil">
            <Trash2 className="h-4 w-4" />
          </button>
        </span>
      )}
    </li>
  );
}
