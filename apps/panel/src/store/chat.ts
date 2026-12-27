import { create } from 'zustand';
import {
  deleteMessage,
  discardFile,
  editMessage,
  fetchMessages,
  lastTime,
  MAX_FILES,
  mergeMessages,
  sendMessage,
  uploadFile,
  type Chat,
  type ChatFile,
  type ChatOverview,
  type ChatPerson,
  type Message,
} from '@/lib/chat';

/** What is known of a conversation: its newest messages, without gaps. */
interface Page {
  messages: Message[];
  /** There are older ones. */
  more: boolean;
}

export interface Upload {
  key: string;
  name: string;
  size: number;
  sent: number;
  /** Set once the server has it. */
  file: ChatFile | null;
  error: string;
  cancel: () => void;
}

/** What somebody is about to send. It stays while they look at something else. */
export interface Draft {
  text: string;
  uploads: Upload[];
}

const EMPTY_DRAFT: Draft = { text: '', uploads: [] };

interface ChatState {
  /** null until the server has answered. */
  overview: ChatOverview | null;
  error: string | null;
  /** Changes arrive as they happen. */
  live: boolean;
  /** The conversation on the page. */
  openId: string | null;
  pages: Record<string, Page>;
  drafts: Record<string, Draft>;

  setOverview: (overview: ChatOverview) => void;
  putChat: (chat: Chat, message?: Message) => void;
  dropChat: (id: string) => void;
  setOnline: (user: string, online: boolean) => void;
  setPeople: (people: ChatPerson[]) => void;
  open: (id: string | null) => void;
  /** Reads the newest messages of a conversation. */
  load: (id: string) => Promise<void>;
  loadOlder: (id: string) => Promise<void>;
  setDraftText: (id: string, text: string) => void;
  attach: (id: string, files: File[]) => void;
  detach: (id: string, key: string) => void;
  /** Sends the draft. */
  send: (id: string) => Promise<void>;
  edit: (message: Message, text: string) => Promise<void>;
  remove: (message: Message) => Promise<void>;
  /** Forgets everything: somebody else may sign in. */
  reset: () => void;
}

const NOTHING = { overview: null, error: null, live: false, openId: null, pages: {}, drafts: {} };

export const draftOf = (state: ChatState, id: string): Draft => state.drafts[id] ?? EMPTY_DRAFT;
export const chatOf = (state: ChatState, id: string | null): Chat | undefined => state.overview?.chats.find((c) => c.id === id);
export const unreadCount = (state: ChatState): number => state.overview?.chats.reduce((sum, c) => sum + c.unread, 0) ?? 0;

const newestFirst = (chats: Chat[]) => [...chats].sort((a, b) => lastTime(b) - lastTime(a));

