'use client';

import { useEffect, useState } from 'react';
import { AlertTriangle, ArrowLeft, Bell, BellOff, BellRing, Info, Loader2, MessageSquare, Phone, UsersRound, Video } from 'lucide-react';
import { PushSettings, usePushPlace } from '@/components/PushSettings';
import { Conversation } from '@/components/chat/Conversation';
import { GroupInfo, NewGroup } from '@/components/chat/GroupDialogs';
import { ChatAvatar, Dialog, ICON, PersonAvatar, PRIMARY, SearchField } from '@/components/chat/parts';
import { dismissToasts } from '@/hooks/useChatConnection';
import { COMPACT_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { useVisibleArea } from '@/hooks/useVisibleArea';
import { placeCall } from '@/lib/calls';
import { chatName, matches, messagePreview, otherOf, shortTime, startChat, type Chat, type ChatPerson } from '@/lib/chat';
import { devicesAllowed } from '@/lib/meetings';
import { useAppStore } from '@/store';
import { chatOf, problemOf, unreadCount, useChatStore } from '@/store/chat';
import { usePushStore } from '@/store/push';

type Tab = 'chats' | 'people';

const count = (n: number) => (n > 99 ? '99+' : n);

/** Conversations and people on the left, the open conversation on the right; one of them at a time on a phone. */
export function ChatPage() {
  const overview = useChatStore((s) => s.overview);
  const error = useChatStore((s) => s.error);
  const open = useChatStore((s) => s.open);
  const chat = useChatStore((s) => chatOf(s, s.openId));
  const covered = useAppStore((s) => !!s.meetingId && !s.meetingSmall);
  const me = useAppStore((s) => s.auth.user?.id);
  const compact = useMediaQuery(COMPACT_QUERY);
  // The keyboard of a phone slides over the page: the conversation then takes what is left of it.
  const area = useVisibleArea(compact && !!chat);

  // What the toasts say is in the list.
  useEffect(() => dismissToasts(), []);

  if (!overview?.available) {
    return (
      <div className="flex h-full items-center justify-center gap-2 p-4 text-center text-muted-foreground">
        {overview ? 'Bu sunucuda sohbet kapalı: verilerini saklayacak yeri yok.' : error ? error : <><Loader2 className="h-5 w-5 animate-spin" /> Yükleniyor…</>}
      </div>
    );
  }

  return (
    <div className="flex h-full">
      {(!compact || !chat) && (
        <div className="flex h-full w-80 shrink-0 flex-col border-r border-border bg-card/50 compact:w-full compact:border-r-0">
          <Browser openId={chat?.id} />
        </div>
      )}
      {chat ? (
        <section
          key={chat.id}
          aria-label={`Sohbet: ${chatName(chat, me)}`}
          className="flex h-full min-w-0 flex-1 flex-col bg-background"
          style={area?.keyboard ? { position: 'fixed', left: 0, right: 0, zIndex: 30, top: area.top, height: area.height } : undefined}
        >
          <Head chat={chat} onBack={compact ? () => open(null) : undefined} />
          <Conversation chat={chat} covered={covered} />
        </section>
      ) : (
        !compact && (
          <div className="flex flex-1 flex-col items-center justify-center gap-3 p-4 text-center text-muted-foreground">
            <MessageSquare className="h-12 w-12" />
            {overview.canStart ? 'Yazışmak için soldan bir sohbet ya da kişi seçin.' : 'Yazışmak için soldan bir sohbet seçin.'}
          </div>
        )
      )}
    </div>
  );
}

function Browser({ openId }: { openId?: string }) {
  const overview = useChatStore((s) => s.overview)!;
  const live = useChatStore((s) => s.live);
  const me = useAppStore((s) => s.auth.user?.id);
  const [tab, setTab] = useState<Tab>(overview.canStart && overview.chats.length === 0 ? 'people' : 'chats');
  const [query, setQuery] = useState('');
  const [newGroup, setNewGroup] = useState(false);
  const [notifications, setNotifications] = useState(false);
  const notified = usePushStore((s) => !!s.device);
  const place = usePushPlace();
  // Somebody who types a name wants the person, written to before or not.
  const chats = overview.chats.filter((c) => matches(query, chatName(c, me), ...c.members.map((m) => m.email)));
  const people = overview.people.filter((p) => matches(query, p.name, p.email));

  return (
    <>
      <div className="space-y-2 p-3">
        <div className="flex items-center justify-between gap-2">
          {overview.canStart ? (
            <div role="tablist" className="flex rounded-lg bg-muted p-1">
              {(['chats', 'people'] as const).map((t) => (
                <button key={t} type="button" role="tab" aria-selected={tab === t} onClick={() => setTab(t)} className={`rounded-md px-3 py-1 text-sm ${tab === t ? 'bg-background font-medium shadow' : 'text-muted-foreground hover:text-foreground'}`}>
                  {t === 'chats' ? 'Sohbetler' : 'Kişiler'}
                </button>
              ))}
            </div>
          ) : (
            <h2 className="text-lg font-semibold">Sohbetler</h2>
          )}
          <div className="flex">
            {overview.pushKey && place && place !== 'program' && (
              <button type="button" onClick={() => setNotifications(true)} className={ICON} aria-label="Bildirimler" title={`Bildirimler bu cihazda ${notified ? 'açık' : 'kapalı'}`}>
                {notified ? <Bell className="h-5 w-5" /> : <BellOff className="h-5 w-5" />}
              </button>
            )}
            {overview.canStart && (
              <button type="button" onClick={() => setNewGroup(true)} className={ICON} aria-label="Yeni grup" title="Yeni grup kur">
                <UsersRound className="h-5 w-5" />
              </button>
            )}
          </div>
        </div>
        <SearchField value={query} onChange={setQuery} label={tab === 'chats' ? 'Sohbet ara' : 'Kişi ara'} />
        {!live && (
          <p role="status" className="flex items-center gap-2 text-xs text-muted-foreground">
            <Loader2 className="h-3 w-3 animate-spin" /> Sunucuya yeniden bağlanılıyor…
          </p>
        )}
        <AskForNotifications onSettings={() => setNotifications(true)} />
      </div>
      <ul className="min-h-0 flex-1 overflow-y-auto px-2 pb-2">
        {tab === 'chats' ? chats.map((c) => <ChatItem key={c.id} chat={c} me={me} open={c.id === openId} />) : people.map((p) => <PersonItem key={p.id} person={p} calls={overview.calls} />)}
        {tab === 'chats' && chats.length === 0 && (
          <li className="px-2 py-4 text-sm text-muted-foreground">
            {query ? 'Eşleşen sohbet yok.' : overview.canStart ? 'Henüz sohbet yok. Kişiler listesinden birini seçin.' : 'Henüz sohbet yok. Size yazıldığında burada görünür.'}
          </li>
        )}
        {tab === 'people' && people.length === 0 && (
          <li className="px-2 py-4 text-sm text-muted-foreground">{query ? 'Eşleşen kişi yok.' : 'Başka hesap yok. Ayarlar sayfasındaki “Giriş hesapları” bölümünden kişi eklenir.'}</li>
        )}
      </ul>
      {notifications && (
        <Dialog title="Bildirimler" onClose={() => setNotifications(false)}>
          <PushSettings />
        </Dialog>
      )}
      {newGroup && <NewGroup onClose={() => setNewGroup(false)} onMade={() => setTab('chats')} />}
    </>
  );
}

function ChatItem({ chat, me, open }: { chat: Chat; me?: string; open: boolean }) {
  const { last } = chat;
  const preview = last && `${last.event || last.call || last.deletedAt ? '' : last.userId === me ? 'Siz: ' : chat.group ? `${last.name}: ` : ''}${messagePreview(last, me)}`;
  return (
    <li>
      <button
        type="button"
        onClick={() => useChatStore.getState().open(chat.id)}
        aria-current={open || undefined}
        className={`flex w-full items-center gap-3 rounded-lg px-2 py-2 text-left ${open ? 'bg-accent' : 'hover:bg-accent/60'}`}
      >
        <ChatAvatar chat={chat} me={me} />
        <span className="min-w-0 flex-1">
          <span className="flex items-baseline justify-between gap-2">
            <span className={`truncate ${chat.unread > 0 ? 'font-semibold' : 'font-medium'}`}>{chatName(chat, me)}</span>
            {last && <time className="shrink-0 text-xs text-muted-foreground" dateTime={last.sentAt}>{shortTime(last.sentAt)}</time>}
          </span>
          <span className="flex items-center justify-between gap-2">
            <span className={`truncate text-sm ${chat.unread > 0 ? '' : 'text-muted-foreground'}`}>
              {chat.call ? <span className="text-green-700 dark:text-green-400">{chat.call.state === 'ringing' ? 'Arama çalıyor' : 'Arama sürüyor'}</span> : preview}
            </span>
            {chat.unread > 0 && (
              <span className="min-w-5 shrink-0 rounded-full bg-red-500 px-1.5 text-center text-xs font-semibold leading-5 text-white" aria-label={`${chat.unread} okunmamış mesaj`}>
                {count(chat.unread)}
              </span>
            )}
          </span>
        </span>
      </button>
    </li>
  );
}

function PersonItem({ person: p, calls }: { person: ChatPerson; calls: boolean }) {
  const [busy, setBusy] = useState(false);
  /** Opens the conversation with this person, for writing or for a call. */
  const start = async (then?: (chat: Chat) => Promise<void>) => {
    setBusy(true);
    try {
      const chat = await startChat(p.id);
      useChatStore.getState().putChat(chat);
      useChatStore.getState().open(chat.id);
      await then?.(chat);
    } catch (error) {
      useAppStore.getState().addNotification({ type: 'warning', title: p.name, message: problemOf(error) });
    }
    setBusy(false);
  };
  return (
    <li className="flex items-center rounded-lg hover:bg-accent/60">
      <button type="button" onClick={() => void start()} disabled={busy} className="flex min-w-0 flex-1 items-center gap-3 px-2 py-2 text-left" aria-label={`${p.name}: yaz`}>
        <PersonAvatar id={p.id} name={p.name} online={p.online} />
        <span className="min-w-0">
          <span className="block truncate font-medium">{p.name}</span>
          <span className="block truncate text-xs text-muted-foreground">{p.guest ? `Yalnız toplantı · ${p.email}` : p.email}</span>
        </span>
      </button>
      {calls && (
        <>
          <button type="button" onClick={() => void start((c) => placeCall(c.id, false))} disabled={busy} className={ICON} aria-label={`${p.name}: sesli ara`} title="Sesli ara">
            <Phone className="h-4 w-4" />
          </button>
          <button type="button" onClick={() => void start((c) => placeCall(c.id, true))} disabled={busy} className={ICON} aria-label={`${p.name}: görüntülü ara`} title="Görüntülü ara">
            <Video className="h-4 w-4" />
          </button>
        </>
      )}
    </li>
  );
}

/** The name of the conversation, and calling. */
function Head({ chat, onBack }: { chat: Chat; onBack?: () => void }) {
  const me = useAppStore((s) => s.auth.user?.id);
  const calls = useChatStore((s) => !!s.overview?.calls);
  const secureUrl = useChatStore((s) => s.overview?.secureUrl ?? '');
  const elsewhere = useChatStore((s) => unreadCount(s) - chat.unread);
  const inCall = useAppStore((s) => !!s.meetingId && s.meetingCall?.chatId === chat.id);
  const [info, setInfo] = useState(false);
  const other = otherOf(chat, me);
  const about = other
    ? other.gone
      ? 'Hesabı silinmiş'
      : other.online
        ? 'Çevrim içi'
        : 'Çevrim dışı'
    : chat.members.map((m) => (m.id === me ? 'Siz' : m.name)).join(', ');
  const mayCall = calls && chat.members.some((m) => m.id !== me && !m.gone);

  return (
    <>
      <header className="flex shrink-0 items-center gap-3 border-b border-border px-4 py-2 compact:gap-2 compact:px-2">
        {onBack && (
          <button type="button" onClick={onBack} className={`${ICON} relative`} aria-label={elsewhere > 0 ? `Sohbetlere dön (${elsewhere} okunmamış mesaj)` : 'Sohbetlere dön'}>
            <ArrowLeft className="h-5 w-5" />
            {elsewhere > 0 && (
              <span className="absolute -right-0.5 -top-0.5 min-w-4 rounded-full bg-red-500 px-1 text-center text-[10px] font-semibold leading-4 text-white" aria-hidden="true">
                {count(elsewhere)}
              </span>
            )}
          </button>
        )}
        <ChatAvatar chat={chat} me={me} />
        <div className="min-w-0 flex-1">
          <h2 className="truncate font-semibold">{chatName(chat, me)}</h2>
          <p className="truncate text-sm text-muted-foreground">{about}</p>
        </div>
        {mayCall && !chat.call && (
          <>
            <button type="button" onClick={() => void placeCall(chat.id, false)} className={ICON} aria-label="Sesli ara" title="Sesli ara">
              <Phone className="h-5 w-5" />
            </button>
            <button type="button" onClick={() => void placeCall(chat.id, true)} className={ICON} aria-label="Görüntülü ara" title="Görüntülü ara">
              <Video className="h-5 w-5" />
            </button>
          </>
        )}
        {chat.group && (
          <button type="button" onClick={() => setInfo(true)} className={ICON} aria-label="Grup bilgileri" title="Grup bilgileri">
            <Info className="h-5 w-5" />
          </button>
        )}
      </header>
      {/* The window of a call has its own way back, and a call that rings here its own buttons. */}
      {chat.call && !inCall && !chat.call.rings && (
        <div className="flex shrink-0 items-center justify-between gap-3 border-b border-border bg-green-50 px-4 py-2 text-sm dark:bg-green-950/40">
          <span>
            {chat.call.video ? 'Görüntülü arama' : 'Sesli arama'} {chat.call.state === 'ringing' ? 'çalıyor' : 'sürüyor'}
          </span>
          <button type="button" onClick={() => void placeCall(chat.id, chat.call!.video)} className={PRIMARY.replace('px-4 py-2', 'px-3 py-1.5')}>
            Katıl
          </button>
        </div>
      )}
      {mayCall && !devicesAllowed() && (
        <p className="flex shrink-0 items-start gap-2 border-b border-border bg-yellow-100 px-4 py-2 text-sm dark:bg-yellow-950/50">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-yellow-600 dark:text-yellow-400" />
          <span>
            Bu adreste aramalarda sizi duyamazlar: şifreli (https) olmadığı için tarayıcı mikrofonu ve kamerayı açmıyor.{' '}
            {secureUrl && (
              <a href={secureUrl} className="font-medium underline">
                Güvenli adresi aç
              </a>
            )}
          </span>
        </p>
      )}
      {info && <GroupInfo chat={chat} onClose={() => setInfo(false)} />}
    </>
  );
}

/** Offers to tell of calls and messages when nobody looks at the panel, until somebody has decided. */
function AskForNotifications({ onSettings }: { onSettings: () => void }) {
  const closed = useChatStore((s) => !!s.overview?.pushKey); // the server reaches this device without the panel
  const on = usePushStore((s) => !!s.device);
  const place = usePushPlace();
  const [undecided, setUndecided] = useState(false);
  const look = () => setUndecided(window.isSecureContext && typeof Notification !== 'undefined' && Notification.permission === 'default');
  useEffect(look, [on]);
  if (closed ? on || !(place === 'install' || (place === 'yes' && undecided)) : !undecided) return null;
  return (
    <button type="button" onClick={closed ? onSettings : () => void Notification.requestPermission().then(look)} className="flex w-full items-center gap-2 rounded-lg border border-border px-3 py-2 text-left text-sm hover:bg-accent">
      <BellRing className="h-4 w-4 shrink-0" />
      {closed ? 'Panel kapalıyken de haber ver' : 'Panel arkadayken de haber ver'}
    </button>
  );
}
