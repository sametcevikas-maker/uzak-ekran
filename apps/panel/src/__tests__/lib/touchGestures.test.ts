import { HOLD_MS, TouchGestures, type GestureHandlers, type TouchPoint } from '@/lib/touchGestures';

const at = (x: number, y: number, id = 0): TouchPoint => ({ id, x, y });

const setup = () => {
  const on = Object.fromEntries(
    ['tap', 'twoFingerTap', 'drag', 'holdReady', 'hold', 'heldDragStart', 'heldDrag', 'heldDragEnd', 'scroll', 'pinch'].map(
      (name) => [name, jest.fn()],
    ),
  ) as unknown as jest.Mocked<GestureHandlers>;
  return { on, g: new TouchGestures(on) };
};

const calledOnly = (on: jest.Mocked<GestureHandlers>, ...names: (keyof GestureHandlers)[]) =>
  expect(Object.keys(on).filter((k) => on[k as keyof GestureHandlers].mock.calls.length > 0).sort()).toEqual([...names].sort());

beforeEach(() => jest.useFakeTimers());
afterEach(() => jest.useRealTimers());

describe('one finger', () => {
  it('taps, also when the finger trembles', () => {
    const { on, g } = setup();
    g.start([at(100, 100)], 0);
    g.move([at(104, 97)], 30);
    g.end([], 60);
    jest.advanceTimersByTime(HOLD_MS * 2);
    calledOnly(on, 'tap');
    expect(on.tap).toHaveBeenCalledWith(100, 100);
  });

  it('drags, without the distance that decided it', () => {
    const { on, g } = setup();
    g.start([at(100, 100)], 0);
    g.move([at(115, 100)], 16);
    g.move([at(120, 103)], 32);
    g.end([], 48);
    jest.advanceTimersByTime(HOLD_MS * 2);
    calledOnly(on, 'drag');
    expect(on.drag.mock.calls).toEqual([[5, 3, 120, 103, 16]]);
  });

  it('holds when it rests, and only then', () => {
    const { on, g } = setup();
    g.start([at(100, 100)], 0);
    jest.advanceTimersByTime(HOLD_MS - 1);
    expect(on.holdReady).not.toHaveBeenCalled();
    jest.advanceTimersByTime(1);
    expect(on.holdReady).toHaveBeenCalledTimes(1);
    expect(on.hold).not.toHaveBeenCalled();
    g.end([], 600);
    calledOnly(on, 'holdReady', 'hold');
  });

  it('drags a held thing and lets it go', () => {
    const { on, g } = setup();
    g.start([at(100, 100)], 0);
    jest.advanceTimersByTime(HOLD_MS);
    g.move([at(100, 120)], 600);
    g.move([at(100, 130)], 616);
    // A second finger brushing the screen does not drop it.
    g.start([at(100, 130), at(300, 300, 1)], 620);
    g.end([at(100, 130)], 630);
    expect(on.heldDragEnd).not.toHaveBeenCalled();
    g.end([], 640);
    calledOnly(on, 'holdReady', 'heldDragStart', 'heldDrag', 'heldDragEnd');
    expect(on.heldDragStart).toHaveBeenCalledWith(100, 100);
    expect(on.heldDragEnd).toHaveBeenCalledTimes(1);
  });

  it('lets go of a held thing when the browser takes the touch away', () => {
    const { on, g } = setup();
    g.start([at(100, 100)], 0);
    jest.advanceTimersByTime(HOLD_MS);
    g.move([at(100, 130)], 600);
    g.cancel();
    expect(on.heldDragEnd).toHaveBeenCalledTimes(1);
    expect(on.hold).not.toHaveBeenCalled();
  });
});

describe('two fingers', () => {
  it('tap together', () => {
    const { on, g } = setup();
    g.start([at(100, 100)], 0);
    g.start([at(100, 100), at(160, 100, 1)], 20);
    g.end([at(160, 100, 1)], 90);
    g.end([], 95);
    jest.advanceTimersByTime(HOLD_MS * 2);
    calledOnly(on, 'twoFingerTap');
    expect(on.twoFingerTap).toHaveBeenCalledWith(130, 100);
  });

  it('scroll when they move together', () => {
    const { on, g } = setup();
    g.start([at(100, 300), at(160, 300, 1)], 0);
    g.move([at(100, 285), at(160, 285, 1)], 16);
    g.move([at(100, 270), at(162, 270, 1)], 32);
    g.end([], 48);
    calledOnly(on, 'scroll');
    expect(on.scroll.mock.calls).toEqual([[1, -15, 131, 270]]);
  });

  it('zoom when they move apart, and keep zooming to the end', () => {
    const { on, g } = setup();
    g.start([at(100, 100), at(200, 100, 1)], 0);
    g.move([at(85, 100), at(215, 100, 1)], 16);
    g.move([at(70, 100), at(230, 100, 1)], 32);
    g.move([at(70, 160), at(230, 160, 1)], 48);
    g.end([], 60);
    calledOnly(on, 'pinch');
    expect(on.pinch.mock.calls[0][0]).toBeCloseTo(160 / 130);
    expect(on.pinch.mock.calls[1]).toEqual([1, 150, 160, 0, 60]);
  });

  it('leave nothing behind for the finger that stays', () => {
    const { on, g } = setup();
    g.start([at(100, 300), at(160, 300, 1)], 0);
    g.move([at(100, 270), at(160, 270, 1)], 16);
    g.end([at(100, 270)], 32);
    g.move([at(200, 200)], 48);
    g.end([], 64);
    expect(on.tap).not.toHaveBeenCalled();
    expect(on.drag).not.toHaveBeenCalled();
    // The next touch is a fresh gesture.
    g.start([at(10, 10)], 100);
    g.end([], 120);
    expect(on.tap).toHaveBeenCalledWith(10, 10);
  });

  it('do not click when the second one joins a drag', () => {
    const { on, g } = setup();
    g.start([at(100, 100)], 0);
    g.move([at(130, 100)], 16);
    g.start([at(130, 100), at(200, 100, 1)], 32);
    g.end([], 40);
    expect(on.twoFingerTap).not.toHaveBeenCalled();
    expect(on.tap).not.toHaveBeenCalled();
  });
});
