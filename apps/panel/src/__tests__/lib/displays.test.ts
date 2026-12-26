import '../signaling/textEncoding';
import { arrangeDisplays, displayTitle, parseDisplayList, selectDisplayMessage, SELECT_DISPLAY, type RemoteDisplay } from '@/lib/displays';

const main: RemoteDisplay = {
  id: '\\\\.\\DISPLAY1', name: 'DELL U2720Q', x: 0, y: 0, width: 2560, height: 1440, primary: true, builtIn: false,
};
const upright: RemoteDisplay = {
  id: '\\\\.\\DISPLAY2', name: '', x: -1080, y: -240, width: 1080, height: 1920, primary: false, builtIn: false,
};

const bytes = (value: unknown) => new TextEncoder().encode(typeof value === 'string' ? value : JSON.stringify(value));

describe('parseDisplayList', () => {
  it('reads what the agent sends', () => {
    expect(parseDisplayList(bytes({ shown: main.id, displays: [main, upright] }))).toEqual({ shown: main.id, displays: [main, upright] });
  });

  it('leaves out a screen it cannot place, and refuses anything but a list', () => {
    const broken = [{ ...main, id: '' }, { ...main, x: '0' }, { ...main, width: 0 }, null, 7];
    expect(parseDisplayList(bytes({ shown: null, displays: [...broken, upright] }))).toEqual({ shown: '', displays: [upright] });
    for (const other of ['', 'not json', 'null', '[]', '{}', '{"displays":5}']) expect(parseDisplayList(bytes(other))).toBeNull();
  });
});

it('asks for a screen by its id', () => {
  const message = new Uint8Array(selectDisplayMessage(upright.id));
  expect(message[0]).toBe(SELECT_DISPLAY);
  expect(new TextDecoder().decode(message.slice(1))).toBe(upright.id);
});

it('names a screen', () => {
  expect(displayTitle(main)).toBe('DELL U2720Q');
  expect(displayTitle(upright)).toBe('Ekran');
  expect(displayTitle({ ...main, builtIn: true })).toBe('Dizüstü ekranı');
});

it('draws the screens where they stand, also left of and above the main one', () => {
  const { aspect, boxes } = arrangeDisplays([main, upright]);
  expect(aspect).toBeCloseTo(3640 / 1920);
  expect(boxes[1]).toMatchObject({ id: upright.id, left: 0, top: 0, height: 100 });
  expect(boxes[0].left).toBeCloseTo((1080 / 3640) * 100);
  expect(boxes[0].top).toBeCloseTo(12.5);
  expect(boxes[0].height).toBeCloseTo(75);
});
