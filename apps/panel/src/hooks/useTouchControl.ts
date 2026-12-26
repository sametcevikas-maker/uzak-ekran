'use client';

import { useCallback, useEffect, useRef, useState, type RefObject } from 'react';
import { AgentMouseButton, pointerToVideo } from '@/lib/remoteInput';
import {
  FIT_VIEW,
  clampView,
  fillScale,
  keepInView,
  panBy,
  videoPixelsPerPoint,
  videoToBox,
  zoomAt,
  type Point,
  type ScreenView,
} from '@/lib/screenView';
import { TouchGestures, type TouchPoint } from '@/lib/touchGestures';

/**
 * What a finger does on the remote screen:
 * - pointer: the whole surface is a touchpad that moves a pointer; a tap clicks where the
 *   pointer is. Precise even when the desktop is a few centimeters wide.
 * - touch: a tap clicks where the finger is.
 * - view: nothing reaches the remote computer; fingers only zoom and pan.
 */
export type TouchMode = 'pointer' | 'touch' | 'view';

/** Sends pointer actions to the remote computer, in video pixels. */
export interface PointerOutput {
  /** The pointer passes here; may be dropped in favor of a later position. */
  move(x: number, y: number): void;
  /** The pointer is here, sent before a button that must land there. */
  moveNow(x: number, y: number): void;
  button(down: boolean, button: number): void;
  /** Browser wheel pixels: 100 is one notch, positive scrolls down. */
  wheel(deltaY: number): void;
}

/**
 * The remote picture: a video, or an element that says how large its picture is the way a
 * video does (and fires `resize` when that changes). The picture is centered in it, as
 * large as fits.
 */
export type RemotePicture = HTMLElement & { videoWidth: number; videoHeight: number };

interface TouchControlOptions {
  /** The box around the video; touches on it, black bars included, are gestures. */
  surfaceRef: RefObject<HTMLElement>;
  videoRef: RefObject<RemotePicture>;
  /** The pointer drawn here, above the video. */
  cursorRef: RefObject<HTMLElement>;
  mode: TouchMode;
  output: PointerOutput;
  /** A finger was lifted: the browser allows starting sound now. */
  onTouchEnd?: () => void;
  /** Changes with every session: a new one starts zoomed out. */
  session: unknown;
}

/** Finger travel for one wheel notch (CSS pixels). Whole notches, because older Windows
 *  programs ignore anything smaller. */
const SCROLL_NOTCH = 36;
/** Two taps this close in time and place are a double click on one spot. */
const DOUBLE_TAP_MS = 500;
const DOUBLE_TAP_DISTANCE = 30;

/** Slow fingers move the pointer less, for small targets; fast ones more, to cross the screen. */
export function pointerGain(pixelsPerMs: number): number {
  return Math.max(0.6, Math.min(2.2, 0.6 + 0.9 * pixelsPerMs));
}

