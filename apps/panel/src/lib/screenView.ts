// Zoom and pan of the remote picture inside its box on a small screen. The view is applied
// to the <video> as `translate(x, y) scale(scale)` with the origin at its top left corner,
// so the video's bounding rect, and with it pointerToVideo, stays right at any zoom.

import { videoContentRect } from './remoteInput';

export interface ScreenView {
  scale: number;
  x: number;
  y: number;
}

export interface Size {
  width: number;
  height: number;
}

export interface Point {
  x: number;
  y: number;
}

export const FIT_VIEW: ScreenView = { scale: 1, x: 0, y: 0 };
export const MAX_SCALE = 8;

const clamp = (v: number, min: number, max: number) => Math.max(min, Math.min(max, v));

/** The picture inside the box at scale 1, letterboxed. */
const fitted = (box: Size, video: Size) => videoContentRect({ left: 0, top: 0, ...box }, video.width, video.height);

/** Keeps the picture over the box: no black gap on a side it can cover, centered otherwise. */
export function clampView(view: ScreenView, box: Size, video: Size): ScreenView {
  const scale = clamp(view.scale, 1, MAX_SCALE);
  const c = fitted(box, video);
  const axis = (offset: number, start: number, length: number, available: number) => {
    const scaled = length * scale;
    if (scaled <= available) return (available - scaled) / 2 - start * scale;
    return clamp(offset, available - (start + length) * scale, -start * scale);
  };
  // `+ 0` turns -0 into 0.
  return {
    scale,
    x: axis(view.x, c.left, c.width, box.width) + 0,
    y: axis(view.y, c.top, c.height, box.height) + 0,
  };
}

/** Zooms by `factor`, keeping the picture under `at` (box coordinates) where it is. */
export function zoomAt(view: ScreenView, factor: number, at: Point, box: Size, video: Size): ScreenView {
  const scale = clamp(view.scale * factor, 1, MAX_SCALE);
  const k = scale / view.scale;
  return clampView({ scale, x: at.x - (at.x - view.x) * k, y: at.y - (at.y - view.y) * k }, box, video);
}

export function panBy(view: ScreenView, dx: number, dy: number, box: Size, video: Size): ScreenView {
  return clampView({ ...view, x: view.x + dx, y: view.y + dy }, box, video);
}

/** Where a video pixel is in the box. */
export function videoToBox(point: Point, view: ScreenView, box: Size, video: Size): Point {
  const c = fitted(box, video);
  return {
    x: view.x + view.scale * (c.left + ((point.x + 0.5) / Math.max(1, video.width)) * c.width),
    y: view.y + view.scale * (c.top + ((point.y + 0.5) / Math.max(1, video.height)) * c.height),
  };
}

/** Video pixels per CSS pixel on the screen. */
export function videoPixelsPerPoint(view: ScreenView, box: Size, video: Size): number {
  const c = fitted(box, video);
  return c.width > 0 ? video.width / (c.width * view.scale) : 1;
}

/** Pans so that a video pixel stays at least `margin` away from the edges of the box. */
export function keepInView(point: Point, view: ScreenView, box: Size, video: Size, margin = 48): ScreenView {
  const p = videoToBox(point, view, box, video);
  const shift = (v: number, length: number) => {
    const m = Math.min(margin, length / 3);
    return v < m ? m - v : v > length - m ? length - m - v : 0;
  };
  return panBy(view, shift(p.x, box.width), shift(p.y, box.height), box, video);
}

/** The scale at which the picture covers the whole box, at least 2. */
export function fillScale(box: Size, video: Size): number {
  const c = fitted(box, video);
  if (c.width <= 0 || c.height <= 0) return 2;
  return clamp(Math.max(box.width / c.width, box.height / c.height), 2, MAX_SCALE);
}
