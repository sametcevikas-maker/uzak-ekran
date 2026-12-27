// Recordings of meetings (docs/adr/013-toplanti-kaydi.md). Unlike those of a
// computer (lib/recordings.ts) they are kept on the server.

import { controlPlaneUrl } from '@/lib/controlPlane';
import { request } from '@/lib/meetings';
import { videoFileName } from '@/lib/recordings';

/** Why a recording ended; null while it goes on. */
export type RecordingEnd = 'stopped' | 'empty' | 'closed' | 'length' | 'disk_full' | 'interrupted' | 'failed' | null;

export interface MeetingRecording {
  id: string;
  meetingId: string;
  title: string;
  hostName: string;
  startedAt: string;
  durationMs: number;
  sizeBytes: number;
  end: RecordingEnd;
  /** This account may delete it. */
  canDelete: boolean;
  /** It is of a call, not of a meeting. */
  call: boolean;
}

/** From here on, something else is seen, or somebody else speaks. */
export interface Moment {
  atMs: number;
  kind: 'screen' | 'computer' | 'camera' | 'none' | 'speaker';
  who: string;
}

export const switchRecording = (meetingId: string, on: boolean) =>
  request<null>('POST', `/${encodeURIComponent(meetingId)}/recording`, { on });

interface Row {
  id: string;
  meeting_id: string;
  title: string;
  host_name: string;
  started_at: string;
  length_ms: number;
  size: number;
  end: string;
  can_delete: boolean;
  call: boolean;
}

export async function fetchMeetingRecordings(): Promise<MeetingRecording[]> {
  const { recordings } = await request<{ recordings?: Row[] | null }>('GET', '/recordings');
  return (recordings ?? []).map((r) => ({
    id: r.id,
    meetingId: r.meeting_id,
    title: r.title,
    hostName: r.host_name,
    startedAt: r.started_at,
    durationMs: r.length_ms,
    sizeBytes: r.size,
    end: (r.end || null) as RecordingEnd,
    canDelete: r.can_delete,
    call: r.call,
  }));
}

export const deleteMeetingRecording = (id: string) => request<null>('DELETE', `/recordings/${encodeURIComponent(id)}`);

/** An address that a player reads the recording from for some hours, and what is in it. */
export async function openMeetingRecording(recording: MeetingRecording): Promise<{ url: string; moments: Moment[] }> {
  const { link, moments } = await request<{ link: string; moments: { at_ms: number; kind: Moment['kind']; who?: string }[] }>(
    'POST',
    `/recordings/${encodeURIComponent(recording.id)}/link`,
  );
  const name = encodeURIComponent(videoFileName(recording.title, recording.startedAt, 'webm'));
  return {
    url: `${controlPlaneUrl()}/api/v1/meetings/recordings/play/${link}/${name}`,
    moments: moments.map((m) => ({ atMs: m.at_ms, kind: m.kind, who: m.who ?? '' })),
  };
}

/** What to say of a recording that did not simply end; '' if it did. */
export function endNotice(end: RecordingEnd): string {
  switch (end) {
    case 'length':
      return 'En uzun kayıt süresi olan 8 saatte durdu.';
    case 'disk_full':
      return 'Kayıtlara ayrılan yer dolduğu için durdu.';
    case 'interrupted':
      return 'Sunucu yeniden başladığı için yarıda kaldı.';
    case 'failed':
      return 'Bir hata yüzünden yarıda kaldı.';
    default:
      return '';
  }
}

export interface Chapter {
  atMs: number;
  text: string;
}

/** The list to jump around in: who speaks, and what is shared from when to when. */
export function chapters(moments: Moment[]): Chapter[] {
  const out: Chapter[] = [];
  let sharing = false;
  for (const { atMs, kind, who } of moments) {
    const name = who || 'Biri';
    if (kind === 'speaker') out.push({ atMs, text: `${name} konuşuyor` });
    else if (kind === 'screen') out.push({ atMs, text: `${name} ekranını paylaşıyor` });
    else if (kind === 'computer') out.push({ atMs, text: `${name} bilgisayarı paylaşılıyor` });
    else if (sharing) out.push({ atMs, text: 'Paylaşım bitti' });
    if (kind !== 'speaker') sharing = kind === 'screen' || kind === 'computer';
  }
  return out;
}

/** The last chapter that has begun; -1 before the first. */
export function chapterAt(list: Chapter[], ms: number): number {
  let at = -1;
  list.forEach((chapter, i) => {
    if (chapter.atMs <= ms) at = i;
  });
  return at;
}
