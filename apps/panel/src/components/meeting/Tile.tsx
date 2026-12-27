'use client';

import { ConnectionQuality, Track, type Participant } from 'livekit-client';
import { Hand, MicOff, Pin, WifiOff } from 'lucide-react';
import { isMirrored, Picture } from '@/components/meeting/media';
import { initials, personColor } from '@/lib/meetings';

/** What the control plane says about a participant (metadata of its token). */
export interface About {
  host: boolean;
  /** An account for meetings only, or none at all. */
  guest: boolean;
  /** No account: they came in with a link. */
  link: boolean;
}

export function aboutOf(participant: Participant): About {
  try {
    const about = JSON.parse(participant.metadata || '{}') as Partial<About>;
    return { host: !!about.host, guest: !!about.guest, link: !!about.link };
  } catch {
    return { host: false, guest: false, link: false };
  }
}

export const nameOf = (participant: Participant) => participant.name || 'Adsız';

/** The account of a participant; one account can be in with several devices. */
export const userOf = (participant: Participant) => participant.identity.split(':')[0];

/** When the hand went up, or '' while it is down. */
export const handOf = (participant: Participant) => participant.attributes.hand ?? '';

/** The picture a source sends now, if it does. */
export function pictureOf(participant: Participant, source: Track.Source) {
  const publication = participant.getTrackPublication(source);
  return publication && !publication.isMuted ? publication.track : undefined;
}

export type Source = Track.Source.Camera | Track.Source.ScreenShare;

/** A person, or the screen they share. */
export function Tile({
  participant,
  source = Track.Source.Camera,
  emoji,
  pinned,
  onPin,
}: {
  participant: Participant;
  source?: Source;
  emoji?: { emoji: string; key: number };
  pinned?: boolean;
  onPin?: () => void;
}) {
  const screen = source === Track.Source.ScreenShare;
  const picture = pictureOf(participant, source);
  const name = nameOf(participant);
  const label = participant.isLocal ? 'Siz' : name;
  const speaking = !screen && participant.isSpeaking && participant.isMicrophoneEnabled;

  return (
    <div
      className={`group relative h-full min-h-0 w-full min-w-0 overflow-hidden rounded-xl bg-muted ${speaking ? 'ring-2 ring-green-500' : ''}`}
      data-participant={participant.identity}
      data-source={source}
    >
      {/* Also behind a camera: it takes a moment until the first picture is there. */}
      {!screen && (
        <div className="flex h-full items-center justify-center">
          <span
            className="flex aspect-square h-2/5 max-h-24 min-h-9 items-center justify-center rounded-full text-lg font-medium text-white"
            style={{ backgroundColor: personColor(userOf(participant)) }}
            aria-hidden="true"
          >
            {initials(name)}
          </span>
        </div>
      )}
      {picture && (
        <Picture
          track={picture}
          whole={screen}
          mirrored={participant.isLocal && !screen && isMirrored(picture)}
          label={screen ? `${label}: paylaşılan ekran` : `${label}: kamera`}
        />
      )}

      <div className="absolute bottom-1.5 left-1.5 flex max-w-[calc(100%-0.75rem)] items-center gap-1.5 rounded-md bg-black/60 px-2 py-0.5 text-sm text-white">
        {!screen && !participant.isMicrophoneEnabled && <MicOff className="h-3.5 w-3.5 shrink-0 text-red-400" aria-label="Mikrofonu kapalı" />}
        {participant.connectionQuality === ConnectionQuality.Poor && <WifiOff className="h-3.5 w-3.5 shrink-0 text-yellow-400" aria-label="Bağlantısı zayıf" />}
        <span className="truncate">{screen ? `${label}: ekran` : label}</span>
      </div>

      {!screen && handOf(participant) && (
        <span className="absolute left-1.5 top-1.5 flex items-center gap-1 rounded-md bg-yellow-400 px-1.5 py-1 text-black" aria-label="Elini kaldırdı">
          <Hand className="h-4 w-4" />
        </span>
      )}
      {emoji && !screen && (
        <span key={emoji.key} className="pointer-events-none absolute inset-0 flex animate-slide-up items-center justify-center text-6xl compact:text-4xl" role="status">
          {emoji.emoji}
        </span>
      )}
      {onPin && (
        <button
          type="button"
          onClick={onPin}
          aria-pressed={pinned}
          aria-label={pinned ? `${label}: büyük göstermeyi bırak` : `${label}: büyük göster`}
          title={pinned ? 'Büyük göstermeyi bırak' : 'Büyük göster'}
          className={`absolute right-1.5 top-1.5 rounded-md p-1.5 text-white focus:opacity-100 group-hover:opacity-100 ${pinned ? 'bg-primary opacity-100' : 'bg-black/60 opacity-0 [@media(hover:none)]:opacity-100'}`}
        >
          <Pin className="h-4 w-4" />
        </button>
      )}
    </div>
  );
}
