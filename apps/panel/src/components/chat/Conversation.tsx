'use client';

import { Fragment, useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { ArrowDown, Loader2, Paperclip, SendHorizontal, X } from 'lucide-react';
import { goesOn, MessageRow } from '@/components/chat/MessageRow';
import { dayName, markRead, MAX_FILES, MAX_TEXT, type Chat, type Message } from '@/lib/chat';
import { formatBytes } from '@/lib/utils';
import { useAppStore } from '@/store';
import { draftOf, problemOf, useChatStore, type Upload } from '@/store/chat';

/** This close to the end counts as being there (CSS pixels). */
const END_PX = 60;
/** Older messages are fetched before the reader arrives at the first one. */
const OLDER_PX = 200;

function usePageVisible(): boolean {
  const [visible, setVisible] = useState(true);
  useEffect(() => {
    const update = () => setVisible(document.visibilityState === 'visible');
    update();
    document.addEventListener('visibilitychange', update);
    return () => document.removeEventListener('visibilitychange', update);
  }, []);
  return visible;
}

/** The messages of a conversation and the field to write one. `covered`: something lies over it, nobody reads it. */
export function Conversation({ chat, covered = false }: { chat: Chat; covered?: boolean }) {
  const { id } = chat;
  const me = useAppStore((s) => s.auth.user?.id);
  const page = useChatStore((s) => s.pages[id]);
  const load = useChatStore((s) => s.load);
  const loadOlder = useChatStore((s) => s.loadOlder);
  const attach = useChatStore((s) => s.attach);
  const remove = useChatStore((s) => s.remove);
  const [problem, setProblem] = useState('');
  const [chosen, setChosen] = useState<number | null>(null);
  const [editing, setEditing] = useState<Message | null>(null);
  const [dropping, setDropping] = useState(false);

  const missing = !page;
  const read = useCallback(() => {
    setProblem('');
    load(id).catch((error: unknown) => setProblem(problemOf(error)));
  }, [id, load]);
  useEffect(() => {
    if (missing) read();
  }, [missing, read]);

  // The list stays at its end when something comes, unless the reader has
  // scrolled up; then it stays at what they read, also when older ones come.
  const list = useRef<HTMLDivElement>(null);
  const atEnd = useRef(true);
  const [away, setAway] = useState(false);
  const [older, setOlder] = useState(false);
  const shape = useRef({ first: 0, height: 0 });
  const messages = page?.messages;
  const first = messages?.[0]?.id ?? 0;
  const toEnd = useCallback(() => {
    if (list.current) list.current.scrollTop = list.current.scrollHeight;
  }, []);
  useLayoutEffect(() => {
    const element = list.current;
    if (!element) return;
    if (atEnd.current) toEnd();
    else if (first < shape.current.first) element.scrollTop += element.scrollHeight - shape.current.height;
    shape.current = { first, height: element.scrollHeight };
  }, [messages, first, toEnd]);
  useEffect(() => {
    if (!list.current || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(() => atEnd.current && toEnd());
    observer.observe(list.current);
    return () => observer.disconnect();
  }, [toEnd]);

  const more = page?.more ?? false;
  const fetchOlder = async () => {
    if (older || !more) return;
    setOlder(true);
    await loadOlder(id).catch((error: unknown) => setProblem(problemOf(error)));
    setOlder(false);
  };

  const looking = usePageVisible() && !covered && !away;
  const lastId = chat.last?.id;
  useEffect(() => {
    if (looking && !missing && chat.unread > 0 && lastId) markRead(id, lastId).catch(() => undefined); // tried again with the next one
  }, [looking, missing, chat.unread, id, lastId]);

  const removeMessage = (m: Message) => {
    if (!confirm('Bu mesaj herkes için silinsin mi?')) return;
    remove(m).catch((error: unknown) => setProblem(problemOf(error)));
  };

  const alone = !chat.members.some((m) => m.id !== me && !m.gone);

  return (
    <div
      className="relative flex min-h-0 flex-1 flex-col"
      onDragOver={(e) => {
        if (alone || !e.dataTransfer.types.includes('Files')) return;
        e.preventDefault();
        setDropping(true);
      }}
      onDragLeave={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node | null)) setDropping(false);
      }}
      onDrop={(e) => {
        if (!dropping) return;
        e.preventDefault();
        setDropping(false);
        attach(id, Array.from(e.dataTransfer.files));
      }}
    >
      <div
        ref={list}
        role="log"
        aria-label="Mesajlar"
        style={{ overflowAnchor: 'none' }}
        className="min-h-0 flex-1 overflow-y-auto px-4 pb-3 compact:px-3"
        onScroll={(e) => {
          const { scrollHeight, scrollTop, clientHeight } = e.currentTarget;
          atEnd.current = scrollHeight - scrollTop - clientHeight < END_PX;
          setAway(!atEnd.current);
          if (scrollTop < OLDER_PX) void fetchOlder();
        }}
      >
        {more && (
          <div className="py-3 text-center">
            <button type="button" onClick={() => void fetchOlder()} disabled={older} className="text-sm text-primary hover:underline disabled:opacity-50">
              {older ? 'Yükleniyor…' : 'Daha eski mesajlar'}
            </button>
          </div>
        )}
        {missing && !problem && (
          <p className="flex items-center justify-center gap-2 py-6 text-sm text-muted-foreground">
            <Loader2 className="h-4 w-4 animate-spin" /> Yükleniyor…
          </p>
        )}
        {messages?.length === 0 && <p className="py-6 text-center text-sm text-muted-foreground">Henüz mesaj yok. İlk mesajı siz yazın.</p>}
        <ul>
          {messages?.map((m, i) => {
            const before = messages[i - 1];
            const day = new Date(m.sentAt);
            const newDay = !before || new Date(before.sentAt).toDateString() !== day.toDateString();
            return (
              <Fragment key={m.id}>
                {newDay && (
                  <li className="pt-4 text-center text-xs font-medium text-muted-foreground" role="separator">
                    {dayName(day)}
                  </li>
                )}
                <MessageRow
                  message={m}
                  mine={m.userId === me}
                  named={chat.group}
                  follows={!newDay && goesOn(before, m)}
                  chosen={chosen === m.id}
                  onChoose={() => setChosen(chosen === m.id ? null : m.id)}
                  onEdit={() => {
                    setChosen(null);
                    setEditing(m);
                  }}
                  onRemove={() => removeMessage(m)}
                />
              </Fragment>
            );
          })}
        </ul>
        <Seen chat={chat} last={messages?.[messages.length - 1]} me={me} />
      </div>

      {away && (
        <button
          type="button"
          onClick={toEnd}
          className="absolute bottom-20 right-4 flex items-center gap-2 rounded-full border border-border bg-card px-3 py-2 text-sm shadow-lg hover:bg-accent"
          aria-label="En yeni mesaja git"
        >
          {chat.unread > 0 && `${chat.unread} yeni`}
          <ArrowDown className="h-4 w-4" />
        </button>
      )}
      {problem && (
        <p role="alert" className="flex items-center justify-between gap-2 px-4 py-1 text-sm text-red-600 dark:text-red-400">
          {problem}
          {missing && (
            <button type="button" onClick={read} className="underline">
              Yeniden dene
            </button>
          )}
        </p>
      )}
      {alone ? (
        <p className="shrink-0 border-t border-border p-4 text-center text-sm text-muted-foreground">
          {chat.group ? 'Grupta sizden başka kimse kalmadı.' : 'Bu kişinin hesabı silinmiş; artık yazılamaz.'}
        </p>
      ) : editing ? (
        <Editor key={editing.id} message={editing} onDone={() => setEditing(null)} />
      ) : (
        <Composer
          id={id}
          onSent={() => {
            atEnd.current = true;
            setAway(false);
          }}
        />
      )}
      {dropping && (
        <div className="pointer-events-none absolute inset-2 flex items-center justify-center rounded-xl border-2 border-dashed border-primary bg-background/90 text-lg font-medium">Göndermek için dosyaları bırakın</div>
      )}
    </div>
  );
}

