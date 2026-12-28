import { jest } from '@jest/globals';
import { toChat, toMessage, type ChatFile } from '@/lib/chat';
import { useAppStore } from '@/store';
import { chatOf, draftOf, unreadCount, useChatStore } from '@/store/chat';
import { answer, chatRow, ME, messageRow, overviewRow, signedIn } from './rows';

let requests: string[];
let pages: Record<string, unknown>;

/** An upload that the test moves on by hand. */
class Upload {
  static all: Upload[] = [];
  upload: { onprogress?: (e: { loaded: number }) => void } = {};
  status = 0;
  response: unknown = null;
  onload?: () => void;
  onabort?: () => void;
  url = '';
  aborted = false;
  open(_method: string, url: string) {
    this.url = url;
  }
  setRequestHeader() {}
  send() {
    Upload.all.push(this);
  }
  abort() {
    this.aborted = true;
    this.onabort?.();
  }
  done(status: number, response: unknown) {
    this.status = status;
    this.response = response;
    this.onload?.();
  }
}

const store = () => useChatStore.getState();
const texts = (id = 'c1') => store().pages[id]?.messages.map((m) => m.text);
const settle = () => new Promise((resolve) => setTimeout(resolve, 0));
const range = (from: number, to: number) => Array.from({ length: to - from + 1 }, (_, i) => messageRow(from + i, 'u2', String(from + i)));

beforeEach(() => {
  requests = [];
  pages = {};
  Upload.all = [];
  global.XMLHttpRequest = Upload as unknown as typeof XMLHttpRequest;
  useAppStore.setState({ auth: signedIn() });
  store().reset();
  store().setOverview({ available: true, calls: true, canStart: true, maxFile: 1000, secureUrl: '', pushKey: '', people: overviewRow().people, chats: [toChat(chatRow())] });
  global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace('/api/control-plane/chat', '');
    requests.push(`${init?.method} ${path} ${init?.body ?? ''}`.trim());
    if (path in pages) return answer(pages[path]);
    if (init?.method === 'POST') return answer({ message: messageRow(99, ME, JSON.parse(String(init.body)).text) }, 201);
    return Promise.resolve({ ok: true, status: 204 } as Response);
  }) as unknown as typeof fetch;
});

test('messages that arrive join a conversation without leaving a gap', async () => {
  store().putChat(toChat(chatRow()), toMessage(messageRow(60, 'u2', '60')));
  expect(texts()).toBeUndefined(); // it was never opened: it is read when it is

  pages['/chats/c1/messages'] = { messages: range(11, 60), more: true };
  await store().load('c1');
  store().putChat(toChat(chatRow()), toMessage(messageRow(61, 'u2', '61')));
  store().putChat(toChat(chatRow()), toMessage(messageRow(5, 'u2', 'changed'))); // an old one, from before what is known
  expect(texts()).toEqual(range(11, 61).map((m) => m.text));

  pages['/chats/c1/messages?before=11'] = { messages: range(1, 10), more: false };
  await store().loadOlder('c1');
  expect(texts()).toHaveLength(61);
  await store().loadOlder('c1');
  expect(requests).toHaveLength(2); // there is nothing older
});

test('after a long absence the list starts again rather than skip what was missed', async () => {
  pages['/chats/c1/messages'] = { messages: range(1, 50), more: false };
  await store().load('c1');
  pages['/chats/c1/messages'] = { messages: range(40, 89), more: true };
  await store().load('c1');
  expect(texts()).toHaveLength(89);
  expect(store().pages.c1.more).toBe(false);
  pages['/chats/c1/messages'] = { messages: range(120, 169), more: true };
  await store().load('c1');
  expect(texts()?.[0]).toBe('120');
  expect(store().pages.c1.more).toBe(true);
});

test('conversations: the newest first, unread added up, gone when somebody is taken out', () => {
  store().putChat(toChat(chatRow({ id: 'c2', group: true, title: 'Proje', unread: 2, last: messageRow(5, 'u2', 'x', { chat_id: 'c2' }) })));
  store().putChat(toChat(chatRow({ unread: 1, last: messageRow(4, 'u2', 'y') })));
  expect(store().overview?.chats.map((c) => c.id)).toEqual(['c2', 'c1']);
  expect(unreadCount(store())).toBe(3);
  store().setOnline('u2', false);
  expect(store().overview?.people[0].online).toBe(false);
  expect(chatOf(store(), 'c1')?.members[1].online).toBe(false);
  store().open('c2');
  store().dropChat('c2');
  expect(store().openId).toBeNull();
  expect(unreadCount(store())).toBe(1);
});

test('files go up at once and are sent with the message', async () => {
  const file = (name: string, size = 10) => new File(['x'.repeat(size)], name);
  store().attach('c1', [file('bir ç.txt'), file('buyuk.bin', 1001), file('iki.txt')]);
  await settle();
  const uploads = () => draftOf(store(), 'c1').uploads;
  expect(uploads().map((u) => !!u.error)).toEqual([false, true, false]);
  expect(Upload.all.map((u) => u.url)).toEqual(['http://localhost:8080/api/v1/chat/chats/c1/files?name=bir%20%C3%A7.txt', 'http://localhost:8080/api/v1/chat/chats/c1/files?name=iki.txt']);
  Upload.all[0].upload.onprogress?.({ loaded: 4 });
  expect(uploads()[0].sent).toBe(4);
  const stored: ChatFile = { id: 'f1', name: 'bir ç.txt', size: 10, type: '' };
  Upload.all[0].done(201, { file: stored });
  Upload.all[1].done(507, { code: 'full' });
  await settle();
  expect(uploads()[0].file).toEqual(stored);
  expect(uploads()[2].error).toBe('Sunucuda dosyalara ayrılan yer doldu.');

  store().detach('c1', uploads()[2].key);
  store().detach('c1', uploads()[1].key);
  store().setDraftText('c1', ' Buyurun ');
  const sending = store().send('c1');
  store().setDraftText('c1', 'sonraki'); // written while the first is on its way
  await sending;
  expect(requests).toEqual(['POST /chats/c1/messages {"text":"Buyurun","files":["f1"]}']);
  expect(draftOf(store(), 'c1')).toEqual({ text: 'sonraki', uploads: [] });
});

test('a file that is taken back leaves the server too', async () => {
  store().attach('c1', [new File(['x'], 'a'), new File(['y'], 'b')]);
  await settle();
  const [a, b] = draftOf(store(), 'c1').uploads;
  Upload.all[0].done(201, { file: { id: 'f1', name: 'a', size: 1, type: '' } });
  await settle();
  store().detach('c1', a.key);
  store().detach('c1', b.key);
  await settle();
  expect(requests).toEqual(['DELETE /files/f1']);
  expect(Upload.all[1].aborted).toBe(true);
  expect(draftOf(store(), 'c1').uploads).toEqual([]);
});