export const useChatStore = create<ChatState>()((set, get) => {
  /** Puts messages the panel just got into a conversation that was read before. */
  const merge = (id: string, messages: Message[]) =>
    set((s) => {
      const page = s.pages[id];
      if (!page) return s;
      // One from before what is known would leave a gap after it.
      const from = page.more ? page.messages[0]?.id ?? 0 : 0;
      return { pages: { ...s.pages, [id]: { ...page, messages: mergeMessages(page.messages, messages.filter((m) => m.id >= from)) } } };
    });
  const change = (id: string, draft: (draft: Draft) => Draft) => set((s) => ({ drafts: { ...s.drafts, [id]: draft(draftOf(s, id)) } }));
  const changeUpload = (id: string, key: string, upload: Partial<Upload>) =>
    change(id, (d) => ({ ...d, uploads: d.uploads.map((u) => (u.key === key ? { ...u, ...upload } : u)) }));

  return {
    ...NOTHING,

    setOverview: (overview) =>
      set((s) => ({
        overview: { ...overview, chats: newestFirst(overview.chats) },
        error: null,
        // The others may have changed unseen; they are read again when they are opened.
        pages: s.openId && s.pages[s.openId] ? { [s.openId]: s.pages[s.openId] } : {},
      })),

    putChat: (chat, message) => {
      set((s) => (s.overview ? { overview: { ...s.overview, chats: newestFirst([chat, ...s.overview.chats.filter((c) => c.id !== chat.id)]) } } : s));
      if (message) merge(chat.id, [message]);
    },

    dropChat: (id) =>
      set((s) => {
        const { [id]: _page, ...pages } = s.pages;
        return {
          overview: s.overview && { ...s.overview, chats: s.overview.chats.filter((c) => c.id !== id) },
          openId: s.openId === id ? null : s.openId,
          pages,
        };
      }),

    setOnline: (user, online) =>
      set((s) => {
        if (!s.overview) return s;
        const at = <T extends { id: string; online: boolean }>(list: T[]) => list.map((p) => (p.id === user ? { ...p, online } : p));
        return { overview: { ...s.overview, people: at(s.overview.people), chats: s.overview.chats.map((c) => ({ ...c, members: at(c.members) })) } };
      }),

    setPeople: (people) => set((s) => (s.overview ? { overview: { ...s.overview, people } } : s)),

    open: (id) => set({ openId: id }),

    load: async (id) => {
      const found = await fetchMessages(id);
      set((s) => {
        const known = s.pages[id];
        // What was read earlier stays if the new page reaches it.
        const joins = known && (!found.more || known.messages.some((m) => m.id >= (found.messages[0]?.id ?? 0)));
        const page = joins ? { messages: mergeMessages(known.messages, found.messages), more: found.more && known.more } : found;
        return { pages: { ...s.pages, [id]: page } };
      });
    },

    loadOlder: async (id) => {
      const page = get().pages[id];
      if (!page?.more) return;
      const older = await fetchMessages(id, page.messages[0].id);
      set((s) => {
        const known = s.pages[id];
        return known ? { pages: { ...s.pages, [id]: { messages: mergeMessages(older.messages, known.messages), more: older.more } } } : s;
      });
    },

    setDraftText: (id, text) => change(id, (d) => ({ ...d, text })),

    attach: (id, files) => {
      const maxFile = get().overview?.maxFile ?? 0;
      for (const file of files.slice(0, MAX_FILES - draftOf(get(), id).uploads.length)) {
        const key = crypto.randomUUID();
        const stop = new AbortController();
        const tooLarge = maxFile > 0 && file.size > maxFile;
        const upload: Upload = {
          key,
          name: file.name,
          size: file.size,
          sent: 0,
          file: null,
          error: tooLarge ? `Dosya çok büyük; en çok ${Math.floor(maxFile / 1024 / 1024)} MB gönderilebilir.` : '',
          cancel: () => stop.abort(),
        };
        change(id, (d) => ({ ...d, uploads: [...d.uploads, upload] }));
        if (tooLarge) continue;
        uploadFile(id, file, (sent) => changeUpload(id, key, { sent }), stop.signal).then(
          (done) => {
            if (stop.signal.aborted) void discardFile(done.id).catch(() => undefined);
            else changeUpload(id, key, { file: done });
          },
          (error: unknown) => changeUpload(id, key, { error: error instanceof Error ? error.message : 'Dosya gönderilemedi.' }),
        );
      }
    },

    detach: (id, key) => {
      const upload = draftOf(get(), id).uploads.find((u) => u.key === key);
      change(id, (d) => ({ ...d, uploads: d.uploads.filter((u) => u.key !== key) }));
      if (upload?.file) void discardFile(upload.file.id).catch(() => undefined); // the server drops it by itself later
      else upload?.cancel();
    },

    send: async (id) => {
      const draft = draftOf(get(), id);
      const sent = await sendMessage(
        id,
        draft.text.trim(),
        draft.uploads.flatMap((u) => (u.file ? [u.file.id] : [])),
      );
      // What was written or added while it was on its way stays.
      change(id, (d) => ({ text: d.text === draft.text ? '' : d.text, uploads: d.uploads.filter((u) => !draft.uploads.some((s) => s.key === u.key)) }));
      merge(id, [sent]);
    },

    edit: async (message, text) => merge(message.chatId, [await editMessage(message.id, text)]),

    remove: async (message) => {
      await deleteMessage(message.id);
      merge(message.chatId, [{ ...message, text: '', files: [], deletedAt: new Date().toISOString() }]);
    },

    reset: () => {
      for (const draft of Object.values(get().drafts)) draft.uploads.forEach((u) => u.cancel());
      set(NOTHING);
    },
  };
});

export const problemOf = (error: unknown) => (error instanceof Error ? error.message : 'Bilinmeyen hata.');