/** Under one's own last message: who has read it. */
function Seen({ chat, last, me }: { chat: Chat; last?: Message; me?: string }) {
  if (!last || last.userId !== me || last.event || last.call || last.deletedAt) return null;
  const readers = chat.members.filter((m) => m.id !== me && m.read >= last.id);
  if (readers.length === 0) return null;
  const everybody = readers.length === chat.members.length - 1;
  return <p className="pt-1 text-right text-xs text-muted-foreground">{!chat.group ? 'Görüldü' : everybody ? 'Herkes gördü' : `Gören: ${readers.map((m) => m.name).join(', ')}`}</p>;
}

/** A text field that sends with Enter. */
function Writing({ value, onChange, onSend, onEscape, onPaste, label }: { value: string; onChange: (text: string) => void; onSend: () => void; onEscape?: () => void; onPaste?: (e: React.ClipboardEvent) => void; label: string }) {
  const field = useRef<HTMLTextAreaElement>(null);
  // As high as its text, up to a limit.
  useLayoutEffect(() => {
    const element = field.current;
    if (!element) return;
    element.style.height = 'auto';
    element.style.height = `${element.scrollHeight + 2}px`;
  }, [value]);
  // A finger that opens a conversation does not ask for the keyboard yet; one that edits does.
  const edits = useRef(!!onEscape);
  useEffect(() => {
    if (edits.current || window.matchMedia?.('(pointer: fine)').matches) field.current?.focus();
  }, []);
  return (
    <textarea
      ref={field}
      value={value}
      onChange={(e) => onChange(e.target.value)}
      onPaste={onPaste}
      onKeyDown={(e) => {
        if (e.key === 'Escape') onEscape?.();
        if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
          e.preventDefault();
          onSend();
        }
      }}
      rows={1}
      maxLength={MAX_TEXT}
      placeholder={label}
      aria-label={label}
      enterKeyHint="send"
      className="max-h-40 min-w-0 flex-1 resize-none rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-primary"
    />
  );
}

