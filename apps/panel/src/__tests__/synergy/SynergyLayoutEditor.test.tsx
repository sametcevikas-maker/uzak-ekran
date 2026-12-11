import React from 'react';
import { render, screen, fireEvent, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { SynergyLayoutEditor } from '@/components/SynergyLayoutEditor';
import type { ScreenLayout, Screen } from '@/lib/synergy/types';
import { rect } from '@/lib/synergy/arrange';

// The editor is a drag-and-drop canvas (Faz 3.7): screens are placed on a virtual
// desk (position.xOffset / yOffset) and the leftOf/rightOf/above/below links the
// agents use are recomputed from touching edges after every change.

// jsdom has no pointer capture; the editor calls it on pointer down.
beforeAll(() => {
  if (!HTMLElement.prototype.setPointerCapture) {
    HTMLElement.prototype.setPointerCapture = () => {};
  }
  if (typeof window.PointerEvent === 'undefined') {
    class PointerEventPolyfill extends MouseEvent {
      pointerId: number;
      constructor(type: string, init: PointerEventInit = {}) {
        super(type, init);
        this.pointerId = init.pointerId ?? 0;
      }
    }
    (window as unknown as { PointerEvent: unknown }).PointerEvent = PointerEventPolyfill;
  }
});

const createScreen = (id: string, overrides: Partial<Screen> = {}): Screen => ({
  id,
  computerId: id.replace(/^screen-/, ''),
  name: id,
  bounds: rect(0, 0, 1920, 1080),
  physicalBounds: rect(0, 0, 1920, 1080),
  position: {},
  dpiScale: 1,
  isPrimary: true,
  ...overrides,
});

const placed = (id: string, x: number, y: number, overrides: Partial<Screen> = {}): Screen =>
  createScreen(id, { ...overrides, position: { xOffset: x, yOffset: y, ...(overrides.position ?? {}) } });

const createLayout = (screens: Screen[], version = 1): ScreenLayout => ({
  screens,
  currentScreenId: screens[0]?.id ?? '',
  version,
});

/** Two 1920×1080 screens side by side: a | b. */
const sideBySide = () =>
  createLayout([
    placed('screen-a', 0, 0, { name: 'Masaüstü', position: { rightOf: 'screen-b' } }),
    placed('screen-b', 1920, 0, { name: 'Dizüstü', position: { leftOf: 'screen-a' } }),
  ]);

const setup = (layout: ScreenLayout, extra: Partial<React.ComponentProps<typeof SynergyLayoutEditor>> = {}) => {
  const onLayoutChange = jest.fn<(layout: ScreenLayout) => void>();
  const onRemoveScreen = jest.fn<(screenId: string) => void>();
  const utils = render(
    <SynergyLayoutEditor layout={layout} onLayoutChange={onLayoutChange} onRemoveScreen={onRemoveScreen} {...extra} />
  );
  return { ...utils, onLayoutChange, onRemoveScreen };
};

const screenButton = (name: RegExp) => screen.getByRole('button', { name });
const lastLayout = (fn: { mock: { calls: [ScreenLayout][] } }) => fn.mock.calls[fn.mock.calls.length - 1][0];
const byId = (layout: ScreenLayout, id: string) => layout.screens.find((s) => s.id === id)!;

/**
 * Scale the canvas uses for the side-by-side layout. jsdom has no layout, so the
 * canvas keeps its default 800×320 size: the height limits the scale to
 * (320 - 2·24) / (2 · 1080).
 */
const SIDE_BY_SIDE_SCALE = (320 - 48) / 2160;

describe('SynergyLayoutEditor', () => {
  describe('Rendering', () => {
    it('renders the arrangement canvas with its accessible description', () => {
      setup(sideBySide());
      expect(screen.getByRole('application', { name: /Ekran yerleşimi/ })).toBeInTheDocument();
    });

    it('shows a hint when the layout has no screens', () => {
      setup(createLayout([]));
      expect(screen.getByText('Aşağıdan bir bilgisayar ekleyin.')).toBeInTheDocument();
      expect(screen.queryAllByRole('button')).toHaveLength(0);
    });

    it('renders one card per screen with its name and resolution', () => {
      setup(sideBySide());
      const a = screenButton(/^Masaüstü, 1920×1080$/);
      const b = screenButton(/^Dizüstü, 1920×1080$/);
      expect(within(a).getByText('Masaüstü')).toBeInTheDocument();
      expect(within(a).getByText('1920×1080')).toBeInTheDocument();
      expect(within(b).getByText('Dizüstü')).toBeInTheDocument();
    });

    it('shows the link arrows stored on each screen', () => {
      setup(sideBySide());
      expect(within(screenButton(/^Masaüstü/)).getByText('→')).toBeInTheDocument();
      expect(within(screenButton(/^Dizüstü/)).getByText('←')).toBeInTheDocument();
    });

    it('places screens side by side on the canvas', () => {
      setup(sideBySide());
      const a = screenButton(/^Masaüstü/);
      const b = screenButton(/^Dizüstü/);
      const left = (el: HTMLElement) => parseFloat(el.style.left);
      expect(left(b) - left(a)).toBeCloseTo(1920 * SIDE_BY_SIDE_SCALE, 3);
      expect(parseFloat(b.style.top)).toBeCloseTo(parseFloat(a.style.top), 3);
    });

    it('marks online and offline screens when connection state is given', () => {
      setup(sideBySide(), { onlineScreenIds: new Set(['screen-a']) });
      expect(within(screenButton(/^Masaüstü/)).getByTitle('Bağlı')).toBeInTheDocument();
      expect(within(screenButton(/^Dizüstü/)).getByTitle('Bağlı değil')).toBeInTheDocument();
    });

    it('omits the connection dot when connection state is unknown', () => {
      setup(sideBySide());
      expect(screen.queryByTitle('Bağlı')).not.toBeInTheDocument();
      expect(screen.queryByTitle('Bağlı değil')).not.toBeInTheDocument();
    });

    it('lays out screens without a stored placement in a row', () => {
      setup(createLayout([createScreen('screen-a'), createScreen('screen-b')]));
      const [a, b] = screen.getAllByRole('button');
      expect(parseFloat(b.style.left)).toBeGreaterThan(parseFloat(a.style.left));
      expect(parseFloat(b.style.top)).toBeCloseTo(parseFloat(a.style.top), 3);
    });
  });

  describe('Selection and details', () => {
    it('shows no details until a screen is selected', () => {
      setup(sideBySide());
      expect(screen.queryByText('Genişlik')).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Çıkar' })).not.toBeInTheDocument();
    });

    it('selects a screen on focus and shows its details', () => {
      setup(sideBySide());
      const b = screenButton(/^Dizüstü/);
      fireEvent.focus(b);
      expect(b).toHaveAttribute('aria-pressed', 'true');
      expect(screenButton(/^Masaüstü/)).toHaveAttribute('aria-pressed', 'false');
      expect(screen.getByDisplayValue('Dizüstü')).toBeInTheDocument();
      expect(screen.getAllByDisplayValue('1920')).toHaveLength(1);
      expect(screen.getByDisplayValue('1080')).toBeInTheDocument();
    });

    it('clears the selection when the empty canvas is clicked', () => {
      setup(sideBySide());
      fireEvent.focus(screenButton(/^Dizüstü/));
      fireEvent.click(screen.getByRole('application'));
      expect(screen.queryByRole('button', { name: 'Çıkar' })).not.toBeInTheDocument();
    });

    it('renames the selected screen', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.focus(screenButton(/^Dizüstü/));
      fireEvent.change(screen.getByDisplayValue('Dizüstü'), { target: { value: 'Ofis' } });
      const next = lastLayout(onLayoutChange);
      expect(byId(next, 'screen-b').name).toBe('Ofis');
      expect(next.version).toBe(2);
    });

    it('applies a new width on blur and recomputes links', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.focus(screenButton(/^Masaüstü/));
      const width = screen.getByDisplayValue('1920');
      fireEvent.change(width, { target: { value: '1280' } });
      expect(onLayoutChange).not.toHaveBeenCalled();
      fireEvent.blur(width);
      const next = lastLayout(onLayoutChange);
      expect(byId(next, 'screen-a').bounds.width).toBe(1280);
      expect(byId(next, 'screen-a').bounds.right).toBe(1280);
      // a now ends at x=1280 while b starts at 1920: the gap breaks the link.
      expect(byId(next, 'screen-a').position.rightOf).toBeUndefined();
      expect(byId(next, 'screen-b').position.leftOf).toBeUndefined();
    });

    it('applies a new height on Enter', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.focus(screenButton(/^Dizüstü/));
      const height = screen.getByDisplayValue('1080');
      fireEvent.change(height, { target: { value: '1200' } });
      fireEvent.keyDown(height, { key: 'Enter' });
      expect(byId(lastLayout(onLayoutChange), 'screen-b').bounds.height).toBe(1200);
    });

    it('rejects a size outside the allowed range', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.focus(screenButton(/^Dizüstü/));
      const width = screen.getByDisplayValue('1920');
      fireEvent.change(width, { target: { value: '10' } });
      fireEvent.blur(width);
      expect(onLayoutChange).not.toHaveBeenCalled();
      expect(width).toHaveValue(1920);
    });
  });

  describe('Removing screens', () => {
    it('removes the selected screen with the Çıkar button', () => {
      const { onRemoveScreen } = setup(sideBySide());
      fireEvent.focus(screenButton(/^Dizüstü/));
      fireEvent.click(screen.getByRole('button', { name: 'Çıkar' }));
      expect(onRemoveScreen).toHaveBeenCalledWith('screen-b');
      expect(screen.queryByRole('button', { name: 'Çıkar' })).not.toBeInTheDocument();
    });

    it('removes a screen with the Delete key', () => {
      const { onRemoveScreen } = setup(sideBySide());
      fireEvent.keyDown(screenButton(/^Masaüstü/), { key: 'Delete' });
      expect(onRemoveScreen).toHaveBeenCalledWith('screen-a');
    });
  });

  describe('Keyboard arrangement', () => {
    it('moves a screen 100px with an arrow key', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.keyDown(screenButton(/^Dizüstü/), { key: 'ArrowDown' });
      const b = byId(lastLayout(onLayoutChange), 'screen-b');
      expect(b.position.xOffset).toBe(1920);
      expect(b.position.yOffset).toBe(100);
      // Still sharing 980px of edge with a, so the link stays.
      expect(b.position.leftOf).toBe('screen-a');
    });

    it('moves a screen 10px with Shift + arrow', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.keyDown(screenButton(/^Dizüstü/), { key: 'ArrowRight', shiftKey: true });
      const next = lastLayout(onLayoutChange);
      expect(byId(next, 'screen-b').position.xOffset).toBe(1930);
      expect(byId(next, 'screen-a').position.rightOf).toBeUndefined();
    });

    it('does not move a screen onto another one', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.keyDown(screenButton(/^Dizüstü/), { key: 'ArrowLeft' });
      expect(onLayoutChange).not.toHaveBeenCalled();
    });

    it('keeps the arrangement at the origin after moving the top-left screen', () => {
      const { onLayoutChange } = setup(sideBySide());
      fireEvent.keyDown(screenButton(/^Masaüstü/), { key: 'ArrowUp' });
      const next = lastLayout(onLayoutChange);
      expect(byId(next, 'screen-a').position).toMatchObject({ xOffset: 0, yOffset: 0 });
      expect(byId(next, 'screen-b').position).toMatchObject({ xOffset: 1920, yOffset: 100 });
    });

    it('ignores other keys', () => {
      const { onLayoutChange, onRemoveScreen } = setup(sideBySide());
      fireEvent.keyDown(screenButton(/^Dizüstü/), { key: 'a' });
      expect(onLayoutChange).not.toHaveBeenCalled();
      expect(onRemoveScreen).not.toHaveBeenCalled();
    });
  });

  describe('Drag and drop', () => {
    const drag = (el: HTMLElement, dxDesk: number, dyDesk: number) => {
      const canvas = screen.getByRole('application');
      const dx = dxDesk * SIDE_BY_SIDE_SCALE;
      const dy = dyDesk * SIDE_BY_SIDE_SCALE;
      fireEvent.pointerDown(el, { button: 0, pointerId: 1, clientX: 400, clientY: 160 });
      fireEvent.pointerMove(canvas, { pointerId: 1, clientX: 400 + dx, clientY: 160 + dy });
      fireEvent.pointerUp(canvas, { pointerId: 1, clientX: 400 + dx, clientY: 160 + dy });
    };

    it('drops a screen below another and links them vertically', () => {
      const { onLayoutChange } = setup(sideBySide());
      drag(screenButton(/^Dizüstü/), -1920, 1080);
      const next = lastLayout(onLayoutChange);
      expect(byId(next, 'screen-b').position).toMatchObject({ xOffset: 0, yOffset: 1080, above: 'screen-a' });
      expect(byId(next, 'screen-a').position).toMatchObject({ xOffset: 0, yOffset: 0, below: 'screen-b' });
      expect(byId(next, 'screen-a').position.rightOf).toBeUndefined();
    });

    it('snaps a nearby edge onto the neighbour', () => {
      const { onLayoutChange } = setup(sideBySide());
      // Drop below a but 40px right and 30px low: within the 12 canvas-pixel snap distance.
      drag(screenButton(/^Dizüstü/), -1920 + 40, 1080 + 30);
      const b = byId(lastLayout(onLayoutChange), 'screen-b');
      expect(b.position).toMatchObject({ xOffset: 0, yOffset: 1080, above: 'screen-a' });
    });

    it('drops a screen back when it would cover another', () => {
      const { onLayoutChange } = setup(sideBySide());
      drag(screenButton(/^Dizüstü/), -1500, 0);
      expect(onLayoutChange).not.toHaveBeenCalled();
    });

    it('does nothing when the screen is released where it started', () => {
      const { onLayoutChange } = setup(sideBySide());
      drag(screenButton(/^Dizüstü/), 0, 0);
      expect(onLayoutChange).not.toHaveBeenCalled();
    });

    it('ignores a right-button press', () => {
      const { onLayoutChange } = setup(sideBySide());
      const b = screenButton(/^Dizüstü/);
      fireEvent.pointerDown(b, { button: 2, pointerId: 1, clientX: 400, clientY: 160 });
      fireEvent.pointerMove(screen.getByRole('application'), { pointerId: 1, clientX: 400, clientY: 400 });
      fireEvent.pointerUp(screen.getByRole('application'), { pointerId: 1, clientX: 400, clientY: 400 });
      expect(onLayoutChange).not.toHaveBeenCalled();
    });

    it('selects the screen being dragged', () => {
      setup(sideBySide());
      const b = screenButton(/^Dizüstü/);
      fireEvent.pointerDown(b, { button: 0, pointerId: 1, clientX: 400, clientY: 160 });
      expect(b).toHaveAttribute('aria-pressed', 'true');
    });
  });

  describe('Props synchronization', () => {
    it('follows a new layout from props', () => {
      const { rerender } = setup(sideBySide());
      const layout = createLayout([placed('screen-c', 0, 0, { name: 'Sunucu' })], 5);
      rerender(<SynergyLayoutEditor layout={layout} onLayoutChange={() => {}} onRemoveScreen={() => {}} />);
      expect(screenButton(/^Sunucu, 1920×1080$/)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /^Masaüstü/ })).not.toBeInTheDocument();
    });
  });
});
