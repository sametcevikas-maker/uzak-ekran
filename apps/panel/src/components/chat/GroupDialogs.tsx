'use client';

import { useState } from 'react';
import { LogOut, UserMinus, UserPlus } from 'lucide-react';
import { Dialog, INPUT, PeoplePicker, PersonAvatar, PLAIN, PRIMARY } from '@/components/chat/parts';
import { addPeople, removePerson, renameGroup, startGroup, type Chat, type ChatPerson } from '@/lib/chat';
import { mayManage, useAppStore } from '@/store';
import { problemOf, useChatStore } from '@/store/chat';

/** The longest name of a group the server takes. */
const MAX_TITLE = 120;

/** Runs one request at a time and keeps what went wrong. */
function useAction() {
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const run = async (action: () => Promise<unknown>) => {
    setBusy(true);
    setProblem('');
    try {
      await action();
    } catch (error) {
      setProblem(problemOf(error));
    }
    setBusy(false);
  };
  return { busy, problem, run };
}

const Problem = ({ text }: { text: string }) =>
  text ? (
    <p role="alert" className="text-sm text-red-600 dark:text-red-400">
      {text}
    </p>
  ) : null;

export function NewGroup({ onClose, onMade }: { onClose: () => void; onMade: () => void }) {
  const people = useChatStore((s) => s.overview?.people) ?? [];
  const [title, setTitle] = useState('');
  const [chosen, setChosen] = useState<string[]>([]);
  const { busy, problem, run } = useAction();

  const create = (e: React.FormEvent) => {
    e.preventDefault();
    void run(async () => {
      const chat = await startGroup(title.trim(), chosen);
      useChatStore.getState().putChat(chat);
      useChatStore.getState().open(chat.id);
      onMade();
      onClose();
    });
  };

  return (
    <Dialog title="Yeni grup" onClose={onClose}>
      <form onSubmit={create} className="space-y-4">
        <label className="block">
          <span className="mb-1 block text-sm font-medium">Grubun adı</span>
          <input value={title} onChange={(e) => setTitle(e.target.value)} maxLength={MAX_TITLE} className={INPUT} placeholder="Örnek: Proje ekibi" />
        </label>
        <div>
          <span className="mb-1 block text-sm font-medium">Kişiler</span>
          <PeoplePicker people={people} chosen={chosen} onChange={setChosen} />
        </div>
        <Problem text={problem} />
        <div className="flex justify-end gap-2">
          <button type="button" onClick={onClose} className={PLAIN}>
            Vazgeç
          </button>
          <button type="submit" disabled={busy || !title.trim() || chosen.length === 0} className={PRIMARY}>
            Grubu kur
          </button>
        </div>
      </form>
    </Dialog>
  );
}

/** Who is in a group, and what may be changed about it. */
export function GroupInfo({ chat, onClose }: { chat: Chat; onClose: () => void }) {
  const user = useAppStore((s) => s.auth.user);
  const everybody = useChatStore((s) => s.overview?.people) ?? [];
  const mayChange = useChatStore((s) => !!s.overview?.canStart);
  const [title, setTitle] = useState(chat.title);
  const [adding, setAdding] = useState<string[] | null>(null);
  const { busy, problem, run } = useAction();

  const mayRemove = useAppStore(mayManage) || chat.createdBy === user?.id;
  const outside: ChatPerson[] = everybody.filter((p) => !chat.members.some((m) => m.id === p.id));

  return (
    <Dialog title="Grup bilgileri" onClose={onClose}>
      <div className="space-y-4">
        {mayChange && (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              void run(() => renameGroup(chat.id, title.trim()));
            }}
            className="flex items-end gap-2"
          >
            <label className="min-w-0 flex-1">
              <span className="mb-1 block text-sm font-medium">Grubun adı</span>
              <input value={title} onChange={(e) => setTitle(e.target.value)} maxLength={MAX_TITLE} className={INPUT} />
            </label>
            <button type="submit" disabled={busy || !title.trim() || title.trim() === chat.title} className={PLAIN}>
              Değiştir
            </button>
          </form>
        )}

        <div>
          <h4 className="mb-1 text-sm font-medium">{chat.members.length} kişi</h4>
          <ul className="divide-y divide-border rounded-lg border border-border">
            {chat.members.map((m) => (
              <li key={m.id} className="flex items-center gap-3 px-3 py-2">
                <PersonAvatar id={m.id} name={m.name} online={m.online} size="small" />
                <span className="min-w-0 flex-1">
                  <span className="block truncate">{m.id === user?.id ? `${m.name} (siz)` : m.name}</span>
                  <span className="block truncate text-xs text-muted-foreground">{m.email}</span>
                </span>
                {mayRemove && m.id !== user?.id && (
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => confirm(`${m.name} gruptan çıkarılsın mı?`) && void run(() => removePerson(chat.id, m.id))}
                    className="rounded-lg p-2 text-muted-foreground hover:bg-accent hover:text-red-500 disabled:opacity-50"
                    aria-label={`${m.name}: gruptan çıkar`}
                    title="Gruptan çıkar"
                  >
                    <UserMinus className="h-4 w-4" />
                  </button>
                )}
              </li>
            ))}
          </ul>
        </div>

        {adding && (
          <div className="space-y-2">
            <PeoplePicker people={outside} chosen={adding} onChange={setAdding} />
            <p className="text-xs text-muted-foreground">Sonradan eklenen kişi yalnız eklendikten sonra yazılanları görür.</p>
          </div>
        )}
        <Problem text={problem} />
        <div className="flex flex-wrap justify-between gap-2">
          <button
            type="button"
            disabled={busy}
            onClick={() => confirm('Gruptan ayrılmak istiyor musunuz? Yeniden eklenene kadar yazışmayı göremezsiniz.') && user && void run(() => removePerson(chat.id, user.id).then(onClose))}
            className={`${PLAIN} text-red-600 dark:text-red-400`}
          >
            <LogOut className="h-4 w-4" />
            Gruptan ayrıl
          </button>
          {mayChange &&
            (adding ? (
              <button type="button" disabled={busy || adding.length === 0} onClick={() => void run(() => addPeople(chat.id, adding).then(() => setAdding(null)))} className={PRIMARY}>
                Seçilenleri ekle
              </button>
            ) : (
              <button type="button" onClick={() => setAdding([])} className={PLAIN}>
                <UserPlus className="h-4 w-4" />
                Kişi ekle
              </button>
            ))}
        </div>
      </div>
    </Dialog>
  );
}