const SEND = 'flex h-[42px] w-[42px] shrink-0 items-center justify-center rounded-lg bg-primary text-primary-foreground hover:bg-primary/90 disabled:opacity-50';

function Composer({ id, onSent }: { id: string; onSent: () => void }) {
  const draft = useChatStore((s) => draftOf(s, id));
  const { setDraftText, attach, detach, send } = useChatStore.getState();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const picker = useRef<HTMLInputElement>(null);
  const full = draft.uploads.length >= MAX_FILES;
  const ready = (!!draft.text.trim() || draft.uploads.length > 0) && draft.uploads.every((u) => u.file) && !busy;

  const submit = async () => {
    if (!ready) return;
    setBusy(true);
    setProblem('');
    onSent();
    await send(id).catch((error: unknown) => setProblem(problemOf(error)));
    setBusy(false);
  };

  return (
    <div className="shrink-0 border-t border-border p-2">
      {problem && (
        <p role="alert" className="px-2 pb-2 text-sm text-red-600 dark:text-red-400">
          {problem}
        </p>
      )}
      {draft.uploads.length > 0 && (
        <ul className="flex max-h-40 flex-wrap gap-2 overflow-y-auto pb-2" aria-label="Gönderilecek dosyalar">
          {draft.uploads.map((u) => (
            <UploadChip key={u.key} upload={u} onRemove={() => detach(id, u.key)} />
          ))}
        </ul>
      )}
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
        className="flex items-end gap-2"
      >
        <input
          ref={picker}
          type="file"
          multiple
          hidden
          aria-label="Dosya seç"
          onChange={(e) => {
            attach(id, Array.from(e.target.files ?? []));
            e.target.value = ''; // the same file can be chosen again
          }}
        />
        <button
          type="button"
          onClick={() => picker.current?.click()}
          disabled={full}
          className="flex h-[42px] w-[42px] shrink-0 items-center justify-center rounded-lg text-muted-foreground hover:bg-accent hover:text-foreground disabled:opacity-50"
          aria-label="Dosya ekle"
          title={full ? `Bir mesajda en çok ${MAX_FILES} dosya gönderilir` : 'Dosya ekle'}
        >
          <Paperclip className="h-5 w-5" />
        </button>
        <Writing
          value={draft.text}
          onChange={(text) => setDraftText(id, text)}
          onSend={() => void submit()}
          onPaste={(e) => {
            // A copied picture; text that was copied along with it is left to the field.
            const files = Array.from(e.clipboardData.files);
            if (files.length === 0 || e.clipboardData.types.includes('text/plain')) return;
            e.preventDefault();
            attach(id, files);
          }}
          label="Mesaj yazın"
        />
        <button type="submit" disabled={!ready} className={SEND} aria-label="Gönder">
          <SendHorizontal className="h-5 w-5" />
        </button>
      </form>
    </div>
  );
}

