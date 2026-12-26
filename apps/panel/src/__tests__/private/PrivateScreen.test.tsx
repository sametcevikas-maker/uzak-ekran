import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { PrivateScreen } from '@/components/PrivateScreen';
import type { SessionEvents } from '@/lib/privateSession';

let mockEvents: SessionEvents;
const mockClose = jest.fn(() => mockEvents.ended({ code: 0, reason: null }));

jest.mock('@/lib/privateSession', () => ({
  loadGuacamole: async () => ({
    Keyboard: class {
      modifiers = {};
      reset() {}
    },
  }),
  PrivateSession: class {
    element = global.document.createElement('div');
    connected = true;
    constructor(_: unknown, given: SessionEvents) {
      mockEvents = given;
    }
    connect() {}
    close = () => mockClose();
    scale() {}
    resize() {}
    releaseButtons() {}
    setVideo() {}
    showVideo() {}
  },
}));

const onConnected = jest.fn();
const onEnd = jest.fn();
const onSwitchToNormal = jest.fn();

beforeEach(async () => {
  jest.clearAllMocks();
  await act(async () => void render(
    <PrivateScreen
      name="Ofis"
      ticket="bilet"
      video={null}
      videoLive={false}
      onRecord={jest.fn()}
      onConnected={onConnected}
      onEnd={onEnd}
      onSwitchToNormal={onSwitchToNormal}
      switching={false}
    />,
  ));
});

const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }));

it('closes without a question while there is no desktop yet', () => {
  press('Özel oturumu bitir');
  expect(onEnd).toHaveBeenCalledWith({ code: 0, reason: null });
});

describe('leaving', () => {
  beforeEach(() => {
    act(() => mockEvents.connected());
    press('Özel oturumu bitir');
    expect(mockClose).not.toHaveBeenCalled();
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Bilgisayar nasıl kalsın?');
  });

  it('can leave the computer locked', () => {
    press('Kilitli bırak');
    expect(onEnd).toHaveBeenCalledWith({ code: 0, reason: null });
    expect(onSwitchToNormal).not.toHaveBeenCalled();
  });

  it('can go on in the normal mode', () => {
    fireEvent.click(screen.getAllByRole('button', { name: 'Normal bağlantıya geç' }).at(-1)!);
    expect(onSwitchToNormal).toHaveBeenCalledTimes(1);
    expect(mockClose).not.toHaveBeenCalled(); // the agent needs the session open to give it back
  });

  it('can stay', () => {
    press('Vazgeç');
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(mockClose).not.toHaveBeenCalled();
  });
});
