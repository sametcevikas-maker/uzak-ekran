import { arrange, besides, moveBeside, overlap, snap, type Box } from '@/lib/desk';

const box = (id: string, x: number, y: number, width = 1920, height = 1080): Box => ({ id, x, y, width, height });
const at = (boxes: Box[], id: string) => {
  const { x, y } = boxes.find((b) => b.id === id)!;
  return [x, y];
};

/** Nothing covers anything, and all of it hangs together. */
function expectTogether(boxes: Box[]) {
  boxes.forEach((a, i) => boxes.slice(i + 1).forEach((b) => expect(overlap(a, b)).toBe(false)));
  const beside = Array.from(besides(boxes));
  const seen = new Set([boxes[0].id]);
  // A Set's forEach also visits what is added on the way.
  seen.forEach((id) =>
    beside.forEach(([from, sides]) => {
      if (from === id) Object.values(sides).forEach((next) => seen.add(next));
      else if (Object.values(sides).includes(id)) seen.add(from);
    }));
  expect(seen.size).toBe(boxes.length);
}

describe('besides', () => {
  it('finds the box on each side', () => {
    const beside = besides([box('a', 0, 0), box('b', 1920, 0), box('c', 200, 1080)]);
    expect(beside.get('a')).toEqual({ right: 'b', down: 'c' });
    expect(beside.get('b')).toEqual({ left: 'a', down: 'c' });
    expect(beside.get('c')).toEqual({ up: 'a' });
  });

  it('does not count a corner or a gap', () => {
    expect(besides([box('a', 0, 0), box('b', 1920, 1080)]).get('a')).toEqual({});
    expect(besides([box('a', 0, 0), box('b', 1950, 0)]).get('a')).toEqual({});
  });

  it('takes the one that shares the most of the edge', () => {
    expect(besides([box('a', 0, 0), box('b', 1920, -880), box('c', 1920, 200)]).get('a')!.right).toBe('c');
  });
});

describe('snap', () => {
  it('pulls close edges together and leaves far ones', () => {
    expect(snap(box('b', 1930, 6), [box('a', 0, 0), box('b', 0, 0)], 20)).toMatchObject({ x: 1920, y: 0 });
    expect(snap(box('b', 2500, 300), [box('a', 0, 0)], 20)).toMatchObject({ x: 2500, y: 300 });
  });
});

describe('arrange', () => {
  it('leaves boxes that stand right', () => {
    const boxes = [box('a', 0, 0), box('b', 1920, 300), box('c', -1920, 0)].map((b) => ({ ...b, x: b.x + 1920 }));
    expect(arrange(boxes)).toEqual(boxes);
  });

  it('pulls a box that was dropped far away back to the edge', () => {
    const boxes = arrange([box('a', 0, 0), box('b', 4000, 200)], 'b');
    expect(at(boxes, 'b')).toEqual([1920, 200]);
  });

  it('puts a box that was dropped on another one beside it', () => {
    const boxes = arrange([box('a', 0, 0), box('b', 1500, 100)], 'b');
    expect(at(boxes, 'b')).toEqual([1920, 100]);
  });

  it('closes the gap that a box leaves in the middle', () => {
    const row = [box('a', 0, 0), box('b', 1920, 0), box('c', 3840, 0)];
    const boxes = arrange(row.map((b) => (b.id === 'b' ? { ...b, x: 0, y: -1080 } : b)), 'b');
    expectTogether(boxes);
    expect(besides(boxes).get('a')).toMatchObject({ right: 'c', up: 'b' });
  });

  it('starts at the top left', () => {
    const boxes = arrange([box('a', 0, 0), box('b', -1920, -400)], 'b');
    expect(at(boxes, 'b')).toEqual([0, 0]);
    expect(at(boxes, 'a')).toEqual([1920, 400]);
  });

  it('keeps the computers together wherever they are dropped', () => {
    let seed = 7;
    const random = (max: number) => (seed = (seed * 48271) % 2147483647) % max;
    for (let round = 0; round < 300; round++) {
      const count = 2 + random(4);
      const boxes = Array.from({ length: count }, (_, i) =>
        box(String(i), random(9000) - 3000, random(6000) - 2000, 1000 + random(4000), 700 + random(2000)));
      expectTogether(arrange(boxes, String(random(count))));
    }
  });

  it('takes no computers and one', () => {
    expect(arrange([])).toEqual([]);
    expect(at(arrange([box('a', 500, 300)]), 'a')).toEqual([0, 0]);
  });
});

describe('moveBeside', () => {
  it('moves a box to that side of its neighbour', () => {
    const boxes = [box('a', 0, 0), box('b', 1920, 0)];
    expect(besides(moveBeside(boxes, 'b', 'left')).get('a')).toEqual({ left: 'b' });
    expect(besides(moveBeside(boxes, 'b', 'up')).get('a')).toEqual({ up: 'b' });
    expect(besides(moveBeside(boxes, 'b', 'down')).get('a')).toEqual({ down: 'b' });
    expect(moveBeside([boxes[0]], 'a', 'left')).toEqual([boxes[0]]);
  });
});
