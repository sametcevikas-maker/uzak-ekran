'use client';

import { personColor, initials, splitLinks, type ChatMessage } from '@/lib/meetings';

const time = (date: string) => new Date(date).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });

/** Two messages by one person within this time stand under one name. */
const SAME_TURN_MS = 3 * 60_000;

/** A meeting's chat. `me` is this account's id. */
export function ChatLines({ messages, me }: { messages: ChatMessage[]; me?: string }) {
  return (
    <ul className="space-y-1">
      {messages.map((m, i) => {
        const before = messages[i - 1];
        const goesOn = before?.userId === m.userId && before.name === m.name && Date.parse(m.sentAt) - Date.parse(before.sentAt) < SAME_TURN_MS;
        return (
          <li key={m.id} className={`flex gap-2 ${goesOn || i === 0 ? '' : 'pt-3'}`}>
            <span className="w-7 shrink-0">
              {!goesOn && (
                <span
                  className="flex h-7 w-7 items-center justify-center rounded-full text-xs font-medium text-white"
                  style={{ backgroundColor: personColor(m.userId) }}
                  aria-hidden="true"
                >
                  {initials(m.name)}
                </span>
              )}
            </span>
            <div className="min-w-0 flex-1">
              {!goesOn && (
                <p className="text-sm">
                  <span className="font-medium">{m.userId === me ? 'Siz' : m.name}</span>{' '}
                  <time className="text-xs text-muted-foreground" dateTime={m.sentAt}>
                    {time(m.sentAt)}
                  </time>
                </p>
              )}
              <p className="whitespace-pre-wrap break-words text-sm">
                {splitLinks(m.text).map((part, j) =>
                  part.link ? (
                    <a key={j} href={part.text} target="_blank" rel="noopener noreferrer" className="break-all text-primary underline">
                      {part.text}
                    </a>
                  ) : (
                    part.text
                  ),
                )}
              </p>
            </div>
          </li>
        );
      })}
    </ul>
  );
}