function UploadChip({ upload: u, onRemove }: { upload: Upload; onRemove: () => void }) {
  const percent = u.size > 0 ? Math.min(100, Math.round((u.sent / u.size) * 100)) : 0;
  return (
    <li className={`relative w-56 max-w-full overflow-hidden rounded-lg border px-3 py-1.5 ${u.error ? 'border-red-500' : 'border-border'}`}>
      <div className="flex items-center gap-2">
        <div className="min-w-0 flex-1">
          <p className="truncate text-sm">{u.name}</p>
          <p className={`text-xs ${u.error ? 'text-red-600 dark:text-red-400' : 'text-muted-foreground'}`} role={u.error ? 'alert' : undefined}>
            {u.error || (u.file ? formatBytes(u.size) : `${formatBytes(u.size)}, %${percent}`)}
          </p>
        </div>
        <button type="button" onClick={onRemove} className="rounded p-1 hover:bg-accent" aria-label={`${u.name}: çıkar`}>
          <X className="h-4 w-4" />
        </button>
      </div>
      {!u.file && !u.error && <span className="absolute bottom-0 left-0 h-0.5 bg-primary transition-[width]" style={{ width: `${percent}%` }} />}
    </li>
  );
}

function Editor({ message, onDone }: { message: Message; onDone: () => void }) {
  const edit = useChatStore((s) => s.edit);
  const [text, setText] = useState(message.text);
  const [problem, setProblem] = useState('');
  const save = async () => {
    if (!text.trim() && message.files.length === 0) return;
    try {
      if (text.trim() !== message.text) await edit(message, text.trim());
      onDone();
    } catch (error) {
      setProblem(problemOf(error));
    }
  };
  return (
    <div className="shrink-0 border-t border-border p-2">
      <p className="flex items-center justify-between px-2 pb-1 text-sm text-muted-foreground">
        Mesajı düzenliyorsunuz
        <button type="button" onClick={onDone} className="rounded p-1 hover:bg-accent" aria-label="Düzenlemekten vazgeç">
          <X className="h-4 w-4" />
        </button>
      </p>
      {problem && (
        <p role="alert" className="px-2 pb-2 text-sm text-red-600 dark:text-red-400">
          {problem}
        </p>
      )}
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void save();
        }}
        className="flex items-end gap-2"
      >
        <Writing value={text} onChange={setText} onSend={() => void save()} onEscape={onDone} label="Mesajın yeni hâli" />
        <button type="submit" className={SEND} aria-label="Kaydet">
          <SendHorizontal className="h-5 w-5" />
        </button>
      </form>
    </div>
  );
}
