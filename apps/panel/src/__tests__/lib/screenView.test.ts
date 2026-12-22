import { pointerToVideo } from '@/lib/remoteInput';
import { FIT_VIEW, MAX_SCALE, clampView, fillScale, keepInView, panBy, videoToBox, zoomAt, type ScreenView } from '@/lib/screenView';

const video = { width: 1920, height: 1080 };
/** A phone held upright: the picture is 390 x 219.375 with bars above and below. */
const box = { width: 390, height: 600 };

/** The video element's bounding rect once the view is applied as a CSS transform. */
const rect = (v: ScreenView) => ({ left: v.x, top: v.y, width: box.width * v.scale, height: box.height * v.scale });

describe('screen view', () => {
  it('is the whole picture at scale 1, wherever it was panned', () => {
    expect(clampView({ scale: 1, x: 50, y: -80 }, box, video)).toEqual(FIT_VIEW);
    expect(clampView({ scale: 0.3, x: 0, y: 0 }, box, video)).toEqual(FIT_VIEW);
  });

  it('keeps the point between the fingers where it is while zooming', () => {
    const at = { x: 250, y: 320 };
    const before = pointerToVideo(at.x, at.y, rect(FIT_VIEW), video.width, video.height)!;
    const view = zoomAt(FIT_VIEW, 4, at, box, video);
    const after = pointerToVideo(at.x, at.y, rect(view), video.width, video.height)!;
    expect(view.scale).toBe(4);
    expect(Math.abs(after.x - before.x)).toBeLessThanOrEqual(2);
    expect(Math.abs(after.y - before.y)).toBeLessThanOrEqual(2);
  });

  it('never leaves a gap beside a picture that can cover the box', () => {
    const zoomed = zoomAt(FIT_VIEW, 4, { x: 195, y: 300 }, box, video);
    const right = panBy(zoomed, 10_000, 10_000, box, video);
    expect(videoToBox({ x: -0.5, y: -0.5 }, right, box, video)).toEqual({ x: 0, y: 0 });
    const left = panBy(zoomed, -10_000, -10_000, box, video);
    const corner = videoToBox({ x: 1919.5, y: 1079.5 }, left, box, video);
    expect(corner.x).toBeCloseTo(box.width);
    expect(corner.y).toBeCloseTo(box.height);
  });

  it('centers the side that does not fill the box', () => {
    const view = panBy(zoomAt(FIT_VIEW, 1.5, { x: 0, y: 0 }, box, video), 0, 500, box, video);
    const top = videoToBox({ x: 0, y: -0.5 }, view, box, video).y;
    const bottom = videoToBox({ x: 0, y: 1079.5 }, view, box, video).y;
    expect(top).toBeCloseTo(box.height - bottom);
  });

  it('agrees with pointerToVideo at any zoom', () => {
    const view = panBy(zoomAt(FIT_VIEW, 3, { x: 100, y: 250 }, box, video), -40, 30, box, video);
    const p = videoToBox({ x: 600, y: 500 }, view, box, video);
    expect(pointerToVideo(p.x, p.y, rect(view), video.width, video.height)).toEqual({ x: 600, y: 500 });
  });

  it('follows the pointer out of the visible part', () => {
    const view = zoomAt(FIT_VIEW, 4, { x: 0, y: 300 }, box, video);
    const pointer = { x: 1500, y: 540 };
    expect(videoToBox(pointer, view, box, video).x).toBeGreaterThan(box.width);
    const p = videoToBox(pointer, keepInView(pointer, view, box, video), box, video);
    expect(p.x).toBeCloseTo(box.width - 48);
    // In the corner of the desktop there is no margin left to keep.
    const corner = { x: 1919, y: 1079 };
    expect(videoToBox(corner, keepInView(corner, view, box, video), box, video).x).toBeLessThanOrEqual(box.width);
  });

  it('fills the box, at least twice as large, up to the limit', () => {
    expect(fillScale(box, video)).toBeCloseTo(600 / 219.375);
    expect(fillScale({ width: 844, height: 390 }, video)).toBe(2);
    expect(zoomAt(FIT_VIEW, 100, { x: 0, y: 0 }, box, video).scale).toBe(MAX_SCALE);
  });
});
