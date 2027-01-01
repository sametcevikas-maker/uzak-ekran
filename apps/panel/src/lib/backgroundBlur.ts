/**
 * Blurs what is behind a person in their own camera, in their own browser (ADR-010):
 * MediaPipe finds the person in each picture, the graphics card blurs the rest, and
 * only that is sent. Nothing leaves the device for it.
 */

import type { LocalVideoTrack } from 'livekit-client';
import { useAppStore } from '@/store';

/** Served by the panel itself, see scripts/mediapipe.mjs: a panel on a private network has no other source. */
const ASSETS = { tasksVisionFileSet: '/mediapipe/wasm', modelAssetPath: '/mediapipe/selfie_segmenter.tflite' };
const NAME = 'uzek-blur';
const RADIUS = 12;
/** The first start downloads ~3 MB and prepares the graphics card. */
export const STARTS_WITHIN_MS = 30_000;
/** A device that needs longer for one picture cannot keep up 20 a second. */
const SLOW_MS = 50;
/** The first pictures are slow everywhere. */
const SKIPPED = 10;
const MEASURED = 40;

export const BLUR_FAILED = 'Arka plan bulanıklaştırılamadı';

let support: boolean | undefined;

/**
 * Whether this browser can do it. Without WebGL2 on an OffscreenCanvas (iPhones
 * before iOS 17 and other old browsers) it cannot.
 */
export function blurSupported(): boolean {
  support ??= detect();
  return support;
}

function detect() {
  if (typeof window === 'undefined' || typeof VideoFrame === 'undefined' || typeof OffscreenCanvas === 'undefined' || typeof createImageBitmap === 'undefined') return false;
  const streams = 'MediaStreamTrackProcessor' in window && 'MediaStreamTrackGenerator' in window;
  if (!streams && !('captureStream' in HTMLCanvasElement.prototype)) return false;
  try {
    const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
    gl?.getExtension('WEBGL_lose_context')?.loseContext(); // browsers keep only a few
    return !!gl;
  } catch {
    return false;
  }
}

/** Whether the next camera is to be blurred. */
export const blurWanted = () => !!useAppStore.getState().meetingPrefs.blur && blurSupported();

export const isBlurred = (track: LocalVideoTrack) => !!track.getProcessor()?.name.startsWith(NAME);

const asked = new WeakMap<LocalVideoTrack, { on: boolean; done: Promise<void> }>();

/**
 * Turns the blur of a running camera on or off. With `on`, resolves only once
 * blurred pictures are coming: publish the track after that and nobody sees the room.
 */
export function setBlur(track: LocalVideoTrack, on: boolean): Promise<void> {
  const last = asked.get(track);
  if (last?.on === on) return last.done;
  const done = (last?.done.catch(() => undefined) ?? Promise.resolve()).then(() => apply(track, on));
  asked.set(track, { on, done });
  done.catch(() => {
    if (asked.get(track)?.done === done) asked.delete(track); // may be tried again
  });
  return done;
}

let made = 0;

async function apply(track: LocalVideoTrack, on: boolean) {
  if (!on) {
    if (isBlurred(track)) await track.stopProcessor();
    return;
  }
  if (isBlurred(track)) return;

  let processed: () => void = () => undefined;
  const first = new Promise<void>((resolve) => (processed = resolve));
  let pictures = 0;
  let spent = 0;

  let timer: ReturnType<typeof setTimeout> | undefined;
  const late = new Promise<never>((_, reject) => (timer = setTimeout(() => reject(new Error('Bulanıklaştırma başlamadı.')), STARTS_WITHIN_MS)));
  try {
    await Promise.race([
      (async () => {
        // Loaded only now: most meetings never need it.
        const { BackgroundProcessor } = await import('@livekit/track-processors');
        const processor = BackgroundProcessor(
          {
            mode: 'background-blur',
            blurRadius: RADIUS,
            assetPaths: ASSETS,
            onFrameProcessed: ({ filterTimeMs }) => {
              processed();
              pictures++;
              if (pictures > SKIPPED) spent += filterTimeMs;
              if (pictures === SKIPPED + MEASURED && spent / MEASURED > SLOW_MS) warnSlow();
            },
          },
          `${NAME}-${++made}`, // two must not share the hidden canvas Safari draws on
        );
        await track.setProcessor(processor);
        await first;
      })(),
      late,
    ]);
  } catch (error) {
    // Not awaited: a processor that never starts holds the track until it gives up.
    void track.stopProcessor().catch(() => undefined);
    throw error;
  } finally {
    clearTimeout(timer);
  }
}

const warnSlow = () =>
  useAppStore.getState().addNotification({
    type: 'warning',
    title: 'Bulanıklaştırma bu cihazı zorluyor',
    message: 'Görüntünüz takılıyorsa arka plan bulanıklaştırmayı kapatın.',
  });

/** Says that it did not work, and stops wanting it: trying by itself again would fail again. */
export function blurFailed(consequence: string) {
  const { setMeetingPrefs, addNotification } = useAppStore.getState();
  setMeetingPrefs({ blur: false });
  addNotification({ type: 'warning', title: BLUR_FAILED, message: consequence });
}
