'use client';

import { useEffect, useRef, useState } from 'react';
import { Search, Users, X } from 'lucide-react';
import { chatName, matches, otherOf, type Chat, type ChatPerson } from '@/lib/chat';
import { initials, personColor } from '@/lib/meetings';

export const INPUT = 'w-full rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-primary';
export const PRIMARY = 'inline-flex items-center justify-center gap-2 rounded-lg bg-primary px-4 py-2 text-primary-foreground hover:bg-primary/90 disabled:opacity-50';
export const PLAIN = 'inline-flex items-center justify-center gap-2 rounded-lg border border-border px-4 py-2 hover:bg-accent disabled:opacity-50';
export const ICON = 'flex h-10 w-10 shrink-0 items-center justify-center rounded-lg hover:bg-accent disabled:opacity-50';

const SIZES = { small: 'h-8 w-8 text-xs', normal: 'h-10 w-10 text-sm', large: 'h-24 w-24 text-3xl' };

export function PersonAvatar({ id, name, online, size = 'normal' }: { id: string; name: string; online?: boolean; size?: keyof typeof SIZES }) {
  return (
    <span className="relative shrink-0">
      <span className={`flex items-center justify-center rounded-full font-medium text-white ${SIZES[size]}`} style={{ backgroundColor: personColor(id) }} aria-hidden="true">
        {initials(name)}
      </span>
      {online !== undefined && (
        <span
          className={`absolute bottom-0 right-0 h-3 w-3 rounded-full border-2 border-card ${online ? 'bg-green-500' : 'bg-gray-400'}`}
          role="img"
          aria-label={online ? 'Çevrim içi' : 'Çevrim dışı'}
        />
      )}
    </span>
  );
}

export function ChatAvatar({ chat, me, size = 'normal', presence = true }: { chat: Chat; me?: string; size?: keyof typeof SIZES; presence?: boolean }) {
  const other = otherOf(chat, me);
  if (other) return <PersonAvatar id={other.id} name={other.name} online={presence ? other.online : undefined} size={size} />;
  return (
    <span className={`flex shrink-0 items-center justify-center rounded-full text-white ${SIZES[size]}`} style={{ backgroundColor: personColor(chat.id) }} aria-hidden="true">
      {chat.group ? <Users className="h-1/2 w-1/2" /> : initials(chatName(chat, me))}
    </span>
  );
}

/** A window over the page. */
export function Dialog({ title, onClose, children }: { title: string; onClose: () => void; children: React.ReactNode }) {
  const box = useRef<HTMLDivElement>(null);
  const close = useRef(onClose);
  close.current = onClose;
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    box.current?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') close.current();
    };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
      before?.focus();
    };
  }, []);
  return (
    <div className="fixed inset-0 z-40 flex items-center justify-center bg-black/60 p-4" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div ref={box} role="dialog" aria-modal="true" aria-label={title} tabIndex={-1} className="flex max-h-full w-full max-w-md flex-col rounded-xl border border-border bg-card shadow-2xl focus:outline-none">
        <div className="flex shrink-0 items-center justify-between border-b border-border px-4 py-2">
          <h3 className="font-semibold">{title}</h3>
          <button type="button" onClick={onClose} className={ICON} aria-label="Kapat">
            <X className="h-5 w-5" />
          </button>
        </div>
        <div className="min-h-0 overflow-y-auto p-4">{children}</div>
      </div>
    </div>
  );
}

export function SearchField({ value, onChange, label }: { value: string; onChange: (value: string) => void; label: string }) {
  return (
    <label className="relative block">
      <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
      <input type="search" value={value} onChange={(e) => onChange(e.target.value)} placeholder={label} aria-label={label} className={`${INPUT} pl-9`} />
    </label>
  );
}

/** Chooses people by name. */
export function PeoplePicker({ people, chosen, onChange }: { people: ChatPerson[]; chosen: string[]; onChange: (chosen: string[]) => void }) {
  const [query, setQuery] = useState('');
  const shown = people.filter((p) => matches(query, p.name, p.email));
  return (
    <div className="space-y-2">
      {people.length > 6 && <SearchField value={query} onChange={setQuery} label="Kişi ara" />}
      <ul className="max-h-64 divide-y divide-border overflow-y-auto rounded-lg border border-border">
        {shown.map((p) => (
          <li key={p.id}>
            <label className="flex cursor-pointer items-center gap-3 px-3 py-2 hover:bg-accent">
              <input
                type="checkbox"
                checked={chosen.includes(p.id)}
                onChange={(e) => onChange(e.target.checked ? [...chosen, p.id] : chosen.filter((id) => id !== p.id))}
                className="h-4 w-4 accent-primary"
              />
              <PersonAvatar id={p.id} name={p.name} size="small" />
              <span className="min-w-0">
                <span className="block truncate">{p.name}</span>
                <span className="block truncate text-xs text-muted-foreground">{p.email}</span>
              </span>
            </label>
          </li>
        ))}
        {shown.length === 0 && <li className="px-3 py-4 text-sm text-muted-foreground">{people.length === 0 ? 'Eklenecek başka kişi yok.' : 'Eşleşen kişi yok.'}</li>}
      </ul>
    </div>
  );
}
