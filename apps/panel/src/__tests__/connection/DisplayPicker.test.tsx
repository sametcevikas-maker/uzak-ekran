import { act, fireEvent, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { DisplayPicker, SWITCH_WAIT_MS } from '@/components/DisplayPicker';
import type { RemoteDisplay } from '@/lib/displays';

const DISPLAYS: RemoteDisplay[] = [
  { id: 'one', name: 'DELL U2720Q', x: 0, y: 0, width: 2560, height: 1440, primary: true, builtIn: false },
  { id: 'two', name: 'AUO', x: 2560, y: 0, width: 1920, height: 1080, primary: false, builtIn: true },
];

const onSelect = jest.fn();
const picker = (shown = 'one', displays: RemoteDisplay[] | undefined = DISPLAYS) => (
  <DisplayPicker displays={displays} shown={shown} onSelect={onSelect} className="p-2" />
);
const button = () => screen.getByRole('button', { name: /Ekran seç/ });
const checked = () => screen.getAllByRole('radio').map((r) => r.getAttribute('aria-checked'));

beforeEach(() => {
  jest.useFakeTimers();
  onSelect.mockClear();
});
afterEach(() => jest.useRealTimers());

it('is not there without a choice', () => {
  const { container, rerender } = render(<DisplayPicker displays={undefined} shown={undefined} onSelect={onSelect} className="" />);
  expect(container).toBeEmptyDOMElement();
  rerender(picker('one', DISPLAYS.slice(0, 1)));
  expect(container).toBeEmptyDOMElement();
});

it('lists the screens and marks the one in the picture', () => {
  render(picker());
  expect(button()).toHaveAccessibleName('Ekran seç: 1, DELL U2720Q');
  expect(screen.queryByRole('radiogroup')).toBeNull();
  fireEvent.click(button());
  const [first, second] = within(screen.getByRole('radiogroup')).getAllByRole('radio');
  expect(first).toHaveTextContent('DELL U2720Q');
  expect(first).toHaveTextContent('Ana ekran · 2560x1440');
  expect(second).toHaveTextContent('Dizüstü ekranı');
  expect(second).toHaveTextContent('1920x1080');
  expect(second).not.toHaveTextContent('Ana ekran');
  expect(checked()).toEqual(['true', 'false']);
});

it('asks for the chosen screen and waits until the agent shows it', () => {
  const { rerender } = render(picker());
  fireEvent.click(button());
  fireEvent.click(screen.getAllByRole('radio')[1]);
  expect(onSelect.mock.calls).toEqual([['two']]);
  expect(screen.queryByRole('radiogroup')).toBeNull();
  expect(button()).toHaveAttribute('aria-busy', 'true');
  rerender(picker('two'));
  expect(button()).toHaveAttribute('aria-busy', 'false');
  expect(button()).toHaveAccessibleName('Ekran seç: 2, Dizüstü ekranı');
});

it('goes back to the screen in the picture when the agent does not switch', () => {
  render(picker());
  fireEvent.click(button());
  fireEvent.click(screen.getAllByRole('radio')[1]);
  act(() => void jest.advanceTimersByTime(SWITCH_WAIT_MS));
  expect(button()).toHaveAttribute('aria-busy', 'false');
  expect(button()).toHaveAccessibleName('Ekran seç: 1, DELL U2720Q');
});

it('takes a choice from the drawing, and none for the screen already there', () => {
  render(picker());
  fireEvent.click(button());
  fireEvent.click(screen.getAllByTestId('display-box')[1]);
  expect(onSelect.mock.calls).toEqual([['two']]);
  act(() => void jest.advanceTimersByTime(SWITCH_WAIT_MS));
  fireEvent.click(button());
  fireEvent.click(screen.getAllByTestId('display-box')[0]);
  expect(onSelect).toHaveBeenCalledTimes(1);
});

it('closes with Escape', () => {
  render(picker());
  fireEvent.click(button());
  fireEvent.keyDown(screen.getAllByRole('radio')[0], { key: 'Escape' });
  expect(screen.queryByRole('radiogroup')).toBeNull();
  expect(button()).toHaveFocus();
});