export function useTouchControl(options: TouchControlOptions) {
  const { surfaceRef, videoRef, cursorRef, mode, session } = options;
  const optionsRef = useRef(options);
  optionsRef.current = options;

  const viewRef = useRef<ScreenView>(FIT_VIEW);
  /** The pointer, in video pixels; null until a finger first touches the screen. */
  const pointerRef = useRef<Point | null>(null);
  const cursorShownRef = useRef(false);
  const [zoomed, setZoomed] = useState(false);

  const measure = useCallback(() => {
    const surface = surfaceRef.current;
    const video = videoRef.current;
    if (!surface || !video || video.videoWidth <= 0) return null;
    return {
      box: { width: surface.clientWidth, height: surface.clientHeight },
      video: { width: video.videoWidth, height: video.videoHeight },
    };
  }, [surfaceRef, videoRef]);

  /** Shows the view and the pointer. Written to the elements directly: this runs per frame. */
  const paint = useCallback(() => {
    const view = viewRef.current;
    const video = videoRef.current;
    if (video) {
      video.style.transformOrigin = '0 0';
      video.style.transform = view.scale === 1 ? '' : `translate(${view.x}px, ${view.y}px) scale(${view.scale})`;
    }
    const cursor = cursorRef.current;
    const size = measure();
    if (cursor) {
      const at = size && pointerRef.current && videoToBox(pointerRef.current, view, size.box, size.video);
      const shown = !!at && cursorShownRef.current && optionsRef.current.mode !== 'view';
      cursor.style.display = shown ? 'block' : 'none';
      if (at) cursor.style.transform = `translate(${at.x}px, ${at.y}px)`;
    }
    setZoomed(view.scale > 1.01);
  }, [cursorRef, measure, videoRef]);

  const setView = useCallback(
    (view: ScreenView) => {
      viewRef.current = view;
      paint();
    },
    [paint],
  );

  /** Zooms in on the pointer, or back out to the whole screen. */
  const toggleZoom = useCallback(
    (at?: Point) => {
      const size = measure();
      if (!size) return;
      if (viewRef.current.scale > 1.01) {
        setView(FIT_VIEW);
        return;
      }
      const pointer = optionsRef.current.mode === 'view' ? null : pointerRef.current;
      const center = at ?? (pointer
        ? videoToBox(pointer, viewRef.current, size.box, size.video)
        : { x: size.box.width / 2, y: size.box.height / 2 });
      setView(zoomAt(FIT_VIEW, fillScale(size.box, size.video), center, size.box, size.video));
    },
    [measure, setView],
  );

  useEffect(() => {
    pointerRef.current = null;
    cursorShownRef.current = false;
    setView(FIT_VIEW);
  }, [session, setView]);

  useEffect(paint, [mode, paint]);

  // Turning the phone, the keyboard sliding in, or the agent switching resolution or screen.
  useEffect(() => {
    const surface = surfaceRef.current;
    const video = videoRef.current;
    if (!surface || !video) return;
    let last = measure()?.video;
    const refit = () => {
      const size = measure();
      if (!size) return;
      let view = clampView(viewRef.current, size.box, size.video);
      const pointer = pointerRef.current;
      if (pointer) {
        // The pointer keeps its place in the picture: in the middle it stays in the middle.
        const from = last ?? size.video;
        pointerRef.current = {
          x: Math.min((pointer.x / from.width) * size.video.width, size.video.width - 1),
          y: Math.min((pointer.y / from.height) * size.video.height, size.video.height - 1),
        };
        if (view.scale > 1) view = keepInView(pointerRef.current, view, size.box, size.video);
      }
      last = size.video;
      setView(view);
    };
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(refit);
    observer?.observe(surface);
    video.addEventListener('resize', refit);
    return () => {
      observer?.disconnect();
      video.removeEventListener('resize', refit);
    };
  }, [measure, session, setView, surfaceRef, videoRef]);

  useEffect(() => {
    const surface = surfaceRef.current;
    if (!surface) return;

    const out = () => optionsRef.current.output;
    const currentMode = () => optionsRef.current.mode;
    let lastTap: { x: number; y: number; time: number; pointer: Point | null } | null = null;
    let scrollRest = 0;
    let scrollAimed = false;
    let buttonDown = false;

    const boxPoint = (x: number, y: number): Point => {
      const rect = surface.getBoundingClientRect();
      return { x: x - rect.left, y: y - rect.top };
    };
    const videoPoint = (x: number, y: number): Point | null => {
      const video = videoRef.current;
      return video && pointerToVideo(x, y, video.getBoundingClientRect(), video.videoWidth, video.videoHeight);
    };
    const pixel = (p: Point): [number, number] => [Math.round(p.x), Math.round(p.y)];

    /** Moves the pointer as a touchpad does, and the zoomed view along with it. */
    const movePointer = (dx: number, dy: number, dt: number) => {
      const size = measure();
      const pointer = pointerRef.current;
      if (!size || !pointer) return;
      const gain = pointerGain(Math.hypot(dx, dy) / dt) * videoPixelsPerPoint(viewRef.current, size.box, size.video);
      const next = {
        x: Math.max(0, Math.min(size.video.width - 1, pointer.x + dx * gain)),
        y: Math.max(0, Math.min(size.video.height - 1, pointer.y + dy * gain)),
      };
      pointerRef.current = next;
      if (viewRef.current.scale > 1) viewRef.current = keepInView(next, viewRef.current, size.box, size.video);
      paint();
      out().move(...pixel(next));
    };

    const placePointer = (point: Point) => {
      pointerRef.current = point;
      paint();
    };

    const pan = (dx: number, dy: number) => {
      const size = measure();
      if (size) setView(panBy(viewRef.current, dx, dy, size.box, size.video));
    };

    const scroll = (dy: number, x: number, y: number) => {
      if (!scrollAimed) {
        // The wheel turns whatever is under the remote pointer.
        const target = currentMode() === 'touch' ? videoPoint(x, y) : pointerRef.current;
        if (!target) return;
        placePointer(target);
        out().moveNow(...pixel(target));
        scrollAimed = true;
      }
      scrollRest -= dy; // the content follows the fingers
      const notches = Math.trunc(scrollRest / SCROLL_NOTCH);
      if (notches === 0) return;
      scrollRest -= notches * SCROLL_NOTCH;
      out().wheel(notches * 100);
    };

    /** Where a click for a finger at x, y lands; null for a tap on a black bar. */
    const target = (x: number, y: number) => (currentMode() === 'touch' ? videoPoint(x, y) : pointerRef.current);

    const click = (button: number, at: Point | null) => {
      if (!at) return;
      placePointer(at);
      out().moveNow(...pixel(at));
      out().button(true, button);
      out().button(false, button);
    };

    const showHeld = (held: boolean) => cursorRef.current?.toggleAttribute('data-held', held);

    const gestures = new TouchGestures({
      tap: (x, y) => {
        const now = performance.now();
        const again = lastTap && now - lastTap.time < DOUBLE_TAP_MS &&
          Math.hypot(x - lastTap.x, y - lastTap.y) < DOUBLE_TAP_DISTANCE ? lastTap : null;
        if (currentMode() === 'view') {
          lastTap = again ? null : { x, y, time: now, pointer: null };
          if (again) toggleZoom(boxPoint(x, y));
          return;
        }
        // Two taps never hit the same pixel, and Windows only sees a double click if they do.
        const at = again?.pointer ?? target(x, y);
        lastTap = { x, y, time: now, pointer: at };
        click(AgentMouseButton.Left, at);
      },
      twoFingerTap: (x, y) => {
        if (currentMode() !== 'view') click(AgentMouseButton.Right, target(x, y));
      },
      drag: (dx, dy, x, y, dt) => {
        if (currentMode() === 'pointer') movePointer(dx, dy, dt);
        else if (currentMode() === 'view' || viewRef.current.scale > 1) pan(dx, dy);
        else scroll(dy, x, y);
      },
      holdReady: (x, y) => {
        if (currentMode() === 'view') return;
        const at = target(x, y);
        if (at) placePointer(at);
        showHeld(true);
        navigator.vibrate?.(15);
      },
      hold: (x, y) => {
        showHeld(false);
        if (currentMode() !== 'view') click(AgentMouseButton.Right, target(x, y));
      },
      heldDragStart: (x, y) => {
        const at = target(x, y);
        if (currentMode() === 'view' || !at) return;
        placePointer(at);
        out().moveNow(...pixel(at));
        out().button(true, AgentMouseButton.Left);
        buttonDown = true;
      },
      heldDrag: (dx, dy, x, y, dt) => {
        if (currentMode() === 'view') {
          pan(dx, dy);
        } else if (currentMode() === 'pointer') {
          movePointer(dx, dy, dt);
        } else {
          const at = videoPoint(x, y);
          if (!at) return;
          placePointer(at);
          out().move(...pixel(at));
        }
      },
      heldDragEnd: () => {
        showHeld(false);
        if (!buttonDown) return;
        buttonDown = false;
        // Drop it where the pointer is now, not at an older position.
        if (pointerRef.current) out().moveNow(...pixel(pointerRef.current));
        out().button(false, AgentMouseButton.Left);
      },
      scroll: (dx, dy, x, y) => {
        if (currentMode() === 'view') pan(dx, dy);
        else scroll(dy, x, y);
      },
      pinch: (factor, x, y, dx, dy) => {
        const size = measure();
        if (!size) return;
        const moved = panBy(viewRef.current, dx, dy, size.box, size.video);
        setView(zoomAt(moved, factor, boxPoint(x, y), size.box, size.video));
      },
    });

    const isButton = (t: EventTarget | null) => t instanceof Element && !!t.closest('button');
    /** Fingers on the surface; one on a button above it belongs to the button. */
    const fingers = (e: TouchEvent): TouchPoint[] =>
      Array.from(e.touches)
        .filter((t) => t.target instanceof Node && surface.contains(t.target) && !isButton(t.target))
        .map((t) => ({ id: t.identifier, x: t.clientX, y: t.clientY }));

    const onStart = (e: TouchEvent) => {
      if (isButton(e.target)) return;
      // No emulated mouse events, page zoom, text selection or loss of keyboard focus.
      e.preventDefault();
      const touches = fingers(e);
      if (touches.length === 1) {
        scrollRest = 0;
        scrollAimed = false;
      }
      cursorShownRef.current = true;
      const size = measure();
      if (!pointerRef.current && size && currentMode() === 'pointer') {
        placePointer({ x: Math.floor(size.video.width / 2), y: Math.floor(size.video.height / 2) });
      }
      paint();
      gestures.start(touches, e.timeStamp);
    };
    const onMove = (e: TouchEvent) => {
      if (isButton(e.target)) return;
      e.preventDefault();
      gestures.move(fingers(e), e.timeStamp);
    };
    const onEnd = (e: TouchEvent) => {
      if (isButton(e.target)) return;
      e.preventDefault();
      gestures.end(fingers(e), e.timeStamp);
      optionsRef.current.onTouchEnd?.();
    };
    const cancel = () => {
      gestures.cancel();
      showHeld(false);
    };
    // A real mouse has its own pointer.
    const onMouseMove = () => {
      if (!cursorShownRef.current) return;
      cursorShownRef.current = false;
      paint();
    };

    // React listens passively, where preventDefault does nothing.
    surface.addEventListener('touchstart', onStart, { passive: false });
    surface.addEventListener('touchmove', onMove, { passive: false });
    surface.addEventListener('touchend', onEnd, { passive: false });
    surface.addEventListener('touchcancel', cancel);
    surface.addEventListener('mousemove', onMouseMove);
    return () => {
      cancel();
      surface.removeEventListener('touchstart', onStart);
      surface.removeEventListener('touchmove', onMove);
      surface.removeEventListener('touchend', onEnd);
      surface.removeEventListener('touchcancel', cancel);
      surface.removeEventListener('mousemove', onMouseMove);
    };
    // `session`: the surface is a new element after the screen was closed and opened again.
  }, [cursorRef, measure, paint, session, setView, surfaceRef, toggleZoom, videoRef]);

  return { zoomed, toggleZoom: () => toggleZoom() };
}
