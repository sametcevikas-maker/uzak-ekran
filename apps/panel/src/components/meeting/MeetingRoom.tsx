'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { ConnectionState, Track, type Participant, type Room } from 'livekit-client';
import {
  Aperture,
  Check,
  Circle,
  Hand,
  Link2,
  Loader2,
  Maximize2,
  MessageSquare,
  Mic,
  MicOff,
  Minimize2,
  Monitor,
  MonitorUp,
  MonitorX,
  PhoneOff,
  Settings,
  Smile,
  Square,
  Users,
  Video,
  VideoOff,
  Volume2,
  type LucideIcon,
} from 'lucide-react';
import { Conversation } from '@/components/chat/Conversation';
import { ChatAvatar } from '@/components/chat/parts';
import { ChatPanel, Head, PeoplePanel } from '@/components/meeting/SidePanels';
import { computerOf, SharedComputer } from '@/components/meeting/SharedComputer';
import { DeviceChoice, isMirrored, Picture, Sound, type DeviceKind } from '@/components/meeting/media';
import { aboutOf, handOf, nameOf, pictureOf, Tile, type Source } from '@/components/meeting/Tile';
import { COMPACT_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { REACTIONS, useMeetingChat, useReactions, useRoomChanges, useScreenOn } from '@/hooks/useMeetingRoom';
import { useGuests, type GuestList } from '@/hooks/useGuests';
import { useMeetingRecording } from '@/hooks/useMeetingRecording';
import { useRoomCamera } from '@/hooks/useRoomCamera';
import { useComputerControl, useComputerShare, type ComputerShare } from '@/hooks/useSharedComputer';
import { blurSupported } from '@/lib/backgroundBlur';
import { chatName, endCall, type Chat } from '@/lib/chat';
import { isMeshOnly } from '@/lib/computers';
import { copyText } from '@/lib/enrollment';
import { deviceProblem, devicesAllowed, endMeeting, gridColumns, meetingLink, raiseHand, screenShareAllowed, visiblePeople } from '@/lib/meetings';
import { ring } from '@/lib/ringtone';
import { mayUseComputers, useAppStore } from '@/store';
import { chatOf, useChatStore } from '@/store/chat';
import type { Computer } from '@/types';

/** Tiles on the screen at once; the others are heard, and listed. */
const MAX_TILES = 16;
const MAX_TILES_COMPACT = 6;

type Panel = 'chat' | 'people' | null;
type Menu = 'share' | 'reactions' | 'devices' | 'leave' | null;

/**
 * A meeting this person is in. `small`: a window in the corner, next to the
 * rest of the panel. `chatId`: it is a call in this conversation, which then
 * takes the place of the meeting's own chat. `unheard`: this person came in
 * without a microphone and has not been told yet. `guest`: the user id of
 * somebody without an account, who sees the meeting and nothing of the panel.
 */
export function MeetingRoom({
  id,
  room,
  name,
  title,
  chatId,
  guest,
  unheard,
  small,
  onSmall,
  onLeave,
}: {
  id: string;
  room: Room;
  name: string;
  title: string;
  chatId?: string;
  guest?: string;
  unheard: boolean;
  small: boolean;
  onSmall?: (small: boolean) => void;
  onLeave: () => void;
}) {
  useRoomChanges(room);
  useScreenOn();
  const compact = useMediaQuery(COMPACT_QUERY);
  const account = useAppStore((s) => s.auth.user?.id);
  const myId = guest ?? account;
  const meetingsUrl = useAppStore((s) => s.meetingList?.secureUrl);
  const chatUrl = useChatStore((s) => s.overview?.secureUrl);
  const secureUrl = meetingsUrl || chatUrl || '';
  const setPrefs = useAppStore((s) => s.setMeetingPrefs);
  const addNotification = useAppStore((s) => s.addNotification);
  const talk = useChatStore((s) => chatOf(s, chatId ?? null));
  const chat = useMeetingChat(room, chatId ? null : id, name);
  const reactions = useReactions(room);
  const [panel, setPanel] = useState<Panel>(null);
  const [menu, setMenu] = useState<Menu>(null);
  const [pinned, setPinned] = useState<{ identity: string; source: Source } | null>(null);
  const [read, setRead] = useState(0);

  const me = room.localParticipant;
  const others = Array.from(room.remoteParticipants.values()).sort((a, b) => (a.joinedAt?.getTime() ?? 0) - (b.joinedAt?.getTime() ?? 0));
  const people: Participant[] = [me, ...others];
  const isHost = aboutOf(me).host;
  const handUp = !!handOf(me);
  const guests = useGuests(isHost && !chatId ? id : null, room);
  const camera = useRoomCamera(room);

  // One of this person's computers, and whether they see it here too.
  const share = useComputerShare(room);
  const [preview, setPreview] = useState(true);
  // A phone's keyboard leaves room for little more than the computer's picture.
  const [typing, setTyping] = useState(false);
  const computers = useAppStore((s) => s.computers);
  const online = useAppStore(mayUseComputers) && !guest ? computers.filter((c) => c.online && !isMeshOnly(c) && !c.shared) : [];
  const sharingScreen = me.isScreenShareEnabled && !share.computer;

  const shares = [...others, ...(share.live && preview ? [me] : [])].filter((p) => pictureOf(p, Track.Source.ScreenShare));
  const newest = shares[shares.length - 1]?.identity;
  // A screen that somebody starts to share is what everybody should look at.
  useEffect(() => {
    if (newest) setPinned(null);
  }, [newest]);
  const pinnedPerson = pinned && people.find((p) => p.identity === pinned.identity);
  const pinHolds = pinnedPerson && (pinned.source === Track.Source.Camera || pictureOf(pinnedPerson, pinned.source));
  const main = pinHolds
    ? { participant: pinnedPerson, source: pinned.source }
    : newest
      ? { participant: shares[shares.length - 1], source: Track.Source.ScreenShare as Source }
      : null;

  // To a guest a shared computer is a screen like any other: they cannot ask to use it.
  const mainComputer = !guest && main?.source === Track.Source.ScreenShare && computerOf(main.participant) !== null ? main.participant : null;
  const theirs = mainComputer && !mainComputer.isLocal ? mainComputer : shares.filter((p) => !p.isLocal && computerOf(p) !== null).pop();
  const theirControl = useComputerControl(room, guest ? '' : theirs?.identity ?? '');

  // What was there on arrival is not news, nor what came while the chat was open.
  const lastId = chat.messages[chat.messages.length - 1]?.id ?? 0;
  const chatOpen = panel === 'chat' && !small;
  useEffect(() => {
    if (chatOpen) setRead(lastId);
  }, [chatOpen, lastId]);
  const seen = chat.arrival === null ? Infinity : Math.max(read, chat.arrival);
  const news = talk ? talk.unread : chat.messages.filter((m) => m.id > seen && m.userId !== myId).length;
  const unread = chatOpen ? 0 : news;

  const mayRecord = isHost || !!chatId; // a call is of all who are in it
  const recording = useMeetingRecording(room, id, mayRecord);

  const failed = (title: string, error: unknown, message = error instanceof Error ? error.message : 'Bilinmeyen hata.') =>
    addNotification({ type: 'warning', title, message });

  // How somebody comes into the next meeting; a call does not ask.
  const remember = (prefs: { microphone?: boolean; camera?: boolean }) => !chatId && setPrefs(prefs);
  const toggleMicrophone = async () => {
    const on = !me.isMicrophoneEnabled;
    remember({ microphone: on });
    await me.setMicrophoneEnabled(on).catch((e: unknown) => failed('Mikrofon', e, deviceProblem(e, 'Mikrofon')));
  };
  const toggleCamera = async () => {
    const on = !me.isCameraEnabled;
    remember({ camera: on });
    await camera.turn(on).catch((e: unknown) => failed('Kamera', e, deviceProblem(e, 'Kamera')));
  };
  const stopSharing = () => (share.computer ? share.stop() : void shareScreen(false));
  const shareComputer = (computer: Computer) => {
    setMenu(null);
    setPreview(true);
    void share.start(computer);
  };
  const shareScreen = async (on: boolean) => {
    setMenu(null);
    // Sharing the computer's sound would send the others' voices back to them,
    // unless the browser can leave this page's own sound out.
    const ownSoundLeftOut = 'restrictOwnAudio' in navigator.mediaDevices.getSupportedConstraints();
    const sound = { echoCancellation: false, noiseSuppression: false, autoGainControl: false };
    try {
      await me.setScreenShareEnabled(on, {
        audio: ownSoundLeftOut ? { ...sound, ...{ restrictOwnAudio: true } } : sound,
        systemAudio: ownSoundLeftOut ? 'include' : 'exclude',
        selfBrowserSurface: 'include', // a remote computer open in this panel is worth showing
        surfaceSwitching: 'include',
        contentHint: 'detail',
      });
    } catch (error) {
      // Closing the browser's own window for choosing a screen is no error.
      if (!(error instanceof Error && error.name === 'NotAllowedError')) failed('Ekran paylaşılamadı', error);
    }
  };
  const toggleHand = () => raiseHand(id, !handUp).catch((e: unknown) => failed('El kaldırılamadı', e));

  const chooseDevice = async (kind: DeviceKind, device: string) => {
    setPrefs(kind === 'audioinput' ? { microphoneId: device } : kind === 'videoinput' ? { cameraId: device } : { speakerId: device });
    await room.switchActiveDevice(kind, device).catch((e: unknown) => failed('Aygıt değiştirilemedi', e));
  };

  const endForAll = async () => {
    try {
      await (chatId ? endCall(chatId) : endMeeting(id));
      onLeave();
    } catch (error) {
      failed(chatId ? 'Arama bitirilemedi' : 'Toplantı bitirilemedi', error);
    }
  };

  const sounds = others.flatMap((p) =>
    p.getTrackPublications().flatMap((pub) => (pub.kind === Track.Kind.Audio && pub.track ? [<Sound key={pub.trackSid} track={pub.track} />] : [])),
  );
  const reconnecting = room.state !== ConnectionState.Connected && room.state !== ConnectionState.Disconnected;
  const mayUseDevices = devicesAllowed();

  // Nobody has answered yet; or the only other one has, and is on the way.
  const ringing = talk?.call?.meeting === id && talk.call.state === 'ringing';
  const calling = !!talk && others.length === 0 && (ringing || !talk.group);
  useEffect(() => {
    if (ringing) return ring('outgoing');
  }, [ringing]);

  if (small) {
    const speaker = others.filter((p) => p.lastSpokeAt).sort((a, b) => b.lastSpokeAt!.getTime() - a.lastSpokeAt!.getTime())[0];
    const shown = main ?? { participant: speaker ?? others[0] ?? me, source: Track.Source.Camera as Source };
    return (
      <div className="cursor-move p-1.5">
        {sounds}
        <div className="relative aspect-video">
          {recording.on && (
            <span className="absolute left-2 top-2 z-10 rounded bg-black/70 px-1.5 py-0.5 text-xs text-white">
              <RecordingMark />
            </span>
          )}
          {calling ? <Calling chat={talk} ringing={ringing} me={me} userId={myId} small /> : <Tile participant={shown.participant} source={shown.source} emoji={reactions.shown[shown.participant.identity]} />}
        </div>
        <ShareNews share={share} people={people} small />
        <GuestNews guests={guests} small />
        <div className="mt-1.5 flex items-center justify-center gap-2 compact:gap-1">
          {mayUseDevices && (
            <SmallButton label={me.isMicrophoneEnabled ? 'Mikrofonu kapat' : 'Mikrofonu aç'} icon={me.isMicrophoneEnabled ? Mic : MicOff} off={!me.isMicrophoneEnabled} onClick={() => void toggleMicrophone()} />
          )}
          {(sharingScreen || share.computer) && <SmallButton label="Paylaşımı durdur" icon={MonitorX} off onClick={stopSharing} />}
          <SmallButton label={chatId ? 'Aramayı büyüt' : 'Toplantıyı büyüt'} icon={Maximize2} badge={unread} onClick={() => onSmall?.(false)} />
          <SmallButton label="Ayrıl" icon={PhoneOff} off onClick={onLeave} />
        </div>
      </div>
    );
  }

  const openPanel = (which: Panel) => {
    setPanel(panel === which ? null : which);
    setMenu(null);
  };
  const openMenu = (which: Menu) => setMenu(menu === which ? null : which);
  const hands = people.filter(handOf).length;
  const direct = !!talk && !talk.group; // over as soon as one of the two leaves

  return (
    <div className="flex h-full flex-col">
      {sounds}
      <header className={`flex shrink-0 items-center gap-2 px-4 py-2 compact:px-2 ${typing ? 'hidden' : ''}`}>
        <div className="min-w-0 flex-1">
          <h2 className="truncate font-medium">{title}</h2>
          <p className="text-sm text-muted-foreground">
            <Clock since={room.localParticipant.joinedAt} /> · {people.length} kişi
            {recording.on && (
              <span className="text-foreground">
                {' · '}
                <RecordingMark />
              </span>
            )}
          </p>
        </div>
        {mayRecord && !calling && (
          <button
            type="button"
            onClick={() => void recording.toggle()}
            disabled={recording.busy}
            className="inline-flex shrink-0 items-center gap-2 rounded-lg px-3 py-2 text-sm hover:bg-accent disabled:opacity-60"
            title={recording.on ? 'Kaydı durdur' : `${chatId ? 'Aramayı' : 'Toplantıyı'} kaydet; içeridekiler bunu görür`}
            aria-label={recording.on ? 'Kaydı durdur' : 'Kaydet'}
          >
            {recording.busy ? (
              <Loader2 className="h-5 w-5 animate-spin" />
            ) : recording.on ? (
              <Square className="h-5 w-5 fill-red-500 text-red-500" />
            ) : (
              <Circle className="h-5 w-5 fill-red-500 text-red-500" />
            )}
            {!compact && (recording.on ? 'Kaydı durdur' : 'Kaydet')}
          </button>
        )}
        {!chatId && !guest && <CopyLink link={meetingLink(id, secureUrl)} compact={compact} />}
        {onSmall && (
          <button
            type="button"
            onClick={() => onSmall(true)}
            className="inline-flex items-center gap-2 rounded-lg px-3 py-2 text-sm hover:bg-accent"
            title={`${chatId ? 'Arama' : 'Toplantı'} köşede sürerken panelin geri kalanını kullanın`}
            aria-label="Küçült"
          >
            <Minimize2 className="h-5 w-5" />
            {!compact && 'Küçült'}
          </button>
        )}
      </header>

      {reconnecting && (
        <Banner>
          <Loader2 className="h-4 w-4 animate-spin" /> Bağlantı koptu, yeniden bağlanılıyor…
        </Banner>
      )}
      {!room.canPlaybackAudio && others.length > 0 && (
        <Banner>
          Tarayıcı sesi durdurdu.
          <BannerButton onClick={() => void room.startAudio()}>
            <Volume2 className="h-4 w-4" /> Sesi aç
          </BannerButton>
        </Banner>
      )}
      {!mayUseDevices ? (
        <Banner>
          Sizi duymuyorlar: bu adres şifreli (https) değil.
          {secureUrl && (
            <a href={chatId ? secureUrl : meetingLink(id, secureUrl)} className="rounded-md bg-black/20 px-2 py-1 font-medium hover:bg-black/30">
              Güvenli adresi aç
            </a>
          )}
        </Banner>
      ) : (
        unheard &&
        !me.isMicrophoneEnabled && (
          <Banner>
            Mikrofonunuz kapalı, sizi duymuyorlar.
            <BannerButton onClick={() => void toggleMicrophone()}>
              <Mic className="h-4 w-4" /> Mikrofonu aç
            </BannerButton>
          </Banner>
        )
      )}
      {recording.news && (
        <Banner>
          Bu {chatId ? 'arama' : 'toplantı'} kaydediliyor. Söyledikleriniz, görüntünüz ve paylaştıklarınız kayda girer.
          <BannerButton onClick={recording.dismiss}>Tamam</BannerButton>
        </Banner>
      )}
      {sharingScreen && (
        <Banner>
          Ekranınızı paylaşıyorsunuz.
          <BannerButton onClick={stopSharing}>Durdur</BannerButton>
        </Banner>
      )}
      {share.computer && (
        <Banner>
          {share.live ? `${share.computer.name} bilgisayarını paylaşıyorsunuz.` : `${share.computer.name} bilgisayarına bağlanılıyor…`}
          {share.live && !preview && <BannerButton onClick={() => setPreview(true)}>Burada göster</BannerButton>}
          <BannerButton onClick={stopSharing}>Durdur</BannerButton>
        </Banner>
      )}
      <ShareNews share={share} people={people} />
      <GuestNews guests={guests} onAll={() => setPanel('people')} />

      <div className="relative flex min-h-0 flex-1 gap-2 px-2">
        {calling ? (
          <Calling chat={talk} ringing={ringing} me={me} userId={myId} />
        ) : (
          <Stage
            main={main}
            large={
              mainComputer && (
                <SharedComputer
                  key={mainComputer.identity}
                  participant={mainComputer}
                  people={people}
                  control={mainComputer.isLocal ? share.control : theirControl}
                  share={mainComputer.isLocal ? share : undefined}
                  typing={typing}
                  onTyping={setTyping}
                  onHide={mainComputer.isLocal ? () => setPreview(false) : undefined}
                  pinned={!!pinHolds}
                  onPin={!mainComputer.isLocal ? () => setPinned(pinHolds ? null : { identity: mainComputer.identity, source: Track.Source.ScreenShare }) : undefined}
                />
              )
            }
            people={typing ? [] : people}
            limit={compact ? MAX_TILES_COMPACT : MAX_TILES}
            compact={compact}
            reactions={reactions.shown}
            pinned={pinHolds ? pinned : null}
            onPin={setPinned}
            onMore={() => setPanel('people')}
          />
        )}
        {panel && (
          <aside className="flex w-80 shrink-0 flex-col rounded-xl border border-border bg-card compact:absolute compact:inset-0 compact:z-10 compact:w-auto compact:rounded-none compact:border-0">
            {panel === 'chat' && talk ? (
              <>
                <Head title="Sohbet" onClose={() => setPanel(null)} />
                <Conversation chat={talk} />
              </>
            ) : panel === 'chat' ? (
              <ChatPanel messages={chat.messages} error={chat.error} me={myId} guest={!!guest} onSend={chat.send} onClose={() => setPanel(null)} />
            ) : (
              <PeoplePanel
                id={id}
                people={people}
                canManage={isHost}
                guest={!!guest}
                access={isHost && !chatId ? { list: guests, title, secureUrl } : undefined}
                onClose={() => setPanel(null)}
              />
            )}
          </aside>
        )}
      </div>

      <footer className={`relative flex shrink-0 items-center justify-center gap-2 px-2 py-3 compact:gap-1 compact:py-2 ${typing ? 'hidden' : ''}`}>
        {menu && <div className="fixed inset-0 z-10" onClick={() => setMenu(null)} aria-hidden="true" />}
        {menu === 'share' && (
          <Popup>
            <div className="flex max-h-[60vh] w-72 max-w-full flex-col gap-1 overflow-y-auto">
              {screenShareAllowed() && (
                <button type="button" onClick={() => void shareScreen(true)} className="flex items-center gap-3 rounded-lg px-3 py-2 text-left hover:bg-accent">
                  <MonitorUp className="h-5 w-5 shrink-0" /> Bu cihazın ekranı, bir pencere ya da sekme
                </button>
              )}
              <p className="px-3 pt-2 text-sm text-muted-foreground">Bilgisayarlarınızdan biri (izin verdiğiniz kişi kullanabilir)</p>
              {online.map((computer) => (
                <button key={computer.id} type="button" onClick={() => shareComputer(computer)} className="flex items-center gap-3 rounded-lg px-3 py-2 text-left hover:bg-accent">
                  <Monitor className="h-5 w-5 shrink-0" /> <span className="truncate">{computer.name}</span>
                </button>
              ))}
            </div>
          </Popup>
        )}
        {menu === 'reactions' && (
          <Popup>
            <div className="flex gap-1">
              {REACTIONS.map((emoji) => (
                <button
                  key={emoji}
                  type="button"
                  onClick={() => {
                    reactions.react(emoji);
                    setMenu(null);
                  }}
                  className="rounded-lg p-2 text-2xl hover:bg-accent"
                  aria-label={`Tepki: ${emoji}`}
                >
                  {emoji}
                </button>
              ))}
            </div>
          </Popup>
        )}
        {menu === 'devices' && (
          <Popup>
            <div className="w-72 p-2">
              <DeviceChoice
                chosen={{
                  audioinput: room.getActiveDevice('audioinput'),
                  videoinput: room.getActiveDevice('videoinput'),
                  audiooutput: room.getActiveDevice('audiooutput'),
                }}
                onChoose={(kind, device) => void chooseDevice(kind, device)}
                refresh={`${me.isMicrophoneEnabled} ${me.isCameraEnabled}`}
              />
            </div>
          </Popup>
        )}
        {menu === 'leave' && (
          <Popup>
            <div className="flex flex-col gap-1">
              <button type="button" onClick={onLeave} className="rounded-lg px-4 py-2 text-left hover:bg-accent">
                Yalnız ben ayrılayım
              </button>
              <button type="button" onClick={() => void endForAll()} className="rounded-lg px-4 py-2 text-left text-red-400 hover:bg-accent">
                {chatId ? 'Aramayı' : 'Toplantıyı'} herkes için bitir
              </button>
            </div>
          </Popup>
        )}

        {mayUseDevices && (
          <>
            <BarButton label={me.isMicrophoneEnabled ? 'Mikrofonu kapat' : 'Mikrofonu aç'} icon={me.isMicrophoneEnabled ? Mic : MicOff} off={!me.isMicrophoneEnabled} onClick={() => void toggleMicrophone()} />
            <BarButton label={me.isCameraEnabled ? 'Kamerayı kapat' : 'Kamerayı aç'} icon={me.isCameraEnabled ? Video : VideoOff} off={!me.isCameraEnabled} onClick={() => void toggleCamera()} />
            {blurSupported() && (
              <BarButton
                label={camera.blur ? 'Arka planı netleştir' : 'Arka planı bulanıklaştır'}
                icon={camera.busy ? Loader2 : Aperture}
                spin={camera.busy}
                on={camera.blur}
                onClick={() => void camera.chooseBlur(!camera.blur)}
              />
            )}
          </>
        )}
        {sharingScreen || share.computer ? (
          <BarButton label="Paylaşımı durdur" icon={MonitorX} on onClick={stopSharing} />
        ) : (
          (screenShareAllowed() || online.length > 0) && (
            <BarButton label="Ekran paylaş" icon={MonitorUp} on={menu === 'share'} onClick={online.length > 0 ? () => openMenu('share') : () => void shareScreen(true)} />
          )
        )}
        <BarButton label={handUp ? 'Elini indir' : 'El kaldır'} icon={Hand} on={handUp} onClick={() => void toggleHand()} />
        {!guest && <BarButton label="Tepki gönder" icon={Smile} on={menu === 'reactions'} onClick={() => openMenu('reactions')} />}
        <BarButton label="Yazışma" icon={MessageSquare} on={panel === 'chat'} badge={unread} onClick={() => openPanel('chat')} />
        <BarButton label="Katılanlar" icon={Users} on={panel === 'people'} badge={hands + (guests.guests?.waiting.length ?? 0)} onClick={() => openPanel('people')} />
        {mayUseDevices && !compact && <BarButton label="Kamera, mikrofon ve hoparlör seç" icon={Settings} on={menu === 'devices'} onClick={() => openMenu('devices')} />}
        <BarButton label={direct ? 'Aramayı bitir' : 'Ayrıl'} icon={PhoneOff} off onClick={isHost && !direct && !ringing ? () => openMenu('leave') : onLeave} />
      </footer>
    </div>
  );
}

const RecordingMark = () => (
  <span role="status" className="inline-flex items-center gap-1 whitespace-nowrap">
    <span className="h-2 w-2 animate-pulse rounded-full bg-red-500" aria-hidden="true" /> Kaydediliyor
  </span>
);

/** While nobody else is there: who is called, and one's own camera. */
function Calling({ chat, ringing, me, userId, small }: { chat: Chat; ringing: boolean; me: Participant; userId?: string; small?: boolean }) {
  const camera = pictureOf(me, Track.Source.Camera);
  return (
    <div className="relative flex h-full min-w-0 flex-1 flex-col items-center justify-center gap-4 overflow-hidden rounded-xl bg-card p-2 text-center">
      <span className="animate-pulse">
        <ChatAvatar chat={chat} me={userId} size={small ? 'normal' : 'large'} presence={false} />
      </span>
      <div className="max-w-full">
        <p className={`truncate font-semibold ${small ? '' : 'text-2xl'}`}>{chatName(chat, userId)}</p>
        <p role="status" className="text-muted-foreground">
          {ringing ? 'Çalıyor…' : 'Bağlanıyor…'}
        </p>
      </div>
      {camera && !small && (
        <div className="absolute bottom-3 right-3 aspect-video w-48 overflow-hidden rounded-lg border border-border compact:w-36">
          <Picture track={camera} mirrored={isMirrored(camera)} />
        </div>
      )}
    </div>
  );
}

/** The pictures: everybody the same size, or one large and the others beside it. */
function Stage({
  main,
  large,
  people,
  limit,
  compact,
  reactions,
  pinned,
  onPin,
  onMore,
}: {
  main: { participant: Participant; source: Source } | null;
  /** Shown for `main` in place of its plain tile. */
  large: React.ReactNode;
  people: Participant[];
  limit: number;
  compact: boolean;
  reactions: ReturnType<typeof useReactions>['shown'];
  pinned: { identity: string; source: Source } | null;
  onPin: (pin: { identity: string; source: Source } | null) => void;
  onMore: () => void;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ width: 1280, height: 720 });
  const measure = useCallback(() => {
    const element = box.current;
    if (element && element.clientWidth > 0) setSize({ width: element.clientWidth, height: element.clientHeight });
  }, []);
  useEffect(() => {
    measure();
    const observer = new ResizeObserver(measure);
    if (box.current) observer.observe(box.current);
    return () => observer.disconnect();
  }, [measure]);

  const isMain = (p: Participant) => main?.source === Track.Source.Camera && main.participant.identity === p.identity;
  const beside = people.filter((p) => !isMain(p));
  const shown = visiblePeople(beside, limit);
  const more = beside.length - shown.length;
  const tile = (p: Participant) => (
    <Tile
      participant={p}
      emoji={reactions[p.identity]}
      onPin={people.length > 1 ? () => onPin({ identity: p.identity, source: Track.Source.Camera }) : undefined}
    />
  );
  const rest = more > 0 && (
    <button type="button" onClick={onMore} className="absolute bottom-2 right-2 rounded-md bg-black/60 px-2 py-1 text-sm text-white hover:bg-black/80">
      +{more} kişi daha
    </button>
  );

  if (main) {
    const sideways = !compact || size.width > size.height;
    return (
      <div ref={box} className={`relative flex min-w-0 flex-1 gap-2 ${sideways ? '' : 'flex-col'}`}>
        <div className="min-h-0 min-w-0 flex-1">
          {large || (
            <Tile
              participant={main.participant}
              source={main.source}
              emoji={reactions[main.participant.identity]}
              pinned={!!pinned}
              onPin={() => onPin(pinned ? null : { identity: main.participant.identity, source: main.source })}
            />
          )}
        </div>
        {shown.length > 0 && (
          <div className={`flex shrink-0 gap-2 overflow-auto scrollbar-hide ${sideways ? 'w-52 flex-col compact:w-36' : 'h-24'}`}>
            {shown.map((p) => (
              <div key={p.identity} className={`aspect-video shrink-0 p-0.5 ${sideways ? 'w-full' : 'h-full'}`}>
                {tile(p)}
              </div>
            ))}
          </div>
        )}
        {rest}
      </div>
    );
  }

  const columns = gridColumns(shown.length, size.width, size.height);
  return (
    <div ref={box} className="relative min-w-0 flex-1">
      <div className="grid h-full gap-2 p-0.5" style={{ gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))`, gridAutoRows: 'minmax(0, 1fr)' }}>
        {shown.map((p) => (
          <div key={p.identity} className="min-h-0 min-w-0">
            {tile(p)}
          </div>
        ))}
      </div>
      {rest}
    </div>
  );
}

function BarButton({ label, icon: Icon, on, off, spin, badge = 0, onClick }: { label: string; icon: LucideIcon; on?: boolean; off?: boolean; spin?: boolean; badge?: number; onClick: () => void }) {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-label={badge > 0 ? `${label} (${badge})` : label}
      title={label}
      className={`relative z-20 flex h-12 w-12 shrink items-center justify-center rounded-full transition-colors compact:h-11 compact:w-11 compact:min-w-9 ${
        off ? 'bg-red-600 text-white hover:bg-red-700' : on ? 'bg-primary text-primary-foreground' : 'bg-secondary hover:bg-secondary/70'
      }`}
    >
      <Icon className={`h-5 w-5 ${spin ? 'animate-spin' : ''}`} />
      {badge > 0 && <Badge count={badge} />}
    </button>
  );
}

function SmallButton({ label, icon: Icon, off, badge = 0, onClick }: { label: string; icon: LucideIcon; off?: boolean; badge?: number; onClick: () => void }) {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-label={badge > 0 ? `${label} (${badge} yeni mesaj)` : label}
      title={label}
      className={`relative flex h-9 w-9 cursor-pointer items-center justify-center rounded-full ${off ? 'bg-red-600 text-white hover:bg-red-700' : 'bg-secondary hover:bg-secondary/70'}`}
    >
      <Icon className="h-4 w-4" />
      {badge > 0 && <Badge count={badge} />}
    </button>
  );
}

const Badge = ({ count }: { count: number }) => (
  <span className="absolute -right-1 -top-1 min-w-5 rounded-full bg-red-500 px-1 text-center text-xs font-semibold leading-5 text-white" aria-hidden="true">
    {count}
  </span>
);

const Popup = ({ children }: { children: React.ReactNode }) => (
  <div className="absolute bottom-full left-1/2 z-20 mb-1 max-w-[calc(100vw-1rem)] -translate-x-1/2 rounded-xl border border-border bg-popover p-2 text-popover-foreground shadow-2xl">{children}</div>
);

const Banner = ({ children }: { children: React.ReactNode }) => (
  <div role="status" className="mx-2 mb-2 flex shrink-0 items-center justify-center gap-3 rounded-lg bg-yellow-400 px-3 py-1.5 text-sm text-black">
    {children}
  </div>
);

const BannerButton = ({ onClick, children }: { onClick: () => void; children: React.ReactNode }) => (
  <button type="button" onClick={onClick} className="inline-flex shrink-0 items-center gap-1 rounded-md bg-black/20 px-2 py-1 font-medium hover:bg-black/30">
    {children}
  </button>
);

/** To whoever shares a computer: who uses it now, and who would like to. */
function ShareNews({ share, people, small }: { share: ComputerShare; people: Participant[]; small?: boolean }) {
  const { controller } = share.control;
  const user = people.find((p) => p.identity === controller);
  const nameFor = (identity: string) => {
    const person = people.find((p) => p.identity === identity);
    return person ? nameOf(person) : 'Biri';
  };
  const Row = small ? SmallNews : Banner;
  return (
    <>
      {user && !user.isLocal && (
        <Row>
          <span className="min-w-0">{nameOf(user)} bilgisayarınızı kullanıyor.</span>
          <BannerButton onClick={() => share.give(null)}>Kontrolü geri al</BannerButton>
        </Row>
      )}
      {share.requests.map((identity) => (
        <Row key={identity}>
          <span className="min-w-0">{nameFor(identity)}, {share.computer?.name} bilgisayarının fare ve klavyesini kullanmak istiyor.</span>
          <BannerButton onClick={() => share.give(identity)}>İzin ver</BannerButton>
          <BannerButton onClick={() => share.refuse(identity)}>Reddet</BannerButton>
        </Row>
      ))}
    </>
  );
}

/** To whoever runs the meeting: a guest is at the door. */
function GuestNews({ guests, small, onAll }: { guests: GuestList; small?: boolean; onAll?: () => void }) {
  const [first, ...others] = guests.guests?.waiting ?? [];
  if (!first) return null;
  const Row = small ? SmallNews : Banner;
  return (
    <Row>
      <span className="min-w-0">{first.name} toplantıya girmek istiyor.</span>
      <BannerButton onClick={() => void guests.answer(first.id, true)}>İçeri al</BannerButton>
      <BannerButton onClick={() => void guests.answer(first.id, false)}>Geri çevir</BannerButton>
      {others.length > 0 && (onAll ? <BannerButton onClick={onAll}>{others.length} kişi daha bekliyor</BannerButton> : <span>{others.length} kişi daha bekliyor</span>)}
    </Row>
  );
}

const SmallNews = ({ children }: { children: React.ReactNode }) => (
  <div role="status" className="mt-1.5 flex flex-wrap items-center gap-1.5 rounded-lg bg-yellow-400 p-2 text-xs text-black">
    {children}
  </div>
);

function CopyLink({ link, compact }: { link: string; compact: boolean }) {
  const [state, setState] = useState<'idle' | 'copied' | 'failed'>('idle');
  const copy = async () => {
    setState((await copyText(link)) ? 'copied' : 'failed');
    setTimeout(() => setState('idle'), 4000);
  };
  return (
    <button type="button" onClick={copy} className="inline-flex min-w-0 items-center gap-2 rounded-lg px-3 py-2 text-sm hover:bg-accent" title={link} aria-label="Toplantı linkini kopyala">
      {state === 'copied' ? <Check className="h-5 w-5 shrink-0" /> : <Link2 className="h-5 w-5 shrink-0" />}
      {state === 'failed' ? <span className="select-all truncate">{link}</span> : !compact && (state === 'copied' ? 'Kopyalandı' : 'Linki kopyala')}
    </button>
  );
}

/** How long this person has been in. */
function Clock({ since }: { since?: Date }) {
  const start = useRef(since?.getTime() || Date.now());
  const [now, setNow] = useState(Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  const seconds = Math.max(0, Math.floor((now - start.current) / 1000));
  const two = (n: number) => String(n).padStart(2, '0');
  const hours = Math.floor(seconds / 3600);
  return (
    <span className="tabular-nums">
      {hours > 0 && `${hours}:`}
      {two(Math.floor(seconds / 60) % 60)}:{two(seconds % 60)}
    </span>
  );
}
